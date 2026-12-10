"""Splice a fresh EXIF APP1 segment into JPEGs without re-encoding.

Usage: write_exif.py JOBS.json

JOBS.json (UTF-8):
  {
    "software": "DSH metadata writer (Pillow 12.3.0)",
    "jobs": [
      {"src": "...", "dst": "...", "artist": "...", "copyright": "..."}
    ]
  }

The image data (DQT/SOF/DHT/SOS + entropy-coded scan) is copied byte for byte;
only a new APP1 segment is inserted directly after SOI. Any pre-existing
"Exif\\0\\0" APP1 segment is dropped first so the operation is idempotent.

Notes on encoding: EXIF "Copyright" is declared ASCII, and Pillow encodes ASCII
tags with errors="replace", which would turn U+00A9 into "?". We therefore let
Pillow write a placeholder and then patch those exact bytes to 0xA9 (Latin-1),
the de-facto convention every viewer renders as "(c)". The patch is
length-preserving, so no IFD offset moves.
"""
import json
import sys

from PIL import Image

EXIF_HEADER = b"Exif\x00\x00"
SIGN = "\u00a9"
SIGN_BYTE = 0xA9
PLACEHOLDER = "?"  # what Pillow's ASCII encoder substitutes for U+00A9

# IFD0
TAG_ORIENTATION = 0x0112
TAG_YCBCR_POSITIONING = 0x0213
TAG_SOFTWARE = 0x0131
TAG_ARTIST = 0x013B
TAG_COPYRIGHT = 0x8298
TAG_EXIF_IFD = 0x8769

# Exif sub-IFD
TAG_EXIF_VERSION = 0x9000
TAG_COLOR_SPACE = 0xA001
TAG_PIXEL_X = 0xA002
TAG_PIXEL_Y = 0xA003


def split_segments(data):
    """Return (segments, scan) for a baseline JPEG; segments exclude SOI."""
    if data[:2] != b"\xff\xd8":
        raise ValueError("not a JPEG (no SOI)")
    pos = 2
    segments = []
    while pos < len(data) - 1:
        if data[pos] != 0xFF:
            raise ValueError("marker desync at offset %d" % pos)
        marker = 0xFF00 | data[pos + 1]
        if marker in (0xFFDA, 0xFFD9):  # SOS: rest is scan data
            return segments, data[pos:]
        if marker == 0xFF01 or 0xFFD0 <= marker <= 0xFFD7:
            segments.append(data[pos:pos + 2])
            pos += 2
            continue
        length = data[pos + 2] * 256 + data[pos + 3]
        segments.append(data[pos:pos + 2 + length])
        pos += 2 + length
    raise ValueError("no SOS/EOI found")


def is_exif_app1(segment):
    return (
        len(segment) > 4
        and segment[0] == 0xFF
        and segment[1] == 0xE1
        and segment[4:4 + len(EXIF_HEADER)] == EXIF_HEADER
    )


def build_exif(width, height, artist, copyright_, software):
    safe_copyright = copyright_.replace(SIGN, PLACEHOLDER)

    exif = Image.Exif()
    exif[TAG_ORIENTATION] = 1          # top-left
    exif[TAG_YCBCR_POSITIONING] = 1    # centered
    exif[TAG_SOFTWARE] = software
    exif[TAG_ARTIST] = artist
    exif[TAG_COPYRIGHT] = safe_copyright
    exif[TAG_EXIF_IFD] = {
        TAG_EXIF_VERSION: b"0232",
        TAG_COLOR_SPACE: 1,            # sRGB
        TAG_PIXEL_X: width,
        TAG_PIXEL_Y: height,
    }

    payload = bytearray(exif.tobytes())
    if not bytes(payload[:len(EXIF_HEADER)]) == EXIF_HEADER:
        payload = bytearray(EXIF_HEADER) + payload

    # Patch only the bytes belonging to the Copyright value.
    if SIGN in copyright_:
        needle = safe_copyright.encode("ascii")
        start = payload.find(needle)
        if start < 0:
            raise ValueError("copyright value not found in EXIF payload")
        for i, ch in enumerate(safe_copyright):
            if i < len(copyright_) and copyright_[i] == SIGN:
                payload[start + i] = SIGN_BYTE

    length = len(payload) + 2
    if length > 0xFFFF:
        raise ValueError("EXIF payload too large: %d" % length)
    return b"\xff\xe1" + length.to_bytes(2, "big") + bytes(payload)


def process(job, software):
    src, dst = job["src"], job["dst"]
    artist, copyright_ = job["artist"], job["copyright"]

    with Image.open(src) as img:
        width, height = img.size
        before_pixels = img.tobytes()
        before_mode = img.mode

    with open(src, "rb") as fh:
        original = fh.read()

    segments, scan = split_segments(original)
    kept = [s for s in segments if not is_exif_app1(s)]
    dropped = len(segments) - len(kept)
    app1 = build_exif(width, height, artist, copyright_, software)

    rebuilt = b"\xff\xd8" + app1 + b"".join(kept) + scan
    with open(dst, "wb") as fh:
        fh.write(rebuilt)

    with open(dst, "rb") as fh:
        written = fh.read()

    checks = {}
    with Image.open(dst) as img:
        checks["pixels_identical"] = img.tobytes() == before_pixels
        checks["size"] = "%dx%d" % img.size
        checks["mode"] = before_mode
        exif = img.getexif()
        checks["artist"] = exif.get(TAG_ARTIST)
        checks["software"] = exif.get(TAG_SOFTWARE)
        checks["orientation"] = exif.get(TAG_ORIENTATION)
        checks["ycbcr"] = exif.get(TAG_YCBCR_POSITIONING)
        try:
            checks["color_space"] = exif.get_ifd(TAG_EXIF_IFD).get(TAG_COLOR_SPACE)
        except Exception:
            checks["color_space"] = None

    # Byte-level truth for the copyright sign, independent of Pillow's decoder.
    expected = copyright_.encode("latin-1")
    checks["copyright_bytes_present"] = expected in written
    if SIGN in copyright_:
        placeholder_bytes = copyright_.replace(SIGN, PLACEHOLDER).encode("ascii")
        checks["no_question_mark"] = placeholder_bytes not in written
    else:
        checks["no_question_mark"] = True

    ok = (
        checks["pixels_identical"]
        and checks["artist"] == artist
        and checks["software"] == software
        and checks["orientation"] == 1
        and checks["ycbcr"] == 1
        and checks["color_space"] == 1
        and checks["copyright_bytes_present"]
    )

    print("src=%s (%d B) -> dst=%s (%d B)" % (src, len(original), dst, len(rebuilt)))
    print("  dropped pre-existing EXIF APP1 : %d" % dropped)
    for key in ("pixels_identical", "size", "mode", "artist", "software",
                "orientation", "ycbcr", "color_space",
                "copyright_bytes_present", "no_question_mark"):
        print("  %-22s %s" % (key + ":", checks[key]))
    print("  RESULT: %s\n" % ("OK" if ok else "MISMATCH"))
    return ok


def main(argv):
    if len(argv) != 2:
        print(__doc__)
        return 2
    with open(argv[1], "r", encoding="utf-8") as fh:
        spec = json.load(fh)
    software = spec["software"]
    results = [process(job, software) for job in spec["jobs"]]
    return 0 if all(results) else 1


if __name__ == "__main__":
    sys.exit(main(sys.argv))
