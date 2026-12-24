#!/usr/bin/env -S uv run --script
# /// script
# requires-python = ">=3.12,<3.14"
# dependencies = []
# ///
"""Bounded JSON-lines lookup over Memento's existing database, opened read-only.

No database, resource, profile, cache, or dictionary copy is written. Optional
deconjugation tables are read from a separately imported private JSON data file;
runtime lookup never reads or executes a Memento source tree. The imported tables
retain their original license and are not bundled in this MIT implementation.
Missing/invalid tables leave exact/normalised lookup available.
"""
from __future__ import annotations

import argparse
from collections import deque
from dataclasses import dataclass
from html.parser import HTMLParser
import json
import os
from pathlib import Path
import re
import selectors
import shutil
import sqlite3
import struct
import subprocess
import sys
import tempfile
import time
import unicodedata

SCHEMA = "wa2.enhanced-dictionary.v1"
MAX_REQUEST = 4096
MAX_RESPONSE = 2 * 1024 * 1024
MAX_TEXT = 64
MAX_ENTRIES = 48
# Reserve entry and response space for shorter surfaces instead of allowing
# definitions for the first successful surface to consume the whole response.
MAX_SURFACES = 4
MAX_SURFACE_ENTRIES = MAX_ENTRIES // MAX_SURFACES
MAX_SURFACE_RESPONSE = (MAX_RESPONSE - 1024) // MAX_SURFACES
MAX_GLOSSARY = 256 * 1024
MAX_STATES = 256
MAX_RULE_DEPTH = 8
MAX_SECONDS = 2.0
TERMINAL = {"godanVerb": "v5", "ichidanVerb": "v1", "suruVerb": "vs",
            "kuruVerb": "vk", "adjective": "adj-i"}


@dataclass(frozen=True)
class Rule:
    base: str
    suffix: str
    base_type: str
    suffix_type: str


class Deconjugator:
    """Read a bounded declarative export, never execute/import external code."""
    def __init__(self, path: Path):
        self.rules: list[Rule] = []
        self.silent: list[Rule] = []
        self.available = False
        try:
            if not path.is_file() or path.stat().st_size > 128 * 1024:
                return
            with path.open("rb") as stream:
                raw = stream.read(128 * 1024 + 1)
            if len(raw) > 128 * 1024:
                return
            value = json.loads(raw)
            if not isinstance(value, dict) or value.get("schema") != "wa2.private-deconjugation.v1":
                return
            parsed = []
            for name in ("silent_rules", "rules"):
                rows = value.get(name)
                if not isinstance(rows, list) or not 1 <= len(rows) <= 1024:
                    return
                items = []
                for row in rows:
                    if not isinstance(row, list) or len(row) != 4 or any(type(v) is not str for v in row):
                        return
                    if any(len(v) > 32 or "\0" in v or any(0xD800 <= ord(c) <= 0xDFFF for c in v)
                           for v in row[:2]) or any(
                            re.fullmatch(r"[A-Za-z]{1,40}", v) is None for v in row[2:]):
                        return
                    items.append(Rule(*row))
                parsed.append(items)
            self.silent, self.rules = parsed
            self.available = True
        except (OSError, UnicodeError, ValueError, RecursionError):
            return

    def candidates(self, surface: str):
        """Yield (base, POS filter, explanation, cost), with explicit work bounds."""
        variants = list(dict.fromkeys((surface, unicodedata.normalize("NFKC", surface),
                                      to_hiragana(unicodedata.normalize("NFKC", surface)))))
        found: dict[tuple[str, str], tuple[str, str, list[str], int]] = {}
        for variant in variants:
            found[(variant, "")] = (variant, "", [], 0)
        if not self.available:
            return list(found.values()), False
        queue = deque((value, "any", (), 0) for value in variants)
        seen = set()
        truncated = False
        while queue:
            word, form, explanation, depth = queue.popleft()
            if (word, form) in seen:
                continue
            seen.add((word, form))
            if len(seen) >= MAX_STATES:
                truncated = True
                break
            if depth >= MAX_RULE_DEPTH:
                truncated = True
                continue
            for rule in self.rules:
                if form != "any" and rule.suffix_type != form:
                    continue
                if not word.endswith(rule.suffix):
                    continue
                stem = word[:-len(rule.suffix)] if rule.suffix else word
                base = stem + rule.base
                if not base or len(base) > MAX_TEXT + 16:
                    continue
                steps = (rule.suffix_type,) + explanation
                if rule.base_type in TERMINAL:
                    tag = TERMINAL[rule.base_type]
                    key = (base, tag)
                    result = (base, tag, list(steps), depth + 1)
                    if key not in found or found[key][3] > depth + 1:
                        found[key] = result
                    # An auxiliary plain form can itself represent an inflected
                    # suffix. Reclassify, then continue through the same tables.
                    for auxiliary in self.silent:
                        if auxiliary.suffix_type == rule.base_type and base.endswith(auxiliary.base):
                            queue.append((base, auxiliary.base_type, steps, depth + 1))
                else:
                    queue.append((base, rule.base_type, steps, depth + 1))
        return list(found.values()), truncated


