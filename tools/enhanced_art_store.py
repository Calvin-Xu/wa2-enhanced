#!/usr/bin/env -S uv run --script
# /// script
# requires-python = ">=3.12,<3.14"
# dependencies = []
# ///
"""One authenticated generated-art store, with persistent offline pins.

The caller holds exclusive_lease for publication, pin changes or eviction. Image
keys and pixels retain the existing worker contract. Unknown/partial files and
invalid pins are preserved; only authenticated complete image/metadata pairs are
eligible for housekeeping. This module never imports the neural worker.
"""
import argparse
from contextlib import contextmanager
from dataclasses import dataclass
from datetime import datetime, timezone
import fcntl
import hashlib
import json
import os
from pathlib import Path
import re
import stat
import struct
import sys

MARKER = {"schema": "wa2.enhanced-art-store.v1", "generated_only": True}
PIN_SCHEMA = "wa2.enhanced-art-pin.v1"
ALGORITHM = "v4-alpha-zero-extend-tile-batch"
SUPPORTED_ALGORITHMS = frozenset(("v3-alpha-zero-extend", ALGORITHM))
ALPHA_RGB_POLICY = "alpha0-nearest-visible-v1"
OUTPUT_LIMIT = 80 << 20
HASH = re.compile(r"[0-9a-f]{64}\Z")
PAIR_NAME = re.compile(r"[0-9a-f]{64}\.json\Z")
MODEL = re.compile(r"[A-Za-z0-9][A-Za-z0-9._-]{0,99}\Z")


def canonical(path):
    path = Path(path).absolute()
    if path != path.resolve() or path.is_symlink():
        raise ValueError("Canonical generated-art path required")
    return path


def require_mount(path):
    if len(path.parts) >= 2 and path.parts[1].casefold() == "volumes":
        if len(path.parts) < 3:
            raise ValueError("Choose a mounted volume, not /Volumes")
        mount = Path("/Volumes") / path.parts[2]
        if not mount.is_dir() or mount.is_symlink() or not os.path.ismount(mount):
            raise ValueError("Generated-art volume is not mounted")


def atomic_json(path, value):
    temporary = path.with_name(path.name + f".pending-{os.getpid()}")
    with temporary.open("xb") as stream:
        stream.write((json.dumps(value, sort_keys=True, allow_nan=False) + "\n").encode())
        stream.flush()
        os.fsync(stream.fileno())
    os.replace(temporary, path)


def regular(path, maximum):
    info = path.lstat()
    if not stat.S_ISREG(info.st_mode) or info.st_nlink != 1 or not 0 < info.st_size <= maximum:
        raise ValueError("Bounded unlinked regular generated file required")
    return info


def stable(info):
    return (info.st_dev, info.st_ino, info.st_mode, info.st_nlink, info.st_size, info.st_mtime_ns)


def read_json(path, maximum=65536):
    before = regular(path, maximum)
    raw = path.read_bytes()
    value = json.loads(raw)
    if type(value) is not dict or stable(path.lstat()) != stable(before):
        raise ValueError("Generated JSON changed or is not an object")
    return value, raw, before


def sha(path):
    digest = hashlib.sha256()
    with path.open("rb") as stream:
        for block in iter(lambda: stream.read(4 << 20), b""):
            digest.update(block)
    return digest.hexdigest()


def ensure_store(path, create=True):
    path = canonical(path)
    require_mount(path)
    if not path.exists():
        if not create:
            raise FileNotFoundError("Generated-art store is absent")
        path.mkdir(parents=True)
    if not path.is_dir():
        raise ValueError("Generated-art store must be a directory")
    marker = path / ".wa2-art-cache.json"
    if marker.exists() or marker.is_symlink():
        if read_json(marker, 1024)[0] != MARKER:
            raise ValueError("Unified generated-art store marker required; migrate the old store first")
    else:
        if not create or any(path.iterdir()):
            raise ValueError("Refuse nonempty or unowned generated-art store")
        atomic_json(marker, MARKER)
    for name in ("inputs", "images", "pins"):
        folder = path / name
        if folder.is_symlink() or folder.exists() and not folder.is_dir():
            raise ValueError("Linked/non-directory generated-art extent refused")
        if create:
            folder.mkdir(exist_ok=True)
        elif not folder.is_dir():
            raise ValueError("Generated-art extent is missing")
    return path


