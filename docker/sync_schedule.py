"""Populate small FOM calendar datasets on a fresh volume and update them daily."""

import logging
import time
from datetime import datetime, timezone

from openf1.services.f1_scraping.schedule import (
    _ingest,
    get_meetings,
    get_sessions,
)
from openf1.util.db import _get_mongo_db_sync

logging.basicConfig(level=logging.INFO)

while True:
    year_now = datetime.now(timezone.utc).year
    for year in range(2023, year_now + 1):
        try:
            database = _get_mongo_db_sync()
            # Earlier seasons only need to be seeded once. The current season
            # is checked daily for new or rescheduled races.
            if year < year_now and database.sessions.count_documents({"year": year}, limit=1):
                continue
            _ingest(get_meetings(year), "meetings", "meeting_key")
            _ingest(get_sessions(year), "sessions", "session_key")
            logging.info("FOM calendar synced for %s", year)
        except Exception:
            logging.exception("FOM calendar sync failed for %s; retrying tomorrow", year)
    time.sleep(24 * 60 * 60)
