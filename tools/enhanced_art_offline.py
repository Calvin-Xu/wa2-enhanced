#!/usr/bin/env -S uv run --script
# /// script
# requires-python = ">=3.12,<3.14"
# dependencies = ["pillow==11.3.0"]
# ///
"""Resumable, cancellable offline artwork generation using the live worker cache.

Story artwork and typed visible-UI resources in immutable installed archives are
decoded. UI atlas cells are independent RGBA inputs, never whole-sheet stand-ins.
Plain original RGBA keys cannot stand in for runtime colour/effect variants.
Offline work pins shared objects, excluding them from temporary-cache eviction.
Progress JSON is atomic and suitable for a one-second settings-window poll.
"""
import argparse
import fcntl
import hashlib
import json
import os
from pathlib import Path
import re
import selectors
import shutil
import stat
import struct
import subprocess
import sys
import time

from enhanced_art_worker import (key_for, metadata_scale, metadata_format, output_scale_for,
                                 output_format_for, image_extent, input_extent, asset_output_scale,
                                 STANDARD_INPUT_PIXELS, TALL_CG_EXTENT)
from enhanced_art_ui_inventory import load_inventory, crop_rgba
from enhanced_art_store import MARKER, ensure_store, inspect_pair

ROOT = Path(__file__).resolve().parents[1]
GIB = 1 << 30
BASE = ("BGM.PAK", "IC/BGM.PAK", "IC/bak.pak", "IC/grp.pak", "IC/char.pak",
        "IC/VOICE.PAK", "IC/SE.PAK", "bak.pak", "script.pak", "grp.pak", "char.pak", "VOICE.PAK", "SE.PAK")
SPECIAL = ("BGM.PAK", "bak.pak", "script.pak", "grp.pak", "char.pak", "VOICE.PAK", "SE.PAK", "fnt.pak", "patch.pak")
TOOLBAR_SOURCE = "sys_00011.tga"
TOOLBAR_REGIONS = tuple([(0, 16 * i, 208, 16) for i in range(11)] +
                       [(208, 32 * i, 88, 32) for i in range(2)] +
                       [(0, 176 + 56 * i, 320, 56) for i in range(2)] +
                       [(208, 104, 120, 48)] + [(208 + 40 * i, 64, 40, 40) for i in range(3)])


def require(value, message):
    if not value:
        raise ValueError(message)


def selected_model_scale(args):
    registry = json.loads(args.registry.read_bytes())["models"]
    require(args.model in registry, "Unknown selected model")
    row = registry[args.model]
    require(row.get("filename") and row.get("runtime_eligible") is not False,
            "Selected model is not an admitted neural model")
    preferred_scale = min(3, row["native_scale"]) if args.scale is None else args.scale
    return output_scale_for(preferred_scale, row["native_scale"]), row["native_scale"]


def progress_file(output, explicit, scale, output_format="png"):
    # Preserve the historical2x default while allowing independent3x/4x resumes
    # in the same immutable-key image store without relabelling old progress.
    codec = output_format_for(output_format)
    name = ("progress.json" if scale == 2 else f"progress-{scale}x.json") if codec == "png" else f"progress-{scale}x-webp.json"
    return explicit or output / name


def estimated_bytes(input_pixels, output_scale):
    scale = output_scale_for(output_scale)
    # Advisory PNG projection preserves the old2x estimate exactly. Per-output
    # admission below uses the conservative complete RGBA bound instead.
    return round(input_pixels * 3.25 * (scale / 2) ** 2)


def source_extent_allowed(component, role, name, width, height):
    """Only the measured Base tall CG can exceed the ordinary4MP source cap."""
    try:
        input_extent(width, height)
    except ValueError:
        return False
    return width * height <= STANDARD_INPUT_PIXELS or (
        component == "base" and role == "cg" and name == "v200000.tga" and
        (width, height) == TALL_CG_EXTENT)


def resolve_uv(value):
    """Use the GUI caller's absolute executable, not its stripped PATH."""
    require(type(value) is str and Path(value).is_absolute(), "Absolute executable --uv path required")
    # Homebrew's stable executable is a symlink to a versioned Cellar binary.
    executable = Path(value).resolve(strict=True)
    require(executable.is_file() and os.access(executable, os.X_OK), "Executable --uv path required")
    return executable