@contextmanager
def exclusive_lease(path):
    path = ensure_store(path)
    fd = os.open(path / ".worker.lock", os.O_RDWR | os.O_CREAT | os.O_NOFOLLOW, 0o600)
    with os.fdopen(fd, "r+b") as lease:
        info = os.fstat(lease.fileno())
        if not stat.S_ISREG(info.st_mode) or info.st_nlink != 1:
            raise ValueError("Regular generated-art lease required")
        fcntl.flock(lease.fileno(), fcntl.LOCK_EX | fcntl.LOCK_NB)
        yield path


def key_for(source_sha, width, height, model, weights_sha, output_scale=2, output_format="png", algorithm=ALGORITHM):
    if algorithm not in SUPPORTED_ALGORITHMS:
        raise ValueError("Unsupported generated-art algorithm")
    identity = f"{source_sha}|{width}|{height}|{model}|{weights_sha}|{output_scale}|{algorithm}"
    if output_format == "webp":
        identity += "|webp-lossless-v1"
    return hashlib.sha256(identity.encode()).hexdigest()


def image_extent(path, codec):
    with path.open("rb") as stream:
        size = os.fstat(stream.fileno()).st_size
        header = stream.read(33)
    if codec == "png":
        if (len(header) != 33 or header[:8] != b"\x89PNG\r\n\x1a\n" or
                header[8:16] != b"\x00\x00\x00\rIHDR" or header[24:29] != b"\x08\x06\x00\x00\x00"):
            raise ValueError("Generated output must be RGBA8 PNG")
        return list(struct.unpack_from(">II", header, 16))
    if (codec != "webp" or not 26 <= size <= OUTPUT_LIMIT or len(header) < 25 or
            header[:4] != b"RIFF" or header[8:16] != b"WEBPVP8L" or
            struct.unpack_from("<I", header, 4)[0] + 8 != size):
        raise ValueError("Bounded lossless WebP required")
    length = struct.unpack_from("<I", header, 16)[0]
    bits = struct.unpack_from("<I", header, 21)[0]
    if length < 5 or length + (length & 1) + 20 != size or header[20] != 0x2f or bits >> 29:
        raise ValueError("Single VP8L WebP required")
    extent = [1 + (bits & 0x3fff), 1 + ((bits >> 14) & 0x3fff)]
    if max(extent) > 16383:
        raise ValueError("WebP extent bound")
    return extent


@dataclass(frozen=True)
class Pair:
    key: str
    image: Path
    metadata: Path
    value: dict
    raw: bytes
    image_info: object
    metadata_info: object
    pin: Path
    pin_value: dict | None
    pin_raw: bytes | None
    pin_info: object | None

    @property
    def pinned(self):
        return self.pin_value is not None

    @property
    def bytes(self):
        return self.image_info.st_size + self.metadata_info.st_size + (self.pin_info.st_size if self.pin_info else 0)


def _read_pair_identity(store, key, models=None):
    """Small immutable metadata only; never authenticates the image payload."""
    store = Path(store)
    if type(key) is not str or not HASH.fullmatch(key):
        raise ValueError("Generated-art key required")
    metadata = store / "images" / (key + ".json")
    if not metadata.exists() and not metadata.is_symlink():
        return None
    value, raw, meta_info = read_json(metadata)
    codec, scale = value.get("output_format", "png"), value.get("output_scale", 2)
    algorithm = value.get("algorithm")
    size = value.get("size")
    native = value.get("native_scale")
    model = value.get("model")
    source_sha, weights_sha = value.get("rgba_sha256"), value.get("weights_sha256")
    if (codec not in ("png", "webp") or type(scale) is not int or scale not in (2, 3, 4) or
            type(native) is not int or native not in (2, 4) or scale > native or
            type(model) is not str or not MODEL.fullmatch(model) or
            type(source_sha) is not str or not HASH.fullmatch(source_sha) or
            type(weights_sha) is not str or not HASH.fullmatch(weights_sha) or
            type(size) is not list or len(size) != 2 or
            any(type(x) is not int or x <= 0 or x % scale for x in size)):
        raise ValueError("Generated-art metadata domain")
    width, height = size[0] // scale, size[1] // scale
    if ((width * height > 4 * 1024 * 1024 and (width, height) != (1280, 3362)) or
            size[0] * size[1] * 4 > 256 << 20 or
            value.get("generated_only") is not True or value.get("key") != key or
            type(algorithm) is not str or algorithm not in SUPPORTED_ALGORITHMS or
            value.get("alpha_rgb_policy") != ALPHA_RGB_POLICY or
            key != key_for(source_sha, width, height, model, weights_sha, scale, codec, algorithm)):
        raise ValueError("Generated-art identity mismatch")
    if models is not None:
        selected = models.get(model)
        if selected is None or selected["sha256"] != weights_sha or selected["native_scale"] != native:
            raise ValueError("Generated-art model identity mismatch")
    if type(value.get("output_sha256")) is not str or not HASH.fullmatch(value["output_sha256"]):
        raise ValueError("Generated-art output digest required")
    return metadata, value, raw, meta_info, codec, size


