#!/usr/bin/env -S uv run --script
# /// script
# requires-python = ">=3.12,<3.14"
# dependencies = ["pillow==11.3.0"]
# ///
"""Encode bounded RGBA screenshots, without resizing or file access.

One-shot CLI: stdin is exact RGBA8 followed by EOF; stdout is one image.
--serve: READY newline, then bounded JSON-line request plus exact RGBA8; each
reply is an unsigned 8-byte big-endian length followed by one encoded image.
The caller owns admission, atomic file writing and the child process lifetime.
"""
import argparse
import io
import json
import os
import struct
import sys

LIMIT = 64 * 1024**2
FORMATS = ("avif", "webp", "webp-lossless", "png")


def validate(width, height, quality, format):
    if not (type(width) is int and type(height) is int and type(quality) is int and
            1 <= width <= 8192 and 1 <= height <= 8192 and
            0 < width * height * 4 <= LIMIT and 70 <= quality <= 100 and format in FORMATS):
        raise ValueError("Invalid bounded screenshot request")
    return width * height * 4


def encode(Image, width, height, quality, format, pixels):
    with Image.frombytes("RGBA", (width, height), pixels) as rgba:
        with rgba.convert("RGB") as image, io.BytesIO() as output:
            # Full color resolution protects thin text and colored sprite edges.
            # One codec thread prevents the encoder competing for every core.
            if format == "avif":
                image.save(output, format="AVIF", quality=quality,
                           subsampling="4:4:4", speed=6, max_threads=1)
            elif format.startswith("webp"):
                image.save(output, format="WEBP", quality=quality,
                           lossless=format == "webp-lossless", method=4)
            else:
                image.save(output, format="PNG")
            encoded = output.getvalue()
    if not encoded or len(encoded) > LIMIT:
        raise ValueError("Invalid encoded screenshot size")
    return encoded


def serve(Image):
    # Complete lazy codec initialization before the parent admits gameplay shots.
    for format in FORMATS:
        encode(Image, 1, 1, 85, format, b"\x19\x67\xb3\xff")
    sys.stdout.buffer.write(b"READY\n")
    sys.stdout.buffer.flush()
    while True:
        header = sys.stdin.buffer.readline(1025)
        if not header:
            return
        if len(header) > 1024 or not header.endswith(b"\n"):
            raise ValueError("Invalid screenshot request header")
        request = json.loads(header)
        if type(request) is not dict or set(request) != {"width", "height", "quality", "format"}:
            raise ValueError("Invalid screenshot request fields")
        size = validate(**request)
        pixels = sys.stdin.buffer.read(size)
        if len(pixels) != size:
            raise ValueError("Screenshot input length differs from its dimensions")
        encoded = encode(Image, **request, pixels=pixels)
        sys.stdout.buffer.write(struct.pack(">Q", len(encoded)))
        sys.stdout.buffer.write(encoded)
        sys.stdout.buffer.flush()
        # The next request must not retain the previous frame's storage.
        del pixels, encoded, request, header


def main():
    os.nice(10)
    from PIL import Image, AvifImagePlugin, WebPImagePlugin, PngImagePlugin
    if sys.argv[1:] == ["--serve"]:
        serve(Image)
        return
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("width", type=int)
    parser.add_argument("height", type=int)
    parser.add_argument("quality", type=int)
    parser.add_argument("format", choices=FORMATS)
    args = parser.parse_args()
    size = validate(args.width, args.height, args.quality, args.format)
    pixels = sys.stdin.buffer.read(size + 1)
    if len(pixels) != size:
        raise ValueError("Screenshot input length differs from its dimensions")
    encoded = encode(Image, args.width, args.height, args.quality, args.format, pixels)
    sys.stdout.buffer.write(encoded)


if __name__ == "__main__":
    try:
        main()
    except Exception as error:
        print("Screenshot encoding failed: " + str(error), file=sys.stderr)
        raise SystemExit(1)