def digest(raw):
    return hashlib.sha256(raw).hexdigest()


def small_work_groups(rows):
    """Batch consecutive small equal-shaped assets without reordering progress."""
    group = []
    for row in rows:
        small = row["width"] <= 256 and row["height"] <= 256 and row["width"] * row["height"] <= 16384
        identity = (row["width"], row["height"], row["output_scale"])
        if group and (not small or len(group) >= 4 or identity !=
                      (group[0]["width"], group[0]["height"], group[0]["output_scale"])):
            yield group
            group = []
        group.append(row)
        if not small:
            yield group
            group = []
    if group:
        yield group


def sha(path):
    value = hashlib.sha256()
    with path.open("rb") as stream:
        for block in iter(lambda: stream.read(4 << 20), b""):
            value.update(block)
    return value.hexdigest()


def atomic(path, value):
    data = (json.dumps(value, indent=2, allow_nan=False) + "\n").encode()
    temporary = path.with_name(path.name + f".pending-{os.getpid()}")
    with temporary.open("xb") as stream:
        stream.write(data)
        stream.flush()
        os.fsync(stream.fileno())
    os.replace(temporary, path)


def canonical(path):
    path = path.absolute()
    require(path == path.resolve() and not path.is_symlink(), "Canonical path required")
    return path


def require_output_mount(path):
    """Refuse stale external-volume paths before creating any directories."""
    path = path.absolute()
    if len(path.parts) >= 2 and path.parts[1].casefold() == "volumes":
        require(len(path.parts) >= 3, "Choose a mounted volume destination, not /Volumes")
        mount = Path("/Volumes") / path.parts[2]
        require(mount.is_dir() and not mount.is_symlink() and os.path.ismount(mount),
                "Offline output volume is not mounted: " + str(mount))


def stamp(path):
    info = path.stat()
    require(stat.S_ISREG(info.st_mode) and not path.is_symlink(), "Regular source required")
    return [info.st_dev, info.st_ino, info.st_size, info.st_mtime_ns]


def owned_output(path):
    path = canonical(path)
    require(path != ROOT and not path.is_relative_to(ROOT / "local/installed"), "Generated destination cannot contain installed assets")
    require_output_mount(path)
    path = ensure_store(path)
    return path


def source_domain(component, roles, limit, ui_inventory=None):
    """Use the JP runtime initializer's last-wins order and source CharDict."""
    from archives import index
    definition = ROOT / "runtime/godot/script/Wa2Def.cs"
    raw = definition.read_bytes()
    match = re.search(r"CharDict = new\(\)\{(.*?)\};", raw.decode(), re.S)
    require(match is not None, "Character dictionary missing")
    prefixes = sorted(set(re.findall(r'\{\s*\d+\s*,\s*"([a-z]+)"\s*\}', match.group(1))))
    require(len(prefixes) == 33, "Unexpected character prefix domain")
    prefix_pattern = "(?:" + "|".join(map(re.escape, prefixes)) + ")"
    def role(name, component):
        if re.fullmatch(r"b\d{6}\.tga", name):
            return "background"
        if re.fullmatch(r"v\d{6}\.tga", name):
            return "cg"
        if re.fullmatch(prefix_pattern + r"\d{6}\.tga", name):
            return "character"
        if ui_inventory is not None and ui_inventory.eligible(component, name):
            return "ui"
        return None
    rows, archives = [], {}
    components = ("base", "special") if component == "both" else (component,)
    for selected in components:
        lookup = {}
        for relative in BASE if selected == "base" else SPECIAL:
            path = canonical(ROOT / "local/installed" / selected / relative)
            before = stamp(path)
            kind, entries = index(path)
            require(isinstance(kind, dict) and kind.get("format") in ("KCAP-16/44", "LAC-audio-8/40")
                    and bool(entries), "Expected nonempty recognized installed archive")
            require(stamp(path) == before, "Archive changed during table read")
            archives[str(path)] = before
            for entry in entries:
                name = entry["path"].lower()
                selected_role = role(name, selected)
                if selected_role:
                    lookup[name] = dict(component=selected, role=selected_role, name=name,
                                        archive=str(path), entry=entry)
        rows.extend(lookup[name] for name in sorted(lookup) if lookup[name]["role"] in roles)
    # Dedup exact same archive member references across component views only.
    seen, unique = set(), []
    for row in sorted(rows, key=lambda row: (row["role"], row["component"], row["name"])):
        key = (row["archive"], row["entry"]["offset"], row["entry"]["size"])
        if key not in seen:
            unique.append(row)
            seen.add(key)
    require(len(unique) <= 10000, "Artwork name cap")
    # A UI source can expand into several cell jobs. Apply its explicit job
    # limit after that expansion, preserving the old story-only ordering.
    if limit and "ui" not in roles:
        unique = unique[:limit]
    return unique, archives, digest(raw)


