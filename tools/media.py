#!/usr/bin/env -S uv run --script
# /// script
# requires-python = ">=3.11"
# dependencies = []
# ///
"""Shared archive path validation."""
from pathlib import PurePosixPath


def safe_name(raw):
    name = raw.split(b'\0', 1)[0].decode('cp932').replace('\\', '/')
    p = PurePosixPath(name)
    if not name or p.is_absolute() or any(x in ('..', '.') for x in name.split('/')) or ':' in name:
        raise ValueError(f'Unsafe archive path: {name!r}')
    return str(p)