def to_hiragana(value: str) -> str:
    return "".join(chr(ord(c) - 0x60) if "\u30a1" <= c <= "\u30f6" else c for c in value)


class PlainHtml(HTMLParser):
    def __init__(self):
        super().__init__(convert_charrefs=True)
        self.parts = []
        self.suppressed = 0

    def handle_starttag(self, tag, attrs):
        if tag in ("script", "style"):
            self.suppressed += 1
        elif tag in ("br", "div", "p", "li", "tr") and not self.suppressed:
            self.parts.append("\n")

    def handle_endtag(self, tag):
        if tag in ("script", "style"):
            self.suppressed = max(0, self.suppressed - 1)
        elif tag in ("div", "p", "li", "tr") and not self.suppressed:
            self.parts.append("\n")

    def handle_data(self, data):
        if not self.suppressed:
            self.parts.append(data)


def glossary_text(value, depth=0) -> str:
    if depth > 32:
        return ""
    if isinstance(value, str):
        parser = PlainHtml()
        parser.feed(value)
        return "".join(parser.parts).strip()
    if isinstance(value, list):
        # Structured-content arrays are DOM siblings, often inline spans; block
        # elements/br contribute their own break rather than breaking each span.
        return "".join(glossary_text(item, depth + 1) for item in value)
    if isinstance(value, dict):
        if value.get("type") == "image" or value.get("tag") == "img":
            return str(value.get("description", value.get("title", "")))[:1024]
        content = value.get("content", value.get("text", ""))
        text = glossary_text(content, depth + 1)
        if value.get("tag") in ("div", "p", "li", "tr", "br"):
            return text + "\n"
        return text
    return ""


def decoded_blob(kind, value):
    if value is None:
        return None
    if isinstance(value, str):
        raw = value.encode("utf-8")
    elif isinstance(value, (bytes, bytearray)):
        raw = bytes(value)
    else:
        return value
    if len(raw) > MAX_GLOSSARY:
        raise ValueError("Dictionary metadata exceeds lookup limit")
    if kind == 1 and len(raw) == 8:
        return struct.unpack("<Q", raw)[0]
    if kind == 3 and len(raw) == 8:
        return struct.unpack("<d", raw)[0]
    if kind == 6 and len(raw) == 1:
        return raw != b"\0"
    text = raw.rstrip(b"\0").decode("utf-8")
    return json.loads(text) if kind in (4, 5) else text


