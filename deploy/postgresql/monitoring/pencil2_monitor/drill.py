"""Attach approved two-office drill timings to an existing successful restore record."""

import argparse
import json
import os
import re
from datetime import datetime
from pathlib import Path
from tempfile import NamedTemporaryFile

from .timeutil import current_utc, parse_utc


def instant(value: object) -> datetime:
    if isinstance(value, str) and re.fullmatch(r"\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(?:Z|\+00:00)", value):
        parsed = parse_utc(value)
        if parsed is not None:
            return parsed
    raise ValueError("Expected a UTC timestamp with second precision")


def success_time(directory: Path) -> datetime:
    proof = directory / "restore.json"
    if proof.is_symlink() or not proof.is_file():
        raise ValueError("Missing restore evidence")
    with proof.open("rb") as stream:
        data = stream.read(1025)
    if len(data) > 1024:
        raise ValueError("Oversized restore evidence")
    pairs = json.loads(data.decode("utf-8"), object_pairs_hook=list)
    if not data.lstrip().startswith(b"{") or len(pairs) != 2:
        raise ValueError("Invalid restore evidence")
    fields = dict(pairs)
    if set(fields) != {"status", "measuredAtUtc"} or fields["status"] != "ok":
        raise ValueError("Successful restore evidence required")
    return instant(fields["measuredAtUtc"])


def publish(directory: Path, snapshot: str, verified: str, outage: str, offices_ready: str) -> None:
    measured = success_time(directory)
    times = {
        "snapshotAtUtc": instant(snapshot),
        "verifiedAtUtc": instant(verified),
        "outageAtUtc": instant(outage),
        "officesReadyAtUtc": instant(offices_ready),
        "measuredAtUtc": measured,
    }
    if list(times.values()) != sorted(times.values()) or measured > current_utc():
        raise ValueError("Inconsistent drill times")
    record = {"schema": 1, **{key: time.isoformat().replace("+00:00", "Z") for key, time in times.items()}}
    temp = NamedTemporaryFile(dir=directory, mode="w", encoding="utf-8", delete=False)
    try:
        with temp:
            json.dump(record, temp, separators=(",", ":"))
            temp.flush()
            os.fsync(temp.fileno())
        os.chmod(temp.name, 0o640)
        if success_time(directory) != measured:
            raise ValueError("Restore evidence changed")
        os.replace(temp.name, directory / "restore-drill.json")
    finally:
        Path(temp.name).unlink(missing_ok=True)


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path)
    for flag in ("snapshot", "verified", "outage", "offices-ready"):
        parser.add_argument("--" + flag, required=True, help="UTC timestamp YYYY-MM-DDThh:mm:ssZ")
    args = parser.parse_args()
    try:
        publish(args.directory, args.snapshot, args.verified, args.outage, args.offices_ready)
    except (OSError, ValueError, RecursionError):
        parser.error("Check the successful restore record, ordered UTC times and directory permissions.")


if __name__ == "__main__":
    main()
