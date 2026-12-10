"""Dump every embedded metadata block in the given JPEGs."""
import sys
from PIL import Image, ExifTags
from PIL.TiffImagePlugin import IFDRational

TAGS = {**ExifTags.TAGS, **ExifTags.GPSTAGS}
IFD_NAMES = {0x8769: "Exif IFD", 0x8825: "GPS IFD", 0xA005: "Interop IFD"}


def render(value):
    if isinstance(value, bytes):
        try:
            text = value.decode("utf-8", "replace")
        except Exception:
            return "<%d bytes>" % len(value)
        text = text.replace("\x00", "")
        return text if len(text) <= 200 else text[:200] + "..."
    if isinstance(value, (IFDRational, float)):
        return str(value)
    if isinstance(value, tuple) and len(value) > 12:
        return "%s ... (%d values)" % (value[:12], len(value))
    return str(value)


def walk(ifd, e, label, depth=0):
    pad = "  " * depth
    for tag, value in sorted(ifd.items()):
        name = TAGS.get(tag, hex(tag))
        if tag in IFD_NAMES:
            print("%s%-22s -> %s" % (pad, name, IFD_NAMES[tag]))
            try:
                walk(e.get_ifd(tag), e, label, depth + 1)
            except Exception as exc:
                print("%s  <unreadable: %s>" % (pad, exc))
            continue
        print("%s%-22s %s" % (pad, name + ":", render(value)))


for path in sys.argv[1:]:
    print("=" * 70)
    print(path)
    with Image.open(path) as img:
        print("format=%s size=%dx%d mode=%s" % (img.format, img.width, img.height, img.mode))
        for key in sorted(img.info):
            if key in ("exif", "icc_profile"):
                print("info[%s] = <%d bytes>" % (key, len(img.info[key])))
            else:
                print("info[%s] = %s" % (key, render(img.info[key])))
        exif = img.getexif()
        if not exif:
            print("-- no EXIF IFD0 --")
        else:
            print("-- IFD0 / EXIF / GPS --")
            walk(exif, exif, path)
    print()
