#!/usr/bin/env -S uv run --script
# /// script
# requires-python = ">=3.12,<3.14"
# dependencies = []
# ///
"""Independent read-only JSONL lookup of authenticated generated artwork.

No producer lease, tensor imports, inference, image conversion, or publication.
PASS dimensions are output pixels. Incomplete publication returns RETRY; a
present corrupt object or orphan pin returns FAILED rather than a cache miss.
"""
import sys
sys.dont_write_bytecode = True

import argparse
import json
from pathlib import Path
import stat

import enhanced_art_store as store

MAX_FRAME = 8192
OUTPUT_SCALES = (2, 3, 4)
OUTPUT_FORMATS = ("png", "webp")
STANDARD_INPUT_PIXELS = 4 * 1024 * 1024
TALL_CG_EXTENT = (1280, 3362)
TEXTURE_RGBA_BUDGET = 256 << 20


def need(value, message):
    if not value:
        raise ValueError(message)


def strict_json(raw):
    def members(pairs):
        value = {}
        for key, child in pairs:
            need(key not in value, "Duplicate JSON member")
            value[key] = child
        return value
    def constant(value):
        raise ValueError("Non-finite JSON value")
    try:
        return json.loads(raw, object_pairs_hook=members, parse_constant=constant)
    except RecursionError:
        raise ValueError("JSON nesting exceeds reader bound") from None


def read_document(path, maximum):
    info = store.regular(path, maximum)
    raw = path.read_bytes()
    value = strict_json(raw)
    need(type(value) is dict and store.stable(path.lstat()) == store.stable(info),
         "JSON input changed or is not an object")
    return value, info


def authenticated_model(registry_path, weights, name):
    """Same acquisition receipt, optional registry digest and native-scale gate as worker."""
    need(type(name) is str and store.MODEL.fullmatch(name), "Selected model name required")
    registry_path, weights = store.canonical(registry_path), store.canonical(weights)
    registry, registry_info = read_document(registry_path, 1 << 20)
    models = registry.get("models")
    need(type(models) is dict and name in models, "Unknown selected model")
    row = models[name]
    need(type(row) is dict and row.get("runtime_eligible") is not False, "Model is not runtime eligible")
    filename, url, native = row.get("filename"), row.get("url"), row.get("native_scale")
    need(type(filename) is str and filename not in ("", ".", "..") and
         Path(filename).name == filename and "/" not in filename and "\\" not in filename,
         "Plain model filename required")
    need(type(url) is str and bool(url) and type(native) is int and native in (2, 4),
         "Model acquisition URL and native scale required")
    need(weights.is_dir(), "Model directory is absent")
    path = store.canonical(weights / filename)
    weight_info = store.regular(path, 1 << 30)
    digest = store.sha(path)
    need(store.stable(path.lstat()) == store.stable(weight_info), "Checkpoint changed during authentication")
    receipt = path.with_suffix(path.suffix + ".receipt.json")
    acquisition, receipt_info = read_document(receipt, 65536)
    need(acquisition.get("sha256") == digest and type(acquisition.get("bytes")) is int and
         acquisition["bytes"] == weight_info.st_size and acquisition.get("url") == url,
         "Checkpoint acquisition identity changed")
    if row.get("sha256"):
        need(row["sha256"] == digest, "Author-pinned checkpoint changed")
    return dict(name=name, sha256=digest, native_scale=native), (
        (registry_path, registry_info), (path, weight_info), (receipt, receipt_info))


def request_identity(request, model):
    need(type(request) is dict and set(request) <= {
        "op", "model", "rgba_sha256", "width", "height", "output_scale", "output_format", "key"},
        "Bounded lookup object required")
    need(request.get("op") == "lookup" and request.get("model") == model["name"],
         "Lookup must name the authenticated selected model")
    source = request.get("rgba_sha256")
    need(type(source) is str and store.HASH.fullmatch(source), "RGBA SHA256 required")
    width, height = request.get("width"), request.get("height")
    need(type(width) is int and type(height) is int and min(width, height) > 0 and
         (width * height <= STANDARD_INPUT_PIXELS or (width, height) == TALL_CG_EXTENT),
         "Input dimensions outside bounded artwork domain")
    scale, codec = request.get("output_scale"), request.get("output_format")
    need(type(scale) is int and scale in OUTPUT_SCALES and scale <= model["native_scale"],
         "Admitted output scale required")
    need(codec in OUTPUT_FORMATS and type(codec) is str, "PNG or lossless WebP required")
    need(width * height * 4 * scale * scale <= TEXTURE_RGBA_BUDGET,
         "Use the per-asset capped output scale")
    need(codec != "webp" or max(width, height) * scale <= 16383, "WebP extent exceeds16383px")
    key = store.key_for(source, width, height, model["name"], model["sha256"], scale, codec)
    need("key" not in request or request["key"] == key, "Input/model/cache-key mismatch")
    return source, width, height, scale, codec, key


def snapshot(paths):
    result = []
    for path in paths:
        try:
            info = path.lstat()
        except FileNotFoundError:
            result.append(None)
            continue
        need(stat.S_ISREG(info.st_mode) and info.st_nlink == 1, "Linked or non-regular cache object refused")
        result.append((*store.stable(info), info.st_ctime_ns))
    return result


