"""UTC instants shared by evidence files, age rules, and alerts."""

from datetime import datetime, timedelta, timezone

FUTURE_SKEW = timedelta(minutes=2)


def parse_utc(raw: object) -> datetime | None:
    """Accept ISO-8601 UTC (`Z` or `+00:00`) and reject every other form."""
    if not isinstance(raw, str) or "T" not in raw:
        return None
    if raw.endswith("Z"):
        normalized = f"{raw[:-1]}+00:00"
    elif raw.endswith("+00:00"):
        normalized = raw
    else:
        return None
    try:
        parsed = datetime.fromisoformat(normalized)
    except ValueError:
        return None
    if parsed.utcoffset() != timedelta(0):
        return None
    return parsed.astimezone(timezone.utc)


def format_utc(moment: datetime) -> str:
    return moment.astimezone(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")


def exceeded(start: datetime, limit: timedelta, now: datetime) -> bool:
    """True only after `limit` has fully passed. An exact match is still inside."""
    return now - start > limit


def elapsed(start: datetime, limit: timedelta, now: datetime) -> bool:
    """True once `limit` has been reached, including the exact boundary."""
    return now - start >= limit


def age_hours(start: datetime, now: datetime) -> float:
    return round((now - start).total_seconds() / 3600, 2)


def current_utc() -> datetime:
    return datetime.now(timezone.utc)