def inspect_pair(store, key, models=None):
    """Authenticate one complete pair and optional exact pin; absent pairs return None.

    models, when provided, may authenticate a known model's weight/native scale.
    Omitting it still verifies the complete self-addressed supported-algorithm
    metadata, allowing global retention across model switches without inference.
    """
    store = Path(store)
    identity = _read_pair_identity(store, key, models)
    if identity is None:
        return None
    metadata, value, raw, meta_info, codec, size = identity
    image = store / "images" / (key + "." + codec)
    image_info = regular(image, OUTPUT_LIMIT)
    if (type(value.get("output_sha256")) is not str or not HASH.fullmatch(value["output_sha256"]) or
            sha(image) != value["output_sha256"] or image_extent(image, codec) != size or
            stable(image.lstat()) != stable(image_info) or stable(metadata.lstat()) != stable(meta_info)):
        raise ValueError("Generated-art output changed")
    pin = store / "pins" / (key + ".json")
    pin_value = pin_raw = pin_info = None
    if pin.exists() or pin.is_symlink():
        pin_value, pin_raw, pin_info = read_json(pin, 4096)
        if pin_value != {"schema": PIN_SCHEMA, "key": key, "output_sha256": value["output_sha256"]}:
            raise ValueError("Generated-art pin identity mismatch; retained")
    return Pair(key, image, metadata, value, raw, image_info, meta_info, pin, pin_value, pin_raw, pin_info)


def authenticated_pairs(store, models=None):
    for path in sorted((Path(store) / "images").glob("*.json")):
        if not PAIR_NAME.fullmatch(path.name):
            continue
        try:
            pair = inspect_pair(store, path.stem, models)
            if pair is not None:
                yield pair
        except (OSError, ValueError, KeyError, TypeError):
            # Unknown versions, corrupt data and mismatched pins are preserved.
            continue


def pin_pair(store, key):
    """Pin a completed pair under the caller's exclusive worker lease."""
    pair = inspect_pair(store, key)
    if pair is None:
        raise ValueError("Cannot pin an absent generated-art pair")
    value = {"schema": PIN_SCHEMA, "key": key, "output_sha256": pair.value["output_sha256"]}
    if not pair.pinned:
        atomic_json(pair.pin, value)
    # Check the exact published bytes and association before returning success.
    if inspect_pair(store, key).pin_value != value:
        raise ValueError("Generated-art pin publication changed")
    return value


def unchanged(pair):
    if (stable(pair.image.lstat()) != stable(pair.image_info) or
            stable(pair.metadata.lstat()) != stable(pair.metadata_info) or
            pair.metadata.read_bytes() != pair.raw or sha(pair.image) != pair.value["output_sha256"]):
        return False
    if pair.pinned:
        return stable(pair.pin.lstat()) == stable(pair.pin_info) and pair.pin.read_bytes() == pair.pin_raw
    return not pair.pin.exists() and not pair.pin.is_symlink()


def remove_pair(pair):
    if not unchanged(pair):
        raise ValueError("Generated-art pair changed before deletion")
    # Remove the pin last: an interrupted clear leaves only a retained orphan
    # pin, never an image that can silently change from pinned to temporary.
    pair.image.unlink()
    pair.metadata.unlink()
    if pair.pinned:
        pair.pin.unlink()


