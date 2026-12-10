"""Diagnose where the (c) sign gets lost: argv, or Pillow's EXIF ASCII writer."""
import sys

from PIL import Image

TAG_COPYRIGHT = 0x8298

print("argv[1] repr   :", repr(sys.argv[1]) if len(sys.argv) > 1 else "<none>")
print("argv[1] codepoints:", [hex(ord(c)) for c in sys.argv[1]] if len(sys.argv) > 1 else "<none>")
print("stdout encoding:", sys.stdout.encoding)

SIGN = "\u00a9"  # literal from this UTF-8 source file, never via argv
print("source literal :", repr(SIGN), [hex(ord(c)) for c in SIGN])

exif = Image.Exif()
exif[TAG_COPYRIGHT] = SIGN + " 2026 Test"
raw = exif.tobytes()
idx = raw.find(b"2026 Test")
print("bytes before    :", raw[max(0, idx - 4):idx].hex())

# Round-trip through a real file so we see what a viewer would read.
img = Image.new("RGB", (8, 8), (255, 255, 255))
img.save("probe.jpg", exif=exif, quality=90)
with Image.open("probe.jpg") as back:
    value = back.getexif().get(TAG_COPYRIGHT)
print("roundtrip value :", repr(value))
print("roundtrip codes :", [hex(ord(c)) for c in value] if value else "<none>")
