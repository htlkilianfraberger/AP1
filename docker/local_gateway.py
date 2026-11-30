"""Only API endpoint used by AP1: local OpenF1 plus a persistent Jolpica cache."""

import os
import threading
import time
from datetime import datetime, timedelta, timezone
from urllib.parse import quote

import requests
from fastapi import FastAPI, HTTPException, Request
from fastapi.responses import Response
from pymongo import MongoClient

app = FastAPI()
db = MongoClient(os.environ["MONGO_CONNECTION_STRING"])["ap1-cache"]
openf1 = os.getenv("OPENF1_UPSTREAM", "http://openf1-api:8000")
session = requests.Session()
fetch_lock = threading.Lock()
last_fetch = 0.0


@app.get("/health")
def health():
    db.command("ping")
    return {"status": "ok"}


@app.get("/v1/{path:path}")
def openf1_proxy(path: str, request: Request):
    if not path or ".." in path.split("/"):
        raise HTTPException(400, "Invalid path")
    try:
        upstream = session.get(f"{openf1}/v1/{quote(path, safe='/')}",
                               params=list(request.query_params.multi_items()), timeout=120)
    except requests.RequestException as exc:
        raise HTTPException(502, "Local OpenF1 API unavailable") from exc
    return Response(upstream.content, upstream.status_code,
                    media_type=upstream.headers.get("content-type", "application/json"))


@app.get("/ergast/f1/{path:path}")
def jolpica_cached(path: str, request: Request):
    # Jolpica paths contain season/round/resource segments only.
    if not path or any(part in (".", "..") for part in path.split("/")):
        raise HTTPException(400, "Invalid path")
    key = str(request.url.path) + "?" + str(request.url.query)
    now = datetime.now(timezone.utc)
    cached = db.jolpica_responses.find_one({"_id": key})
    if cached and cached["valid_until"].replace(tzinfo=timezone.utc) > now:
        return Response(cached["body"], media_type="application/json")

    url = f"https://api.jolpi.ca/ergast/f1/{quote(path, safe='/')}"
    global last_fetch
    try:
        with fetch_lock:
            # Recheck inside the lock so concurrent first visits only use one
            # public request. Keep cold misses below Jolpica's 4 req/s limit.
            cached = db.jolpica_responses.find_one({"_id": key})
            if cached and cached["valid_until"].replace(tzinfo=timezone.utc) > now:
                return Response(cached["body"], media_type="application/json")
            for attempt in range(3):
                time.sleep(max(0, 0.3 - (time.monotonic() - last_fetch)))
                upstream = session.get(url, params=list(request.query_params.multi_items()), timeout=30)
                last_fetch = time.monotonic()
                if upstream.status_code != 429 or attempt == 2:
                    break
                retry = upstream.headers.get("Retry-After", "2")
                time.sleep(min(float(retry) if retry.isdigit() else 2, 15))
    except requests.RequestException as exc:
        if cached:
            return Response(cached["body"], media_type="application/json")
        raise HTTPException(502, "Jolpica temporarily unavailable") from exc
    if upstream.status_code != 200:
        if cached:
            return Response(cached["body"], media_type="application/json")
        return Response(upstream.content, upstream.status_code,
                        media_type=upstream.headers.get("content-type", "application/json"))
    # Historical seasons are immutable for the purpose of AP1. Current-season
    # answers refresh every six hours and remain available during outages.
    first = path.split("/", 1)[0]
    historical = first.isdigit() and int(first) < now.year
    expiry = now + (timedelta(days=3650) if historical else timedelta(hours=6))
    db.jolpica_responses.replace_one({"_id": key},
        {"_id": key, "body": upstream.content, "valid_until": expiry}, upsert=True)
    return Response(upstream.content, media_type="application/json")