def header_dimensions(path, entry):
    # Header-only LZSS prefix, identical history initialization as runtime images.
    with path.open("rb") as stream:
        stream.seek(entry["offset"])
        data = stream.read(min(entry["size"], 256))
    if entry["flag"]:
        require(entry["flag"] == 1 and len(data) >= 8, "Compressed header")
        stored, decoded = struct.unpack_from("<II", data)
        require(stored == entry["size"] and 18 <= decoded <= 128 << 20, "Compressed member bound")
        ring = bytearray([32]) * 0xFEE + bytearray(18)
        out, cursor, write = bytearray(), 8, 0xFEE
        while len(out) < 18:
            require(cursor < len(data), "Truncated image header")
            control = data[cursor]
            cursor += 1
            for bit in range(8):
                if len(out) >= 18:
                    break
                if control & (1 << bit):
                    require(cursor < len(data), "Truncated image literal")
                    value = data[cursor]
                    cursor += 1
                    out.append(value)
                    ring[write] = value
                    write = (write + 1) & 4095
                else:
                    require(cursor + 2 <= len(data), "Truncated image backreference")
                    lo, hi = data[cursor:cursor + 2]
                    cursor += 2
                    read = lo | (hi & 240) << 4
                    for _ in range((hi & 15) + 3):
                        value = ring[read]
                        read = (read + 1) & 4095
                        out.append(value)
                        ring[write] = value
                        write = (write + 1) & 4095
                        if len(out) >= 18:
                            break
        data = out
    require(len(data) >= 18, "Short TGA")
    width, height = struct.unpack_from("<HH", data, 12)
    require(min(width, height) > 0, "Empty image")
    return width, height


