#!/usr/bin/env -S uv run --script
# /// script
# requires-python = ">=3.12"
# dependencies = []
# ///
"""Apply the measured packet-timebase repair to the pinned MIT WMV addon.

No clock offset is fitted. FFmpeg needs the demuxed packet time base before
opening its decoder, including for its skipped-sample timestamp adjustment.
"""
from pathlib import Path
import hashlib


def sha256(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


UPSTREAM_CPP_SHA256 = '72080c6a0626cebcb17986d5b9211d87e6cdc270658b62f3f6095455380e55f6'
OLD = '''\taudio_context = avcodec_alloc_context3(audio_codec);
\tif (audio_context == nullptr || avcodec_parameters_to_context(audio_context, audio_stream->codecpar) < 0 ||
\t\t\tavcodec_open2(audio_context, audio_codec, nullptr) < 0) {
\t\tfail("Could not initialize the WMV audio decoder.");
\t\treturn;
\t}
'''
NEW = '''\taudio_context = avcodec_alloc_context3(audio_codec);
\tif (audio_context == nullptr || avcodec_parameters_to_context(audio_context, audio_stream->codecpar) < 0) {
\t\tfail("Could not initialize the WMV audio decoder.");
\t\treturn;
\t}
\t// Packet timestamps belong to the demuxer's stream time base. FFmpeg
\t// needs it to express skipped-sample compensation in those units.
\taudio_context->pkt_timebase = audio_stream->time_base;
\tif (avcodec_open2(audio_context, audio_codec, nullptr) < 0) {
\t\tfail("Could not initialize the WMV audio decoder.");
\t\treturn;
\t}
'''


def apply(addon: Path):
    source = addon / 'src/wmv_player.cpp'
    if sha256(source) != UPSTREAM_CPP_SHA256:
        raise ValueError('Packet-timebase repair requires the exact pinned upstream source')
    body = source.read_text()
    if body.count(OLD) != 1:
        raise ValueError('Packet-timebase anchor is not unique')
    source.write_text(body.replace(OLD, NEW))
    return dict(upstream_cpp_sha256=UPSTREAM_CPP_SHA256,
                repaired_cpp_sha256=sha256(source),
                behavior='Supply demuxed audio packet time base before decoder initialization; no fitted offset')