def trim_unpinned(store, protected_images=(), budget_mib=1024, models=None):
    if type(budget_mib) is not int or not 64 <= budget_mib <= 2048:
        raise ValueError("Generated-art temporary budget must be64..2048MiB")
    protected = {Path(path) for path in protected_images}
    # The global temporary budget deliberately includes all self-authenticated
    # current-algorithm models, not merely the one active in this worker.
    pairs = []
    for path in sorted((Path(store) / "images").glob("*.json")):
        if not PAIR_NAME.fullmatch(path.name):
            continue
        pin = Path(store) / "pins" / path.name
        # Any exact pin protects this key, including a malformed/orphan pin
        # retained for inspection. Skip before opening or hashing its image:
        # a large offline library is outside the temporary retention budget.
        if pin.exists() or pin.is_symlink():
            continue
        try:
            pair = inspect_pair(store, path.stem)
            if pair is not None and not pair.pinned:
                pairs.append(pair)
        except (OSError, ValueError, KeyError, TypeError):
            continue
    total = before = sum(pair.bytes for pair in pairs)
    count = 0
    for pair in sorted(pairs, key=lambda pair: (pair.metadata_info.st_mtime_ns, pair.key)):
        if total <= budget_mib << 20:
            break
        if pair.image in protected:
            continue
        if not unchanged(pair):
            raise ValueError("Generated-art pair changed during eviction")
        remove_pair(pair)
        total -= pair.bytes
        count += 1
    return dict(qualified_bytes_before=before, qualified_bytes_after=total, evicted_pairs=count,
                qualified_budget_met=total <= budget_mib << 20, pinned_untouched=True,
                includes_all_admissible_models=True, includes_unknown_or_partial_files=False)


def _usage_entry(store, key):
    """Advisory accounting only; this receipt cannot authorize reuse or removal.

    Do not open/hash image payloads merely to display their disk usage. Readers,
    publication, pinning and removal continue through inspect_pair/unchanged.
    """
    identity = _read_pair_identity(store, key)
    if identity is None:
        return None
    metadata, value, _, meta_info, codec, _ = identity
    image = store / "images" / (key + "." + codec)
    image_info = regular(image, OUTPUT_LIMIT)
    pin = store / "pins" / (key + ".json")
    pinned = False
    pin_info = None
    if pin.exists() or pin.is_symlink():
        pin_value, _, pin_info = read_json(pin, 4096)
        if pin_value != {"schema": PIN_SCHEMA, "key": key, "output_sha256": value["output_sha256"]}:
            raise ValueError("Generated-art pin identity mismatch; retained")
        pinned = True
    if (stable(image.lstat()) != stable(image_info) or
            stable(metadata.lstat()) != stable(meta_info) or
            pinned and stable(pin.lstat()) != stable(pin_info) or
            not pinned and (pin.exists() or pin.is_symlink())):
        raise ValueError("Generated-art accounting entry changed")
    return pinned, image_info.st_size + meta_info.st_size + (pin_info.st_size if pinned else 0)


def store_status(store):
    store = ensure_store(store, create=False)
    entries = []
    for path in (store / "images").glob("*.json"):
        if not PAIR_NAME.fullmatch(path.name):
            continue
        try:
            entry = _usage_entry(store, path.stem)
            if entry is not None:
                entries.append(entry)
        except (OSError, ValueError, KeyError, TypeError):
            continue
    pinned = [size for pin, size in entries if pin]
    unpinned = [size for pin, size in entries if not pin]
    # Include root progress/logs and retained quarantine material in the visible
    # footprint. Never follow links or recurse without a bound, even in a marked
    # store. A live writer can change this advisory snapshot while it is read.
    total_files = total_bytes = visited = 0
    complete = True
    pending = [(store, 0)]
    while pending and complete:
        directory, depth = pending.pop()
        for path in directory.iterdir():
            visited += 1
            if visited > 100000:
                complete = False
                break
            try:
                info = path.lstat()
            except FileNotFoundError:
                continue
            if stat.S_ISDIR(info.st_mode):
                if depth < 8:
                    pending.append((path, depth + 1))
                else:
                    complete = False
            else:
                total_files += 1
                total_bytes += info.st_size if stat.S_ISREG(info.st_mode) else 0
    qualified_files = sum(3 if pin else 2 for pin, _ in entries)
    qualified_bytes = sum(size for _, size in entries)
    temporary_bytes = sum(unpinned)
    return dict(schema="wa2.enhanced-art-store-status.v2", status="PASS", store=str(store),
                accounting="metadata-and-file-stat", image_payloads_authenticated=False,
                pinned_count=len(pinned), pinned_bytes=sum(pinned),
                unpinned_count=len(unpinned), unpinned_bytes=temporary_bytes,
                temporary_budget_mib=1024, temporary_budget_met=temporary_bytes <= 1024 << 20,
                snapshot_is_live=True,
                total_store_bytes=total_bytes, footprint_complete=complete,
                preserved_other_files=max(0, total_files - qualified_files),
                preserved_other_bytes=max(0, total_bytes - qualified_bytes))