class Dictionary:
    def __init__(self, path: Path, deconjugation_data: Path):
        path = path.expanduser().resolve(strict=True)
        if not path.is_file():
            raise ValueError("Memento dictionary path must be a regular existing file")
        self.path = path
        # mode=ro is important: never immutable=1, which could ignore Memento's
        # current WAL. SQLite performs normal reader locking; no schema upgrades.
        self.db = sqlite3.connect(path.as_uri() + "?mode=ro", uri=True, timeout=0.25)
        self.db.execute("PRAGMA query_only=ON")
        self.db.execute("PRAGMA trusted_schema=OFF")
        self.db.execute("PRAGMA cache_size=-4096")
        self.db.enable_load_extension(False)
        expected = {
            "directory": {"dic_id", "title"}, "dict_disabled": {"dic_id"},
            "term_bank": {"dic_id", "expression", "reading", "def_tags", "rules", "score", "glossary", "sequence", "term_tags"},
            "tag_bank": {"dic_id", "name", "category", "ord", "notes", "score"},
            "term_meta_bank": {"dic_id", "expression", "mode", "type", "data"},
        }
        for table, required in expected.items():
            if not required.issubset({r[1] for r in self.db.execute("PRAGMA table_info(" + table + ")")}):
                raise ValueError("Unsupported Memento dictionary schema")
        self.deconjugator = Deconjugator(deconjugation_data)
        self.deadline = 0.0
        self.db.set_progress_handler(lambda: int(time.monotonic() > self.deadline), 2000)
        # Defense in depth, including accidental future code changes: all writes,
        # ATTACH, extension loading and PRAGMAs after initialization are denied.
        allowed = {sqlite3.SQLITE_SELECT, sqlite3.SQLITE_READ, sqlite3.SQLITE_FUNCTION}
        self.db.set_authorizer(lambda action, *_: sqlite3.SQLITE_OK if action in allowed else sqlite3.SQLITE_DENY)

    def close(self):
        self.db.close()

    def metadata(self, expression: str, reading: str):
        frequencies, pitch = [], []
        rows = self.db.execute("SELECT m.dic_id,d.title,m.mode,m.type,m.data FROM term_meta_bank m "
            "JOIN directory d ON d.dic_id=m.dic_id WHERE m.expression=? "
            "AND m.dic_id NOT IN (SELECT dic_id FROM dict_disabled) AND m.mode IN ('freq','pitch') LIMIT 128", (expression,))
        for dic_id, title, mode, kind, blob in rows:
            try:
                value = decoded_blob(kind, blob)
                if isinstance(value, dict) and isinstance(value.get("reading"), str) and value["reading"] not in (reading, expression):
                    continue
                if mode == "freq":
                    number = value.get("frequency", value) if isinstance(value, dict) else value
                    display = number.get("displayValue", number.get("value", "")) if isinstance(number, dict) else number
                    if not isinstance(display, (str, int, float)):
                        continue
                    frequencies.append(dict(dictionaryId=dic_id, dictionary=title, display=str(display), value=value))
                elif mode == "pitch" and isinstance(value, dict):
                    positions = [item["position"] for item in value.get("pitches", [])
                                 if isinstance(item, dict) and type(item.get("position")) is int and 0 <= item["position"] <= 128]
                    pitch.append(dict(dictionaryId=dic_id, dictionary=title, reading=value.get("reading", reading), positions=positions[:32], data=value))
            except (ValueError, TypeError, UnicodeError, OverflowError):
                continue
        return frequencies, pitch

    def lookup(self, text: str):
        if not isinstance(text, str) or len(text) > 512 or any(ord(c) < 32 and c not in "\t\r\n" for c in text):
            raise ValueError("Lookup requires bounded text without control bytes")
        query = text[:MAX_TEXT]
        result = dict(query=query, matchedText="", matchedLength=0, entries=[], error="",
                      deinflectionAvailable=self.deconjugator.available, truncated=len(text) > MAX_TEXT)
        if not query:
            return result
        self.deadline = time.monotonic() + MAX_SECONDS
        try:
            self.lookup_prefixes(query, result)
        except (sqlite3.OperationalError, TimeoutError) as error:
            # The same hard deadline governs every prefix and SQLite operation.
            # Preserve completed groups if a later, shorter search exhausts it;
            # unrelated database errors still fail rather than being hidden.
            if (isinstance(error, sqlite3.OperationalError) and str(error) != "interrupted") or not result["entries"] or time.monotonic() <= self.deadline:
                raise
            result["truncated"] = True
        return result

    def lookup_prefixes(self, query: str, result: dict):
        seen_rows = set()
        matched_surfaces = 0
        metadata_cache = {}
        for length in range(len(query), 0, -1):
            if time.monotonic() > self.deadline:
                raise TimeoutError("Dictionary lookup exceeded time budget")
            surface = query[:length]
            candidates, limited = self.deconjugator.candidates(surface)
            result["truncated"] |= limited
            if time.monotonic() > self.deadline:
                raise TimeoutError("Dictionary lookup exceeded time budget")
            by_term = {}
            for candidate in candidates:
                by_term.setdefault(candidate[0], []).append(candidate)
            terms = list(by_term)
            placeholders = ",".join("?" for _ in terms)
            sql = ("SELECT t.rowid,t.dic_id,d.title,t.expression,t.reading,t.def_tags,t.rules,t.score,t.glossary,t.sequence,t.term_tags "
                   "FROM term_bank t JOIN directory d ON d.dic_id=t.dic_id "
                   "WHERE t.dic_id NOT IN (SELECT dic_id FROM dict_disabled) AND "
                   "(t.expression IN (" + placeholders + ") OR t.reading IN (" + placeholders + ")) "
                   "ORDER BY t.score DESC,t.dic_id,t.rowid LIMIT 513")
            rows = self.db.execute(sql, terms + terms).fetchall()
            result["truncated"] |= len(rows) > 512
            ranked = []
            for row in rows[:512]:
                if time.monotonic() > self.deadline:
                    raise TimeoutError("Dictionary lookup exceeded time budget")
                row_id, dic_id, _, expression, reading, _, rules, score, raw, _, _ = row
                if row_id in seen_rows:
                    continue
                possible = by_term.get(expression, []) + by_term.get(reading, [])
                accepted = [p for p in possible if not p[1] or p[1] in rules.split()]
                if not accepted or not isinstance(raw, str) or len(raw.encode("utf-8")) > MAX_GLOSSARY:
                    continue
                selected = min(accepted, key=lambda item: item[3])
                ranked.append((selected[3], -score, dic_id, row_id, row, selected))
            ranked.sort(key=lambda item: item[:4])
            surface_entries = 0
            surface_bytes = 0
            matched_length = len(surface.encode("utf-16-le")) // 2
            for _, _, _, row_id, row, selected in ranked:
                if time.monotonic() > self.deadline:
                    raise TimeoutError("Dictionary lookup exceeded time budget")
                if surface_entries >= MAX_SURFACE_ENTRIES or len(result["entries"]) >= MAX_ENTRIES:
                    result["truncated"] = True
                    break
                _, dic_id, title, expression, reading, def_tags, rules, score, raw, sequence, term_tags = row
                try:
                    glossary = json.loads(raw)
                except (ValueError, TypeError):
                    continue
                if not isinstance(glossary, list):
                    continue
                # Array-only legacy rows are deconjugation index payloads, not
                # human definitions (same distinction as Memento's schema).
                glossary = [value for value in glossary if not isinstance(value, list)]
                if not glossary:
                    continue
                tag_names = list(dict.fromkeys((def_tags + " " + term_tags).split()))[:64]
                tags = []
                if tag_names:
                    placeholders_tags = ",".join("?" for _ in tag_names)
                    for name, category, order, notes, tag_score in self.db.execute(
                            "SELECT name,category,ord,notes,score FROM tag_bank WHERE dic_id=? AND name IN (" + placeholders_tags + ")",
                            [dic_id] + tag_names):
                        tags.append(dict(name=name, category=category, order=order, notes=notes, score=tag_score))
                pair = (expression, reading)
                if pair not in metadata_cache:
                    metadata_cache[pair] = self.metadata(expression, reading)
                frequencies, pitch = metadata_cache[pair]
                entry = dict(matchedText=surface, matchedLength=matched_length,
                    expression=expression, reading=reading or expression,
                    dictionaryId=dic_id, dictionary=title, score=score, sequence=sequence, tags=tag_names,
                    tagDetails=tags, glossary=glossary,
                    glossaryText=[glossary_text(item)[:65536] for item in glossary],
                    deinflections=selected[2], frequencies=frequencies, pitch=pitch)
                entry_bytes = len(json.dumps(entry, ensure_ascii=False, allow_nan=False,
                                             separators=(",", ":")).encode("utf-8")) + 1
                # Keep each definition intact. A large or numerous longest
                # group cannot consume the bytes reserved for shorter groups.
                if surface_bytes + entry_bytes > MAX_SURFACE_RESPONSE:
                    result["truncated"] = True
                    continue
                if time.monotonic() > self.deadline:
                    raise TimeoutError("Dictionary lookup exceeded time budget")
                if not result["entries"]:
                    result["matchedText"] = surface
                    result["matchedLength"] = matched_length
                result["entries"].append(entry)
                seen_rows.add(row_id)
                surface_entries += 1
                surface_bytes += entry_bytes
            if surface_entries:
                matched_surfaces += 1
                if matched_surfaces >= MAX_SURFACES or len(result["entries"]) >= MAX_ENTRIES:
                    result["truncated"] |= length > 1
                    return