def plan(args):
    output_scale, native_scale = selected_model_scale(args)
    output_format = output_format_for(args.format)
    toolbar = getattr(args, "toolbar", False)
    if toolbar:
        require(args.roles == ["ui"] and not args.limit,
                "--toolbar requires --roles ui and cannot be combined with --limit")
    if args.output is not None:
        require_output_mount(canonical(args.output))
    ui_inventory = load_inventory() if "ui" in args.roles else None
    rows, archives, dictionary = source_domain(args.component, args.roles, args.limit, ui_inventory)
    eligible, skipped, pixels, runtime_only, vector_title_cells = [], 0, 0, 0, 0
    for row in rows:
        if toolbar and row["name"] != TOOLBAR_SOURCE:
            continue
        path = Path(row["archive"])
        require(stamp(path) == archives[str(path)], "Archive changed during planning")
        width, height = header_dimensions(path, row["entry"])
        # Preserve the old ordinary bound, admitting only this independently
        # observed Base CG beyond it. The worker separately guards its exact
        # geometry because its protocol deliberately contains no game path.
        if not source_extent_allowed(row["component"], row["role"], row["name"], width, height):
            skipped += 1
            continue
        input_extent(width, height)
        crops = (None,)
        if row["role"] == "ui":
            original_crops = ui_inventory.regions(row["component"], row["name"], width, height)
            crops = ui_inventory.regions(row["component"], row["name"], width, height,
                                         vector_text=getattr(args, "vector_text", False))
            vector_title_cells += len(original_crops) - len(crops)
            if not original_crops:
                runtime_only += 1
        for crop in crops:
            if toolbar and tuple(crop or ()) not in TOOLBAR_REGIONS:
                continue
            item = dict(row)
            if crop is not None:
                item.update(source_width=width, source_height=height, crop=list(crop))
                crop_width, crop_height = crop[2:]
            else:
                crop_width, crop_height = width, height
            item_scale = asset_output_scale(crop_width, crop_height, output_scale, native_scale)
            require(output_format != "webp" or max(crop_width, crop_height) * item_scale <= 16383,
                    "Selected output exceeds the WebP16383px dimension limit")
            item.update(width=crop_width, height=crop_height, output_scale=item_scale)
            pixels += crop_width * crop_height
            eligible.append(item)
    if args.limit and "ui" in args.roles:
        eligible = eligible[:args.limit]
        pixels = sum(row["width"] * row["height"] for row in eligible)
    for path, before in archives.items():
        require(stamp(Path(path)) == before, "Archive changed during planning")
    result = dict(schema="wa2.enhanced-art-offline-plan.v1", component=args.component,
                  roles=args.roles, model=args.model, total=len(eligible), skipped_oversize=skipped,
                  output_scale=output_scale, native_scale=native_scale, output_format=output_format,
                  input_pixels=pixels,
                  output_pixels=sum(r["width"] * r["height"] * r["output_scale"] ** 2 for r in eligible),
                  estimated_output_bytes=round(sum(r["width"] * r["height"] * r["output_scale"] ** 2 for r in eligible) * 3.25 / 4),
                  estimated_storage_is_not_guaranteed=True, original_rgba_only=True,
                  transformed_colour_variants_may_need_jit=True, char_dictionary_sha256=dictionary,
                  archives=archives, rows=eligible)
    caps = [dict(component=r["component"], name=r["name"], width=r["width"], height=r["height"],
                 requested_scale=output_scale, output_scale=r["output_scale"],
                 reason="256MiB decoded texture budget") for r in eligible if r["output_scale"] != output_scale]
    if caps:
        result.update(per_asset_scale_caps=caps, capped_assets=len(caps))
    if ui_inventory is not None:
        result.update(ui_inventory_sha256=ui_inventory.sha256, ui_crop_before_inference=True,
                      vector_text=getattr(args, "vector_text", False),
                      skipped_vector_title_cells=vector_title_cells,
                      skipped_ui_runtime_crops_only=runtime_only,
                      ui_jobs=sum(row["role"] == "ui" for row in eligible))
    if toolbar:
        components = ("base", "special") if args.component == "both" else (args.component,)
        require(all({tuple(row["crop"]) for row in eligible if row["component"] == component} ==
                    set(TOOLBAR_REGIONS) for component in components), "Toolbar catalogue is incomplete")
        result.update(toolbar_only=True, toolbar_source=TOOLBAR_SOURCE)
    return result


def decode(row, before, decoded_cache=None):
    from archives import lzss
    from phase1_fixtures import decode_tga
    path, entry = Path(row["archive"]), row["entry"]
    require(stamp(path) == before and entry["size"] <= 128 << 20, "Archive/member identity bound")
    original_size = row.get("source_width", row["width"]), row.get("source_height", row["height"])
    identity = (str(path), tuple(before), entry["offset"], entry["size"], entry["flag"], original_size)
    if decoded_cache is not None and decoded_cache.get("identity") == identity:
        raw = decoded_cache["rgba"]
    else:
        with path.open("rb") as stream:
            stream.seek(entry["offset"])
            raw = stream.read(entry["size"])
        require(len(raw) == entry["size"] and stamp(path) == before, "Input changed during extraction")
        if entry["flag"]:
            stored, size = struct.unpack_from("<II", raw)
            require(entry["flag"] == 1 and stored == len(raw), "Compressed size")
            history = set()
            raw = lzss(raw[8:], size, initial_fill=32, history_reads=history)
            require(not any(offset >= 0xFEE for offset in history), "Unmeasured image history tail")
        with decode_tga(raw) as image:
            require(image.size == original_size, "Decoded dimensions disagree with plan")
            raw = image.tobytes()
        if decoded_cache is not None:
            # One original buffer only; no decoded-image catalogue or media copy.
            decoded_cache.clear()
            decoded_cache.update(identity=identity, rgba=raw)
    if "crop" in row:
        require(row.get("role") == "ui" and row["crop"][2:] == [row["width"], row["height"]],
                "UI crop dimensions disagree with plan")
        return crop_rgba(raw, *original_size, row["crop"])
    return raw


