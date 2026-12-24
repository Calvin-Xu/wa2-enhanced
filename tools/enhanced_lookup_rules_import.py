#!/usr/bin/env -S uv run --script
# /// script
# requires-python = ">=3.12,<3.14"
# dependencies = []
# ///
"""Import only Memento's declarative deconjugation data into private app support.

This independent importer never executes source, opens dictionaries or changes
Memento. Imported data is GPL-2.0-only, not MIT, and is never added to the runtime
bundle or Git. The original license and attribution accompany the local export.
Existing exact outputs are verified; different existing bytes are never replaced.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import stat
import sys

SCHEMA = "wa2.private-deconjugation.v1"
NAME = "memento-deconjugation-v1"
DEFAULT = Path.home() / "Library/Application Support/WA2 Native/enhanced/lookup"


def require(value, message):
    if not value:
        raise ValueError(message)


def canonical(path: Path) -> Path:
    path = path.expanduser().absolute()
    require(path.resolve() == path and not any(p.is_symlink() for p in (path, *path.parents)),
            "Unredirected absolute paths are required")
    return path


def read_source(path: Path, maximum: int):
    canonical(path)
    before = path.stat()
    require(stat.S_ISREG(before.st_mode) and 0 < before.st_size <= maximum, "Invalid source file size")
    data = path.read_bytes()
    after = path.stat()
    fields = lambda s: (s.st_dev, s.st_ino, s.st_size, s.st_mtime_ns, s.st_ctime_ns)
    require(fields(before) == fields(after) and len(data) == before.st_size,
            "Source changed while being read")
    identity = dict(path=str(path), bytes=len(data), sha256=hashlib.sha256(data).hexdigest())
    return data, identity, fields(before)


def parse_tables(raw: bytes):
    text = raw.decode("utf-8-sig")
    require("Copyright (c) 2024 Spacehamster" in text[:2048] and
            "the Free Software Foundation, version 2 of the License." in text[:2048],
            "Expected Memento GPL-2.0-only attribution is missing")
    row = re.compile(r'\{\s*u8"([^"\\]*)",\s*u8"([^"\\]*)",\s*'
                     r'WordForm::([A-Za-z]+),\s*WordForm::([A-Za-z]+)\s*\}')
    parsed = []
    for name in ("silentRules", "rules"):
        declarations = list(re.finditer(r"static const QList<Rule>\s+" + name +
                                        r"\s*=\s*\{(.*?)\};", text, re.S))
        require(len(declarations) == 1, "Expected one declarative " + name + " table")
        body = re.sub(r"//[^\n]*", "", declarations[0][1])
        rows = [list(values) for values in row.findall(body)]
        require(0 < len(rows) <= 1024 and not row.sub("", body).strip(" \r\n\t,"),
                "Unrecognised or incomplete " + name + " syntax")
        require(all(len(v) <= 32 and "\0" not in v for values in rows for v in values[:2]),
                "Rule strings exceed the supported bounds")
        require(all(re.fullmatch(r"[A-Za-z]{1,40}", v) for values in rows for v in values[2:]),
                "Rule form identifiers exceed the supported bounds")
        parsed.append(rows)
    return parsed


def encode(value):
    return (json.dumps(value, ensure_ascii=True, indent=2, allow_nan=False) + "\n").encode("utf-8")


def export(source_root: Path, destination: Path):
    source_root, destination = canonical(source_root), canonical(destination)
    source_path, license_path = source_root / "src/dict/deconjugator.cpp", source_root / "LICENSE"
    source, source_id, source_stat = read_source(source_path, 256 * 1024)
    license_raw, license_id, license_stat = read_source(license_path, 64 * 1024)
    require(b"GNU GENERAL PUBLIC LICENSE" in license_raw and b"Version 2, June 1991" in license_raw,
            "Expected original GPL version 2 license is missing")
    silent, rules = parse_tables(source)
    data = encode(dict(schema=SCHEMA, source_license="GPL-2.0-only",
                       source_copyright="Copyright (c) 2024 Spacehamster",
                       source_sha256=source_id["sha256"], silent_rules=silent, rules=rules))
    require(len(data) <= 128 * 1024, "Export exceeds the runtime data bound")
    importer = Path(__file__).resolve()
    provenance = encode(dict(schema="wa2.private-deconjugation-import.v1", source=source_id,
        source_license=license_id, license="GPL-2.0-only", copyright="Copyright (c) 2024 Spacehamster",
        importer_sha256=hashlib.sha256(importer.read_bytes()).hexdigest(),
        output=dict(file=NAME + ".json", bytes=len(data), sha256=hashlib.sha256(data).hexdigest()),
        rules=len(rules), silent_rules=len(silent),
        content="Two declarative rule tables only; no implementation bodies, dictionaries or settings",
        destination=str(destination), runtime_source_tree_required=False,
        distribution="Private user data; excluded from the MIT runtime bundle and Git"))
    # Publish the data file last, after its preserved license and provenance.
    outputs = [(destination / (NAME + ".LICENSE"), license_raw),
               (destination / (NAME + ".provenance.json"), provenance),
               (destination / (NAME + ".json"), data)]
    for path, raw in outputs:
        require(not path.is_symlink(), "Output must not be a symlink")
        require(not path.exists() or (path.is_file() and path.stat().st_size == len(raw) and
                                     path.read_bytes() == raw),
                "Existing output differs; no files were overwritten: " + str(path))
    # Reauthenticate inputs before creating any output. Read-only Memento data
    # remains exact even if an editor updates its source concurrently.
    fields = lambda s: (s.st_dev, s.st_ino, s.st_size, s.st_mtime_ns, s.st_ctime_ns)
    require(fields(source_path.stat()) == source_stat and fields(license_path.stat()) == license_stat,
            "Source changed before publication")
    destination.mkdir(parents=True, exist_ok=True, mode=0o700)
    canonical(destination)
    created = 0
    for path, raw in outputs:
        if not path.exists():
            fd = os.open(path, os.O_CREAT | os.O_EXCL | os.O_WRONLY | os.O_NOFOLLOW, 0o600)
            with os.fdopen(fd, "wb") as stream:
                stream.write(raw)
                stream.flush()
                os.fsync(stream.fileno())
            created += 1
        require(path.is_file() and not path.is_symlink() and path.read_bytes() == raw,
                "Published output readback differs: " + str(path))
    return dict(status="IMPORTED" if created else "VERIFIED_EXISTING", created_files=created,
        data_path=str(outputs[-1][0]), data_sha256=hashlib.sha256(data).hexdigest(),
        rules=len(rules), silent_rules=len(silent), license="GPL-2.0-only",
        dictionary_opened=False, source_modified=False)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--memento-source", type=Path, required=True,
                        help="One-time import source; never stored as a runtime setting")
    parser.add_argument("--destination", type=Path, default=DEFAULT,
                        help="Private lookup data folder; defaults to canonical macOS app support")
    args = parser.parse_args()
    try:
        print(json.dumps(export(args.memento_source, args.destination), ensure_ascii=True))
    except (OSError, UnicodeError, ValueError) as error:
        print(json.dumps(dict(status="FAILED", error=str(error)), ensure_ascii=True), file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