def send(value):
    data = json.dumps(value, ensure_ascii=False, allow_nan=False, separators=(",", ":")).encode("utf-8")
    if len(data) > MAX_RESPONSE:
        raise ValueError("Lookup response exceeds protocol limit")
    sys.stdout.buffer.write(data + b"\n")
    sys.stdout.buffer.flush()


def convert_anki_media(ffmpeg: Path, source: bytes, kind: str, format: str):
    """Only fixed export recipes; ffmpeg is spawned outside the managed game."""
    if kind == "aac" and format in ("wav", "ogg", "mp3"):
        extension, limit = "m4a", 24 << 20
        options = ["-map", "0:a:0", "-vn", "-sn", "-dn", "-map_metadata", "-1",
                   "-c:a", "aac", "-profile:a", "aac_low", "-b:a", "128k", "-ar", "48000", "-ac", "2",
                   "-threads", "1", "-movflags", "+faststart", "-f", "ipod"]
    elif kind in ("png", "jpeg") and format == "image2pipe":
        extension, limit = ("png" if kind == "png" else "jpg"), 8 << 20
        options = ["-map", "0:v:0", "-an", "-sn", "-dn", "-map_metadata", "-1"]
        if kind == "png":
            options += ["-vf", "scale=w='min(1280,iw)':h='min(720,ih)':force_original_aspect_ratio=decrease:flags=lanczos,setsar=1",
                        "-frames:v", "1", "-c:v", "png"]
        else:
            options += ["-frames:v", "1", "-c:v", "mjpeg", "-q:v", "2", "-pix_fmt", "yuvj444p"]
        options += ["-threads", "1", "-f", "image2", "-update", "1"]
    else:
        raise ValueError("Unsupported media recipe")
    if not 0 < len(source) <= (24 << 20 if kind == "aac" else 8 << 20):
        raise ValueError("Media input exceeds its bound")
    folder = tempfile.mkdtemp(prefix="wa2-anki-worker-")
    process = None
    try:
        output = Path(folder) / ("export." + extension)
        command = [str(ffmpeg), "-hide_banner", "-loglevel", "error", "-nostdin", "-n", "-threads", "1",
                   "-filter_threads", "1", "-protocol_whitelist", "pipe", "-f", format, "-i", "pipe:0"]
        command += options + ["-fs", str(limit), str(output)]
        process = subprocess.Popen(command, stdin=subprocess.PIPE, stdout=subprocess.DEVNULL, stderr=subprocess.PIPE)
        try:
            # Bound both elapsed time and private decoder diagnostics while
            # writing stdin. No communicate() buffer grows with corrupt input.
            os.set_blocking(process.stdin.fileno(), False)
            os.set_blocking(process.stderr.fileno(), False)
            with selectors.DefaultSelector() as selector:
                selector.register(process.stdin, selectors.EVENT_WRITE, "input")
                selector.register(process.stderr, selectors.EVENT_READ, "error")
                at, errors = 0, 0
                deadline = time.monotonic() + 45
                view = memoryview(source)
                while selector.get_map():
                    if time.monotonic() > deadline:
                        raise TimeoutError("Media conversion timed out")
                    for key, _ in selector.select(min(.1, max(0, deadline - time.monotonic()))):
                        if key.data == "input":
                            try:
                                at += os.write(key.fd, view[at:at + 65536])
                            except BlockingIOError:
                                continue
                            if at == len(source):
                                selector.unregister(process.stdin)
                                process.stdin.close()
                        else:
                            try:
                                chunk = os.read(key.fd, 4096)
                            except BlockingIOError:
                                continue
                            errors += len(chunk)
                            if errors > 65536:
                                raise ValueError("Media diagnostics exceeded their bound")
                            if not chunk:
                                selector.unregister(process.stderr)
                                process.stderr.close()
                process.wait(timeout=max(.01, deadline - time.monotonic()))
            if process.returncode != 0 or not output.is_file() or not 0 < output.stat().st_size < limit:
                raise ValueError("Media conversion failed")
            return output.read_bytes()
        finally:
            if process.poll() is None:
                process.kill()
            try:
                process.wait(timeout=2)
            except subprocess.TimeoutExpired:
                # Preserve the exact owned output while a writer is unconfirmed.
                pass
            if process.stdin and not process.stdin.closed:
                process.stdin.close()
            if process.stderr and not process.stderr.closed:
                process.stderr.close()
    finally:
        if process is None or process.poll() is not None:
            shutil.rmtree(folder)