def clear(store, kind, receipt):
    if kind not in ("temporary", "pinned", "all"):
        raise ValueError("Clear kind must be temporary, pinned or all")
    store, receipt = canonical(store), canonical(receipt)
    if receipt == store or store in receipt.parents or receipt.exists() or receipt.is_symlink():
        raise ValueError("Create-new receipt outside generated-art store required")
    receipt.parent.mkdir(parents=True, exist_ok=True)
    with exclusive_lease(store):
        pairs = [pair for pair in authenticated_pairs(store)
                 if kind == "all" or pair.pinned == (kind == "pinned")]
        result = dict(schema="wa2.enhanced-art-store-clear.v1", status="PREPARED", kind=kind,
                      store=str(store), utc=datetime.now(timezone.utc).isoformat(),
                      pairs=len(pairs), bytes=sum(pair.bytes for pair in pairs),
                      unknown_partial_and_failures_preserved=True,
                      pinned_untouched=kind == "temporary",
                      manifest_sha256=hashlib.sha256(json.dumps([
                          [pair.key, pair.value["output_sha256"], pair.pinned, pair.bytes]
                          for pair in pairs], separators=(",", ":")).encode()).hexdigest())
        with receipt.open("x") as stream:
            json.dump(result, stream); stream.flush(); os.fsync(stream.fileno())
        # Preflight the complete selected extent before removing its first pair.
        if any(not unchanged(pair) for pair in pairs):
            raise ValueError("Generated-art clear extent changed")
        for pair in pairs:
            remove_pair(pair)
        result["status"] = "PASS"
        atomic_json(receipt, result)
        return result


def serve_status(store):
    """Closed read-only protocol; the store/path and operation cannot be changed.

    Initialization and deletion remain separate explicit CLI actions. Every
    report uses the existing metadata validator and never takes a writer lease.
    EOF exits cleanly; malformed/oversized input closes the session.
    """
    store = ensure_store(store, create=False)
    incoming, outgoing = sys.stdin.buffer, sys.stdout.buffer
    outgoing.write(b"READY\n")
    outgoing.flush()
    previous = 0
    while True:
        raw = incoming.readline(1025)
        if not raw:
            return
        if len(raw) > 1024 or not raw.endswith(b"\n"):
            raise ValueError("Bounded status request line required")
        request = json.loads(raw)
        if (type(request) is not dict or set(request) != {"id", "action"} or
                request["action"] != "status" or type(request["id"]) is not int or
                request["id"] != previous + 1 or request["id"] > (1 << 53) - 1):
            raise ValueError("Only the next read-only status request is accepted")
        previous = request["id"]
        try:
            result = dict(store_status(store), id=previous)
        except (OSError, ValueError, KeyError, TypeError) as error:
            result = dict(schema="wa2.enhanced-art-store-status.v2", status="FAIL",
                          store=str(store), id=previous, error=str(error)[:512])
        response = (json.dumps(result, allow_nan=False, separators=(",", ":")) + "\n").encode()
        if len(response) > 4096:
            raise ValueError("Status response exceeds protocol bound")
        outgoing.write(response)
        outgoing.flush()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    sub = parser.add_subparsers(dest="command", required=True)
    initialize = sub.add_parser("init")
    initialize.add_argument("--store", type=Path, required=True)
    report = sub.add_parser("status")
    report.add_argument("--store", type=Path, required=True)
    serving = sub.add_parser("serve-status")
    serving.add_argument("--store", type=Path, required=True)
    clean = sub.add_parser("clear")
    clean.add_argument("--store", type=Path, required=True)
    clean.add_argument("--kind", choices=("temporary", "pinned", "all"), required=True)
    clean.add_argument("--receipt", type=Path, required=True)
    args = parser.parse_args()
    if args.command == "serve-status":
        serve_status(args.store)
        return
    if args.command == "init":
        with exclusive_lease(args.store) as store:
            result = dict(schema="wa2.enhanced-art-store-init.v1", status="PASS", store=str(store))
    elif args.command == "status":
        # A live read never blocks/interrupts the worker. Atomically published
        # metadata/stat snapshots are counted without reading image payloads.
        # A concurrent change may briefly classify an object as other content.
        # This advisory report never authorizes cache reuse, pinning or removal.
        result = store_status(args.store)
    else:
        result = clear(args.store, args.kind, args.receipt)
    print(json.dumps(result, allow_nan=False))


if __name__ == "__main__":
    main()