class CacheReader:
    def __init__(self, registry, weights, name, cache):
        self.model, self.model_inputs = authenticated_model(registry, weights, name)
        self.cache = store.canonical(cache)
        store.require_mount(self.cache)
        if self.cache.exists():
            store.ensure_store(self.cache, create=False)

    def ready(self):
        name = self.model["name"]
        return dict(op="ready", status="PASS", models={name: self.model["sha256"]},
                    native_scales={name: self.model["native_scale"]},
                    output_scales={name: [x for x in OUTPUT_SCALES if x <= self.model["native_scale"]]},
                    output_formats=list(OUTPUT_FORMATS), algorithm=store.ALGORITHM, read_only=True)

    def candidate(self, source, width, height, scale, codec):
        key = store.key_for(source, width, height, self.model["name"], self.model["sha256"], scale, codec)
        image = self.cache / "images" / (key + "." + codec)
        metadata = image.with_suffix(".json")
        pin = self.cache / "pins" / (key + ".json")
        other = image.with_suffix(".png" if codec == "webp" else ".webp")
        paths = image, metadata, pin, other
        before = snapshot(paths)
        if before[3] is not None:
            raise ValueError("Unexpected codec object under cache key")
        if before[0] is None or before[1] is None:
            if before[2] is not None:
                raise ValueError("Orphan generated-art pin retained")
            if before[0] is not None or before[1] is not None:
                return dict(status="RETRY", key=key, reason="incomplete_publication")
            return None
        try:
            pair = store.inspect_pair(self.cache, key, {self.model["name"]: self.model})
        except (OSError, ValueError, KeyError, TypeError):
            if snapshot(paths) != before:
                return dict(status="RETRY", key=key, reason="publication_changed")
            raise
        if snapshot(paths) != before or pair is None:
            return dict(status="RETRY", key=key, reason="publication_changed")
        value = pair.value
        need(value.get("algorithm") == store.ALGORITHM and value.get("model") == self.model["name"] and
             value.get("rgba_sha256") == source and value.get("output_scale", 2) == scale and
             value.get("output_format", "png") == codec and value["size"] == [width * scale, height * scale],
             "Cached artwork differs from requested identity")
        return dict(status="PASS", key=key, width=value["size"][0], height=value["size"][1],
                    source_width=width, source_height=height, output_scale=scale, output_format=codec,
                    output_path=str(pair.image), output_sha256=value["output_sha256"], pinned=pair.pinned)

    def lookup(self, request):
        request_key = None
        try:
            source, width, height, scale, codec, request_key = request_identity(request, self.model)
            for path, info in self.model_inputs:
                need(store.stable(path.lstat()) == store.stable(info),
                     "Authenticated model inputs changed; restart the reader")
            store.canonical(self.cache)
            if not self.cache.exists():
                store.require_mount(self.cache)
                return dict(op="result", status="MISS", request_key=request_key)
            store.ensure_store(self.cache, create=False)
            for candidate_scale in reversed(OUTPUT_SCALES):
                if candidate_scale > scale:
                    continue
                for candidate_codec in (codec, "png" if codec == "webp" else "webp"):
                    if candidate_codec == "webp" and max(width, height) * candidate_scale > 16383:
                        continue
                    result = self.candidate(source, width, height, candidate_scale, candidate_codec)
                    if result is not None:
                        return dict(op="result", request_key=request_key, **result)
            return dict(op="result", status="MISS", request_key=request_key)
        except (OSError, ValueError, KeyError, TypeError, RecursionError) as error:
            return dict(op="result", status="FAILED", request_key=request_key,
                        error_type=type(error).__name__, error=str(error)[:400])


def send(value):
    raw = json.dumps(value, allow_nan=False, separators=(",", ":"))
    need(len(raw.encode()) <= 16384, "Bounded lookup reply required")
    sys.stdout.write(raw + "\n")
    sys.stdout.flush()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("registry", "weights", "cache"):
        parser.add_argument("--" + name, required=True, type=Path)
    parser.add_argument("--model", required=True)
    args = parser.parse_args()
    try:
        reader = CacheReader(args.registry, args.weights, args.model, args.cache)
    except (OSError, ValueError, KeyError, TypeError) as error:
        send(dict(op="ready", status="FAILED", models={}, error_type=type(error).__name__, error=str(error)[:400]))
        return 1
    send(reader.ready())
    while raw := sys.stdin.buffer.readline(MAX_FRAME + 1):
        if len(raw) > MAX_FRAME or not raw.endswith(b"\n"):
            send(dict(op="result", status="FAILED", error_type="ValueError", error="Oversized or incomplete lookup frame"))
            return 1
        try:
            request = strict_json(raw)
        except (ValueError, UnicodeError) as error:
            send(dict(op="result", status="FAILED", error_type=type(error).__name__, error=str(error)[:400]))
            continue
        send(reader.lookup(request))
    return 0


if __name__ == "__main__":
    sys.exit(main())
