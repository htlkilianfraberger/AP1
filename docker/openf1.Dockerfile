FROM python:3.10-slim

ENV PYTHONUNBUFFERED=1
WORKDIR /app

RUN apt-get update && apt-get install -y --no-install-recommends build-essential git \
    && rm -rf /var/lib/apt/lists/*

COPY openf1/pyproject.toml openf1/requirements.txt openf1/README.md ./
COPY openf1/src ./src
RUN pip install --no-cache-dir -e .
COPY docker/local_gateway.py docker/sync_schedule.py ./docker/

# The upstream public API rate limit is unnecessary for this localhost-only stack.
# Verify the exact upstream line before removing it so an upstream change fails
# the build instead of silently leaving a limit or patching unrelated code.
RUN python -c "from pathlib import Path; p=Path('/app/src/openf1/services/query_api/app.py'); s=p.read_text(); needle='@rate_limiter.limit(\"30/10seconds\")'; assert s.count(needle)==1, 'OpenF1 limiter changed'; p.write_text(s.replace(needle, '# Local API: request rate is not capped'))"

CMD ["uvicorn", "openf1.services.query_api.app:app", "--host", "0.0.0.0", "--port", "8000"]
