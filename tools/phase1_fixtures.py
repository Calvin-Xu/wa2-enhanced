#!/usr/bin/env -S uv run --script
# /// script
# requires-python = ">=3.12"
# dependencies = ["pillow==11.3.0"]
# ///
"""Decode original TGA layouts in memory."""
import io
import struct
from PIL import Image


def decode_tga(raw):
    b=bytearray(raw)
    if b[16]==0: b[16]=32
    if b[17]==0 and b[16]==32: b[17]=8
    if b[1:3]==b'\x01\x01' and b[7]==32 and b[16]==8:
        first,count=struct.unpack_from('<HH',b,3)
        width,height=struct.unpack_from('<HH',b,12)
        start=18+b[0];palette=b[start:start+count*4]
        indices=b[start+count*4:start+count*4+width*height]
        if len(indices)!=width*height or any(x<first or x>=first+count for x in indices):raise ValueError('Palette bounds')
        pixels=bytearray()
        for x in indices:
            blue,green,red,alpha=palette[4*(x-first):4*(x-first)+4]
            pixels.extend((red,green,blue,alpha))
        im=Image.frombytes('RGBA',(width,height),bytes(pixels))
        if not b[17]&32:im=im.transpose(Image.Transpose.FLIP_TOP_BOTTOM)
        if b[17]&16:im=im.transpose(Image.Transpose.FLIP_LEFT_RIGHT)
        return im
    im=Image.open(io.BytesIO(b));im.load()
    return im.convert('RGBA')
