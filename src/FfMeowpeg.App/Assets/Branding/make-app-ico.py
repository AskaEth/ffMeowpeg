#!/usr/bin/env python3
"""Regenerates app.ico from app-512.png.

The executable icon, the runtime window/taskbar icon and the Inno Setup wizard
icon all come from the same multi-size app.ico. Windows picks the closest frame
for the 16 px title bar, the 32 px taskbar, the 48 px file list and the 256 px
large-icon preview, so every size is baked in instead of letting the shell
downscale one bitmap.

Frames are written as PNG-compressed ICO entries (supported by Windows Vista+,
Inno Setup 6 and the .NET SDK's ApplicationIcon). The upstream favicon.ico only
carries 48/32/16 and is deliberately not used.

Usage:
    pip install pillow
    python make-app-ico.py                # app-512.png -> app.ico
    python make-app-ico.py --source other.png --target other.ico
    python make-app-ico.py --list         # print the frames inside app.ico
"""

from __future__ import annotations

import argparse
import io
import struct
from pathlib import Path

from PIL import Image

SIZES = (16, 20, 24, 32, 40, 48, 64, 128, 256)


def load_source(path: Path) -> Image.Image:
    with Image.open(path) as image:
        return image.convert("RGBA")


def downscale(image: Image.Image, size: int) -> Image.Image:
    """Halves the source until the next step would undershoot, then resizes.

    A single 512 -> 16 LANCZOS step loses the thin ink strokes; progressive
    halving keeps them recognisable.
    """
    current = image
    while current.width >= size * 2:
        current = current.resize((current.width // 2, current.height // 2), Image.LANCZOS)

    if current.size != (size, size):
        current = current.resize((size, size), Image.LANCZOS)

    return current


def png_bytes(image: Image.Image) -> bytes:
    buffer = io.BytesIO()
    image.save(buffer, format="PNG", optimize=True)
    return buffer.getvalue()


def build_ico(source: Path, target: Path, sizes: tuple[int, ...] = SIZES) -> None:
    image = load_source(source)
    frames = [(size, png_bytes(downscale(image, size))) for size in sizes]

    header_size = 6 + 16 * len(frames)
    offset = header_size
    directory = bytearray(struct.pack("<HHH", 0, 1, len(frames)))
    payload = bytearray()

    for size, data in frames:
        # ICO stores 256 as 0; width and height are one byte each.
        dimension = 0 if size == 256 else size
        directory += struct.pack(
            "<BBBBHHII",
            dimension,  # width
            dimension,  # height
            0,          # palette colours
            0,          # reserved
            1,          # colour planes
            32,         # bits per pixel
            len(data),
            offset,
        )
        payload += data
        offset += len(data)

    target.write_bytes(bytes(directory + payload))


def list_frames(path: Path) -> None:
    data = path.read_bytes()
    reserved, kind, count = struct.unpack("<HHH", data[:6])
    if reserved != 0 or kind != 1:
        raise SystemExit(f"{path} is not an ICO file")

    print(f"{path.name}: {count} frame(s)")
    for index in range(count):
        entry = struct.unpack("<BBBBHHII", data[6 + 16 * index:22 + 16 * index])
        width = entry[0] or 256
        height = entry[1] or 256
        length, offset = entry[6], entry[7]
        is_png = data[offset:offset + 8] == b"\x89PNG\r\n\x1a\n"
        print(f"  {width}x{height}  {length} bytes  {'png' if is_png else 'bmp'}")


def main() -> None:
    here = Path(__file__).resolve().parent
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--source", type=Path, default=here / "app-512.png")
    parser.add_argument("--target", type=Path, default=here / "app.ico")
    parser.add_argument("--list", action="store_true", help="print the frames of --target and exit")
    arguments = parser.parse_args()

    if arguments.list:
        list_frames(arguments.target)
        return

    build_ico(arguments.source, arguments.target)
    list_frames(arguments.target)


if __name__ == "__main__":
    main()