def run(args):
    output_scale, native_scale = selected_model_scale(args)
    output_format = output_format_for(args.format)
    # GUI processes do not inherit the interactive shell's Homebrew PATH. The
    # caller must pass its configured absolute uv executable to this second hop.
    uv = resolve_uv(args.uv)
    output = owned_output(args.output)
    progress = canonical(progress_file(output, args.progress, output_scale, output_format))
    require_output_mount(progress)
    progress.parent.mkdir(parents=True, exist_ok=True)
    require(not progress.is_symlink() and not progress.is_relative_to(ROOT / "local/installed"), "Progress path refused")
    prior_progress = progress.exists()
    if prior_progress:
        old = json.loads(progress.read_bytes())
        require(old.get("schema") == "wa2.enhanced-art-offline-progress.v1" and old.get("output") == str(output),
                "Existing progress belongs to another operation")
        require(metadata_scale(old) == output_scale, "Existing progress belongs to another output scale")
        require(metadata_format(old) == output_format, "Existing progress belongs to another output format")
    cancel = progress.with_name(progress.name + ".cancel")
    require(not (output / ".offline-job.lock").is_symlink(), "Linked offline lease refused")
    lease = (output / ".offline-job.lock").open("a+b")
    fcntl.flock(lease.fileno(), fcntl.LOCK_EX | fcntl.LOCK_NB)
    # A retained cancellation belongs to the previous job, not this explicit run.
    if cancel.exists() and prior_progress:
        require(not cancel.is_symlink() and cancel.is_file(), "Linked cancel flag refused")
        cancel.unlink()
    started = time.monotonic()
    state = dict(schema="wa2.enhanced-art-offline-progress.v1", output=str(output),
                 model=args.model, output_scale=output_scale, native_scale=native_scale, output_format=output_format,
                 component=args.component, roles=args.roles, state="planning",
                 pid=os.getpid(), completed=0, total=0, cache_hits=0, elapsed_seconds=0,
                 eta_seconds=None, bytes_written=0, error=None, original_rgba_only=True)
    if getattr(args, "toolbar", False):
        state["toolbar_only"] = True
    def update():
        state["elapsed_seconds"] = round(time.monotonic() - started, 3)
        atomic(progress, state)
    update()
    if cancel.exists():
        # The settings UI can cancel immediately after Process.Start, before
        # Python has written its first progress file. Honour that fresh flag.
        state["state"] = "cancelled"
        update()
        print(json.dumps(state, allow_nan=False), flush=True)
        lease.close()
        return
    worker, log = None, None
    try:
        source_plan = plan(args)
        require(source_plan["output_scale"] == output_scale and source_plan["native_scale"] == native_scale,
                "Output scale changed during planning")
        require(source_plan["output_format"] == output_format, "Output format changed during planning")
        registry = json.loads(args.registry.read_bytes())["models"]
        row = registry[args.model]
        require(row.get("filename") and row.get("runtime_eligible") is not False, "Selected model is not an admitted neural model")
        require(type(row.get("native_scale")) is int and row["native_scale"] == native_scale,
                "Native model scale changed during planning")
        weight = args.weights / row["filename"]
        weight_sha = sha(weight)
        acquisition = json.loads(weight.with_suffix(weight.suffix + ".receipt.json").read_bytes())
        require(acquisition["sha256"] == weight_sha and acquisition["bytes"] == weight.stat().st_size and
                acquisition["url"] == row["url"] and (not row.get("sha256") or row["sha256"] == weight_sha),
                "Model acquisition identity changed")
        state.update(total=source_plan["total"], estimated_output_bytes=source_plan["estimated_output_bytes"],
                     skipped_oversize=source_plan["skipped_oversize"], input_pixels=source_plan["input_pixels"],
                     weights_sha256=weight_sha, state="starting")
        if "ui_inventory_sha256" in source_plan:
            state.update(ui_inventory_sha256=source_plan["ui_inventory_sha256"],
                         ui_crop_before_inference=True, ui_jobs=source_plan["ui_jobs"],
                         vector_text=source_plan["vector_text"],
                         skipped_vector_title_cells=source_plan["skipped_vector_title_cells"],
                         skipped_ui_runtime_crops_only=source_plan["skipped_ui_runtime_crops_only"])
        if "per_asset_scale_caps" in source_plan:
            state.update(per_asset_scale_caps=source_plan["per_asset_scale_caps"], capped_assets=source_plan["capped_assets"])
        update()
        # Check the local physical floor even when outputs target SMB. Full-job
        # storage projection is advisory: per-asset checks enforce the hard bound.
        require(shutil.disk_usage(ROOT).free >= 10 * GIB + (256 << 20), "Local storage floor: need 10 GiB plus 256 MiB workspace")
        require(shutil.disk_usage(output).free >= min(source_plan["estimated_output_bytes"], args.max_output_mib << 20) + (256 << 20),
                "Destination needs estimated artwork space plus 256 MiB reserve")
        state["job_source_sha256"] = sha(Path(__file__))
        log = (output / f"worker-{time.time_ns()}.stderr.log").open("xb")
        command = [str(uv), "run", "--offline", "--python", "3.12.8", str(ROOT / "tools/enhanced_art_worker.py"),
                   "--registry", str(args.registry.absolute()), "--weights", str(args.weights.absolute()),
                   "--cache", str(output), "--cache-kind", "offline", "--cancel-file", str(cancel),
                   "--model", args.model]
        worker = subprocess.Popen(command, stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=log, text=True, bufsize=1)
        selector = selectors.DefaultSelector()
        selector.register(worker.stdout, selectors.EVENT_READ)
        def response(seconds):
            deadline = time.monotonic() + seconds
            while time.monotonic() < deadline:
                if cancel.exists():
                    state["state"] = "cancelling"
                update()
                if selector.select(timeout=1):
                    line = worker.stdout.readline(65537)
                    require(line and len(line) <= 65536, "Worker closed or exceeded result frame")
                    return json.loads(line)
                require(worker.poll() is None, "Worker exited unexpectedly; see retained stderr log")
            raise TimeoutError("Bounded artwork worker response timed out")
        ready = response(180)
        require(ready.get("op") == "ready" and ready.get("models", {}).get(args.model) == weight_sha, "Worker model identity")
        require(ready.get("output_scales", {}).get(args.model) ==
                [scale for scale in (2, 3, 4) if scale <= native_scale], "Worker output-scale capabilities changed")
        require(ready.get("output_formats") == ["png", "webp"], "Worker output-format capabilities changed")
        require(ready.get("algorithm") == "v4-alpha-zero-extend-tile-batch" and
                ready.get("batch_max_items") == 4 and ready.get("batch_max_pixels") == 16384 and
                ready.get("batch_max_axis") == 256, "Worker small-batch capabilities changed")
        state["state"] = "running"
        work_seconds, work_pixels = 0.0, 0
        disk_bytes = sum(p.stat().st_size for p in (output / "images").iterdir() if p.is_file())
        decoded_cache = {}
        for group in small_work_groups(source_plan["rows"]):
            if cancel.exists():
                state["state"] = "cancelled"
                break
            require(shutil.disk_usage(ROOT).free >= 10 * GIB + (128 << 20), "Local storage floor reached; completed artwork retained")
            require(shutil.disk_usage(output).free >= (256 << 20), "Destination reserve reached; completed artwork retained")
            requests, identities, retained_inputs, reserved = [], [], [], 0
            for item in group:
                raw = decode(item, source_plan["archives"][item["archive"]], decoded_cache)
                rgba_sha = digest(raw)
                width, height = item["width"], item["height"]
                item_scale = item["output_scale"]
                key = key_for(rgba_sha, width, height, args.model, weight_sha, item_scale, output_format)
                if not (output / "images" / (key + "." + output_format)).exists():
                    reserved += width * height * 4 * item_scale ** 2 + (1 << 20)
                    require(disk_bytes + reserved <= args.max_output_mib << 20,
                            "Configured output budget reached; completed artwork retained")
                source = output / "inputs" / (key + ".rgba")
                if source.exists():
                    require(not source.is_symlink() and source.is_file() and source.stat().st_size == len(raw),
                            "Retained interrupted input size/type changed")
                    with source.open("rb") as stream:
                        require(stream.read(len(raw) + 1) == raw, "Retained interrupted input changed")
                else:
                    with source.open("xb") as stream:
                        stream.write(raw)
                requests.append(dict(op="upscale", model=args.model, width=width, height=height,
                                     output_scale=item_scale, output_format=output_format, rgba_sha256=rgba_sha,
                                     key=key, rgba_path=str(source)))
                identities.append((key, width, height, item_scale))
                retained_inputs.append(raw)
            tick = time.monotonic()
            # Identical source crops can legitimately share a key. Process those
            # as singles so the worker's unique batch identity guard stays strict.
            batched = len(requests) > 1 and len({r["key"] for r in requests}) == len(requests)
            if batched:
                worker.stdin.write(json.dumps(dict(op="upscale_batch", requests=requests)) + "\n")
                worker.stdin.flush()
                envelope = response(1200)
                require(envelope.get("op") == "batch_result" and type(envelope.get("results")) is list and
                        len(envelope["results"]) == len(requests), "Worker batch result count")
                results = envelope["results"]
            else:
                results = []
                for request, raw in zip(requests, retained_inputs, strict=True):
                    # Successful workers consume their input even on cache hits.
                    # Recreate an identical crop's authenticated input after its
                    # predecessor consumed it, before requesting the same key.
                    source = Path(request["rgba_path"])
                    if source.exists():
                        require(not source.is_symlink() and source.is_file() and source.stat().st_size == len(raw),
                                "Repeated input size/type changed")
                        with source.open("rb") as stream:
                            require(stream.read(len(raw) + 1) == raw, "Repeated input changed")
                    else:
                        with source.open("xb") as stream:
                            stream.write(raw)
                    worker.stdin.write(json.dumps(request) + "\n")
                    worker.stdin.flush()
                    results.append(response(1200))
            new_pixels = 0
            failure = None
            for result, (key, width, height, item_scale) in zip(results, identities, strict=True):
                require(result.get("op") == "result" and result.get("key") == key, "Worker result identity")
                if result.get("status") != "PASS":
                    if cancel.exists() and result.get("error_type") == "InterruptedError":
                        state["state"] = "cancelled"
                    elif failure is None:
                        failure = RuntimeError("Artwork worker refused: " + str(result.get("error", result)))
                    continue
                image = output / "images" / (key + "." + output_format)
                require(result.get("output_path") == str(image) and
                    result.get("output_sha256") == sha(image) and metadata_scale(result) == item_scale and
                    metadata_format(result) == output_format and
                    type(result.get("native_scale")) is int and result["native_scale"] == native_scale and
                    result.get("size") == [width * item_scale, height * item_scale] and
                    image_extent(image, output_format) == result["size"] and result.get("pinned") is True,
                        "Worker result identity/pin")
                require(inspect_pair(output, key).pinned, "Shared offline object must have an authenticated pin")
                state["completed"] += 1
                if result.get("cache_hit"):
                    state["cache_hits"] += 1
                if result.get("cache_written") is True:
                    written = image.stat().st_size + image.with_suffix(".json").stat().st_size
                    state["bytes_written"] += written
                    new_pixels += width * height
            if new_pixels:
                work_seconds += time.monotonic() - tick
                work_pixels += new_pixels
            # The shared worker may have evicted old temporary pairs after
            # pinning this result. Keep quota/progress based on current bytes,
            # rather than accumulating writes that no longer exist on disk.
            disk_bytes = sum(p.stat().st_size for p in (output / "images").iterdir() if p.is_file())
            remaining = sum(row["width"] * row["height"] for row in source_plan["rows"][state["completed"]:])
            state["eta_seconds"] = round(remaining * work_seconds / work_pixels, 1) if work_pixels else None
            update()
            if failure is not None:
                raise failure
            if state["state"] == "cancelled":
                break
        else:
            state.update(state="complete", eta_seconds=0)
        state["total_cache_bytes"] = disk_bytes
    except BaseException as exc:
        state.update(state="failed", error=f"{type(exc).__name__}: {str(exc)[:1000]}")
        raise
    finally:
        if worker is not None:
            try:
                worker.stdin.write('{"op":"quit"}\n')
                worker.stdin.flush()
                worker.wait(timeout=10)
            except (OSError, BrokenPipeError, subprocess.TimeoutExpired):
                worker.terminate()
                try:
                    worker.wait(timeout=5)
                except subprocess.TimeoutExpired:
                    worker.kill()
                    worker.wait()
        if log is not None:
            log.close()
        update()
        print(json.dumps(state, allow_nan=False), flush=True)
        lease.close()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("action", choices=("plan", "run", "status", "cancel"))
    parser.add_argument("--component", choices=("base", "special", "both"), default="base")
    parser.add_argument("--roles", default="background,cg")
    parser.add_argument("--vector-text", action="store_true",
                        help="Skip primary title lettering supplied by the vector-text renderer")
    parser.add_argument("--toolbar", action="store_true",
                        help="With --roles ui, prepare only the 19 static dialogue toolbar overlay cells")
    parser.add_argument("--model", default="ultrasharp-v2")
    parser.add_argument("--scale", type=int, choices=(2, 3, 4), default=None,
                        help="Output multiplier;default3x for native4x models,2x for native2x models")
    parser.add_argument("--format", choices=("png", "webp"), default="png",
                        help="Output storage container;WebP is lossless with exact RGBA")
    parser.add_argument("--registry", type=Path, default=ROOT / "research/enhanced/upscaler-candidates-v1.json")
    parser.add_argument("--weights", type=Path, default=ROOT / "local/enhanced/models")
    parser.add_argument("--output", type=Path)
    parser.add_argument("--progress", type=Path)
    parser.add_argument("--uv", default=shutil.which("uv"),
                        help="Absolute uv executable for the worker;GUI callers must pass their configured path")
    parser.add_argument("--limit", type=int, default=0)
    parser.add_argument("--max-output-mib", type=int, default=8192)
    args = parser.parse_args()
    args.roles = ["background", "cg", "character", "ui"] if args.roles == "all" else args.roles.split(",")
    require(bool(args.roles) and len(set(args.roles)) == len(args.roles) and
            set(args.roles) <= {"background", "cg", "character", "ui"}, "Unknown artwork roles")
    require(0 <= args.limit <= 10000 and 256 <= args.max_output_mib <= 32768, "Bounded limit/output budget")
    if args.action in ("status", "cancel"):
        require(args.progress is not None or args.output is not None, "status/cancel requires --progress or --output")
        scale = args.scale if args.scale is not None else selected_model_scale(args)[0]
        progress = canonical(progress_file(args.output, args.progress, scale, args.format))
        value = json.loads(progress.read_bytes())
        require(value.get("schema") == "wa2.enhanced-art-offline-progress.v1", "Progress owner mismatch")
        require(metadata_scale(value) == scale, "Progress belongs to another output scale")
        require(metadata_format(value) == args.format, "Progress belongs to another output format")
        if args.action == "cancel":
            flag = progress.with_name(progress.name + ".cancel")
            require(not flag.is_symlink(), "Linked cancel flag refused")
            with flag.open("a") as stream:
                stream.write("cancel\n")
        print(json.dumps(value, allow_nan=False))
    elif args.action == "plan":
        value = plan(args)
        value.pop("rows")
        value.pop("archives")
        print(json.dumps(value, allow_nan=False))
    else:
        require(args.output is not None, "run requires --output")
        run(args)


if __name__ == "__main__":
    main()