def media_server(ffmpeg: Path):
    ffmpeg = ffmpeg.resolve(strict=True)
    if not ffmpeg.is_file():
        raise ValueError("Media converter is unavailable")
    os.nice(10)
    send(dict(op="ready", schema="wa2.enhanced-anki-media.v1"))
    while True:
        header = sys.stdin.buffer.readline(4097)
        if not header:
            return 0
        if len(header) > 4096 or not header.endswith(b"\n"):
            raise ValueError("Invalid media request header")
        request = json.loads(header)
        if type(request) is not dict or set(request) != {"op", "id", "kind", "format", "length"} or request["op"] != "convert":
            raise ValueError("Invalid media request fields")
        request_id, length = request["id"], request["length"]
        if type(request_id) is not int or not 0 <= request_id < 2**53 or type(length) is not int or not 0 < length <= (24 << 20):
            raise ValueError("Invalid media request bound")
        if type(request["kind"]) is not str or type(request["format"]) is not str:
            raise ValueError("Invalid media recipe types")
        source = sys.stdin.buffer.read(length)
        if len(source) != length:
            raise ValueError("Incomplete media input")
        try:
            encoded = convert_anki_media(ffmpeg, source, request["kind"], request["format"])
        except (OSError, ValueError, TimeoutError, subprocess.SubprocessError):
            # Do not echo ffmpeg diagnostics, media content or temporary paths.
            send(dict(op="result", id=request_id, ok=False, length=0, error="media_conversion_failed"))
        else:
            send(dict(op="result", id=request_id, ok=True, length=len(encoded), error=""))
            sys.stdout.buffer.write(encoded)
            sys.stdout.buffer.flush()
            del encoded
        del source, request


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--database", type=Path, default=Path.home() / "Library/Preferences/memento/dictionaries.sqlite")
    parser.add_argument("--deconjugation-data", type=Path, default=Path.home() /
                        "Library/Application Support/WA2 Native/enhanced/lookup/memento-deconjugation-v1.json")
    parser.add_argument("--media-server", action="store_true")
    parser.add_argument("--ffmpeg", type=Path)
    args = parser.parse_args()
    if args.media_server:
        if args.ffmpeg is None:
            parser.error("--media-server requires --ffmpeg")
        return media_server(args.ffmpeg)
    try:
        dictionary = Dictionary(args.database, args.deconjugation_data)
    except (OSError, sqlite3.Error, ValueError) as error:
        send(dict(op="ready", schema=SCHEMA, error=type(error).__name__ + ": " + str(error)[:300]))
        return 1
    send(dict(op="ready", schema=SCHEMA, error="", deinflectionAvailable=dictionary.deconjugator.available))
    try:
        while True:
            frame = sys.stdin.buffer.readline(MAX_REQUEST + 1)
            if not frame:
                return 0
            if len(frame) > MAX_REQUEST or not frame.endswith(b"\n"):
                send(dict(op="error", error="Oversized or incomplete lookup request"))
                return 2
            request_id = None
            try:
                request = json.loads(frame)
                if not isinstance(request, dict) or request.get("op") not in ("lookup", "quit"):
                    raise ValueError("Unknown dictionary request")
                if request["op"] == "quit":
                    send(dict(op="closed"))
                    return 0
                request_id = request.get("id")
                if type(request_id) is not int or not 0 <= request_id < 2**53:
                    raise ValueError("Lookup request id required")
                result = dictionary.lookup(request.get("text"))
                send(dict(op="result", id=request_id, result=result))
            except (OSError, sqlite3.Error, ValueError, TypeError, UnicodeError, TimeoutError) as error:
                send(dict(op="result", id=request_id, result=dict(query="", matchedText="", matchedLength=0,
                    entries=[], error=type(error).__name__ + ": " + str(error)[:300],
                    deinflectionAvailable=dictionary.deconjugator.available, truncated=False)))
    finally:
        dictionary.close()


if __name__ == "__main__":
    raise SystemExit(main())
