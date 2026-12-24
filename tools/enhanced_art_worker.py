#!/usr/bin/env -S uv run --script
# /// script
# requires-python = ">=3.12,<3.14"
# dependencies = ["torch==2.14.1", "torchvision==0.29.1", "spandrel==0.4.2", "pillow==11.3.0", "numpy==2.5.4", "safetensors==0.8.0", "scipy==1.17.0"]
# ///
"""Persistent on-device SR worker; bounded authenticated cache, JSON lines stdio.

Only generated cache inputs/outputs are written. Game files and state are never
opened. Parent process retains original textures until authenticated completion.
"""
import argparse
import fcntl
import hashlib
import json
import os
from pathlib import Path
import re
import stat
import struct
import sys
import time

from enhanced_art_store import ensure_store, pin_pair, inspect_pair, trim_unpinned
from enhanced_art_batch import (DEFAULT_BATCH_SIZE, upscale_rgb, upscale_small_images,
                                SMALL_BATCH_MAX_ITEMS, SMALL_BATCH_MAX_PIXELS, SMALL_BATCH_MAX_AXIS)

ALGORITHM = "v4-alpha-zero-extend-tile-batch"
ALPHA_RGB_POLICY = "alpha0-nearest-visible-v1"
OUTPUT_SCALES = (2, 3, 4)
OUTPUT_LIMIT = 80 << 20
OUTPUT_FORMATS = ("png", "webp")
STANDARD_INPUT_PIXELS = 4 * 1024 * 1024
# The sole installed CG above the ordinary4MP bound. Keep this an exact extent
# exception, not permission for arbitrary larger images or different dimensions.
TALL_CG_EXTENT = (1280, 3362)
TEXTURE_RGBA_BUDGET = 256 << 20


def output_format_for(value="png"):
    if type(value) is not str or value not in OUTPUT_FORMATS:
        raise ValueError("Output format must be png or lossless webp")
    return value


def metadata_format(metadata):
    return output_format_for(metadata.get("output_format", "png"))


def output_scale_for(value=2, native_scale=None):
    """Admit integer output scales only; never interpolate beyond a model."""
    if type(value) is not int or value not in OUTPUT_SCALES:
        raise ValueError("Output scale must be an integer2,3 or4")
    if native_scale is not None:
        if type(native_scale) is not int or native_scale not in (2, 4):
            raise ValueError("Unsupported native model scale")
        if value > native_scale:
            raise ValueError("Output scale exceeds the model's native scale")
    return value


def metadata_scale(metadata):
    # Historical2x metadata has no output_scale field. It remains valid and is
    # never rewritten just to add this field;3x/4x cannot take that fallback.
    return output_scale_for(metadata.get("output_scale", 2))


def input_extent(width, height):
    """Bound ordinary artwork plus the exact original tall-CG geometry."""
    if (type(width) is not int or type(height) is not int or min(width, height) < 1 or
            width * height > STANDARD_INPUT_PIXELS and (width, height) != TALL_CG_EXTENT):
        raise ValueError("Input dimensions outside bounded artwork domain")
    return width, height


def asset_output_scale(width, height, requested=2, native_scale=None):
    """Concrete generation scale; keep each decoded GPU texture within256MiB.

    Ordinary admitted images retain their existing requested scale. The tall CG
    uses3x for a4x preference (3840px wide), rather than expanding the common GPU
    budget for one275MB texture. No pixels or key identities are changed here.
    """
    input_extent(width, height)
    selected = output_scale_for(requested, native_scale)
    for scale in reversed(OUTPUT_SCALES):
        if scale <= selected and width * height * 4 * scale * scale <= TEXTURE_RGBA_BUDGET:
            return scale
    raise ValueError("Artwork cannot fit the bounded decoded-texture budget")


def png_extent(path):
    """Read the generated RGBA8 PNG extent without decoding/inference."""
    with path.open("rb") as stream:
        header = stream.read(33)
    if (len(header) != 33 or header[:8] != b"\x89PNG\r\n\x1a\n" or
            header[8:16] != b"\x00\x00\x00\rIHDR" or header[24:29] != b"\x08\x06\x00\x00\x00"):
        raise ValueError("Generated output must be an RGBA8 PNG")
    return list(struct.unpack_from(">II", header, 16))


def webp_extent(path):
    """Bounded single-VP8L WebP; extended/lossy/animated files are refused."""
    with path.open("rb") as stream:
        size = os.fstat(stream.fileno()).st_size
        header = stream.read(25)
        if (not 26 <= size <= OUTPUT_LIMIT or len(header) != 25 or
                header[:4] != b"RIFF" or header[8:16] != b"WEBPVP8L" or
                struct.unpack_from("<I", header, 4)[0] + 8 != size):
            raise ValueError("Invalid bounded WebP RIFF header")
        length = struct.unpack_from("<I", header, 16)[0]
        if length < 5 or length + (length & 1) + 20 != size or header[20] != 0x2f:
            raise ValueError("Invalid single lossless WebP image chunk")
        bits = struct.unpack_from("<I", header, 21)[0]
        if bits >> 29:
            raise ValueError("Unsupported lossless WebP version")
        extent = [1 + (bits & 0x3fff), 1 + ((bits >> 14) & 0x3fff)]
        if max(extent) > 16383:
            raise ValueError("WebP extent exceeds the admitted16383px dimension limit")
        return extent


def image_extent(path, output_format):
    return png_extent(path) if output_format_for(output_format) == "png" else webp_extent(path)


def sha(path):
    h = hashlib.sha256()
    with path.open("rb") as stream:
        for block in iter(lambda: stream.read(4 << 20), b""):
            h.update(block)
    return h.hexdigest()


def send(value):
    print(json.dumps(value, allow_nan=False), flush=True)


def small_batch_requests(frame):
    """Authenticate the envelope before any input file is read or changed."""
    if type(frame) is not dict or frame.get("op") != "upscale_batch":
        raise ValueError("Small batch object envelope required")
    requests = frame.get("requests")
    if type(requests) is not list or not 1 <= len(requests) <= SMALL_BATCH_MAX_ITEMS:
        raise ValueError("Small batch requires one to four requests")
    signature, keys = None, set()
    for request in requests:
        if type(request) is not dict or request.get("op") != "upscale":
            raise ValueError("Small batch contains a non-upscale request")
        width, height = request.get("width"), request.get("height")
        if (type(width) is not int or type(height) is not int or min(width, height) < 1 or
                max(width, height) > SMALL_BATCH_MAX_AXIS or width * height > SMALL_BATCH_MAX_PIXELS):
            raise ValueError("Small batch image exceeds its extent budget")
        offline_only = request.get("offline_only", False)
        if type(offline_only) is not bool:
            raise ValueError("Small batch cache-only policy must be boolean")
        current = (request.get("model"), width, height, request.get("output_scale", 2),
                   request.get("output_format", "png"), offline_only)
        if signature is not None and signature != current:
            raise ValueError("Small batch model/shape/scale/codec/policy differ")
        signature = current
        key = request.get("key")
        if type(key) is not str or re.fullmatch("[0-9a-f]{64}", key) is None or key in keys:
            raise ValueError("Small batch keys must be unique and well formed")
        keys.add(key)
    return requests


def key_for(source_sha, width, height, model, weights_sha, output_scale=2, output_format="png"):
    scale = output_scale_for(output_scale)
    codec = output_format_for(output_format)
    identity = f"{source_sha}|{width}|{height}|{model}|{weights_sha}|{scale}|{ALGORITHM}"
    if codec == "webp":
        identity += "|webp-lossless-v1"
    return hashlib.sha256(identity.encode()).hexdigest()


def cache_metadata_name(name):
    # One escaped dot: the historical double-backslash literal did not match
    # ordinary64hex.json names, so that candidate scan never applied its LRU.
    return type(name) is str and re.fullmatch(r"[0-9a-f]{64}\.json", name) is not None


def trim_generated_cache(cache, models, protected_images, budget_mib):
    """Global unpinned retention; caller owns the shared worker lease."""
    return trim_unpinned(cache, protected_images, budget_mib)


def publish_image(image, image_path, meta_path, metadata, output_format):
    """Publish a new encoded pair; WebP must round-trip every RGBA byte."""
    from PIL import Image
    codec = output_format_for(output_format)
    temporary = image_path.with_name(metadata["key"] + f".pending-{os.getpid()}.{codec}")
    if temporary.exists() or image_path.exists() or meta_path.exists():
        raise FileExistsError("Prior output/partial retained; no overwrite")
    tick = time.perf_counter()
    if codec == "webp":
        image.save(temporary, format="WEBP", lossless=True, method=6, exact=True)
    else:
        image.save(temporary, format="PNG")
    if temporary.stat().st_size > OUTPUT_LIMIT:
        raise ValueError("Generated image exceeds the bounded80MiB output contract; partial retained")
    if image_extent(temporary, codec) != list(image.size):
        raise ValueError("Generated image header extent changed; partial retained")
    if codec == "webp":
        with Image.open(temporary) as decoded:
            decoded.load()
            if decoded.size != image.size or decoded.convert("RGBA").tobytes() != image.convert("RGBA").tobytes():
                raise ValueError("Lossless WebP RGBA round-trip changed; partial retained")
    os.replace(temporary, image_path)
    metadata.update(size=list(image.size), output_format=codec, output_sha256=sha(image_path),
                    encoding_seconds=time.perf_counter() - tick)
    atomic(meta_path, json.dumps(metadata).encode())
    return metadata


def prepare_rgb(original):
    """Extend visible colour into alpha0; never change visible RGB or alpha.

    RGB-only SR must not infer edges against arbitrary hidden white/black matte.
    Fill before tiling so tile boundaries cannot select a different neighbour.
    Alpha still follows the independent conventional output resampler.
    """
    import numpy as np
    from PIL import Image
    from scipy.ndimage import distance_transform_edt
    rgba = np.asarray(original)
    if rgba.ndim != 3 or rgba.shape[2] != 4 or rgba.dtype != np.uint8:
        raise ValueError("RGBA8 source required for alpha colour extension")
    empty = rgba[:, :, 3] == 0
    pixels = rgba[:, :, :3].copy()
    if bool(empty.all()):
        pixels[:] = 0  # No visible neighbour; output remains fully transparent.
    elif bool(empty.any()):
        nearest = distance_transform_edt(empty, return_distances=False, return_indices=True)
        pixels[empty] = pixels[nearest[0][empty], nearest[1][empty]]
    return Image.fromarray(pixels)


def atomic(path, data):
    temporary = path.with_name(path.name + f".pending-{os.getpid()}")
    with temporary.open("xb") as stream:
        stream.write(data)
        stream.flush()
        os.fsync(stream.fileno())
    os.replace(temporary, path)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--registry", required=True, type=Path)
    parser.add_argument("--weights", required=True, type=Path)
    parser.add_argument("--cache", required=True, type=Path)
    parser.add_argument("--cache-mib", type=int, default=1024)
    parser.add_argument("--offline-cache", type=Path,
                        help="Legacy option: migrate offline artwork into the shared store instead")
    parser.add_argument("--cache-kind", choices=("jit", "offline"), default="jit")
    parser.add_argument("--tile-batch", type=int, choices=(1, 2, 4), default=DEFAULT_BATCH_SIZE,
                        help="Maximum same-shape tiles per inference; no cross-asset wait")
    parser.add_argument("--cancel-file", type=Path,
                        help="Cancellation checked before each inference tile")
    parser.add_argument("--offline-only", action="store_true",
                        help="Serve completed cache pairs without starting neural inference")
    parser.add_argument("--model", help="Authenticate only the selected neural model")
    args = parser.parse_args()
    if not 64 <= args.cache_mib <= 2048:
        parser.error("Cache budget must be between64 and2048MiB")
    cache = ensure_store(args.cache)
    if args.offline_cache is not None and args.offline_cache.absolute() != cache:
        raise ValueError("Separate offline cache is no longer used; migrate it into the shared artwork store")
    lease_path = cache / ".worker.lock"
    if lease_path.is_symlink():
        raise ValueError("Linked cache lease refused")
    lease_fd = os.open(lease_path, os.O_RDWR | os.O_CREAT | os.O_NOFOLLOW, 0o600)
    lease = os.fdopen(lease_fd, "r+b")
    if not stat.S_ISREG(os.fstat(lease.fileno()).st_mode) or os.fstat(lease.fileno()).st_nlink != 1:
        raise ValueError("Regular generated-art lease required")
    fcntl.flock(lease.fileno(), fcntl.LOCK_EX | fcntl.LOCK_NB)
    registry = json.loads(args.registry.read_bytes())["models"]
    models, unavailable = {}, {}
    if args.model is not None and args.model not in registry:
        raise ValueError("Unknown selected model")
    for name, row in registry.items():
        if (not row.get("filename") or row.get("runtime_eligible") is False or
                args.model is not None and name != args.model):
            continue
        path = args.weights / row["filename"]
        try:
            digest = sha(path)
            acquisition = json.loads(path.with_suffix(path.suffix + ".receipt.json").read_bytes())
            if acquisition["sha256"] != digest or acquisition["bytes"] != path.stat().st_size or acquisition["url"] != row["url"]:
                raise ValueError("Checkpoint acquisition identity changed")
            if row.get("sha256") and digest != row["sha256"]:
                raise ValueError("Author-pinned checkpoint changed")
            native_scale = row["native_scale"]
            output_scale_for(2, native_scale)
            models[name] = dict(path=path, sha256=digest, native_scale=native_scale)
        except (OSError, ValueError, KeyError, TypeError) as error:
            unavailable[name] = dict(error_type=type(error).__name__, error=str(error)[:400])
    from PIL import Image
    # Ready authenticates cache/model identities. Tensor imports and device
    # admission belong to a genuine inference miss, so pinned/cache-only artwork
    # remains usable without waiting for (or requiring) an inference runtime.
    torch = ImageModelDescriptor = ModelLoader = None
    runtime_failure = None
    send(dict(op="ready", models={name: row["sha256"] for name, row in models.items()}, unavailable_models=unavailable,
              output_formats=list(OUTPUT_FORMATS),
              algorithm=ALGORITHM, tile_batch=args.tile_batch,
              batch_max_items=SMALL_BATCH_MAX_ITEMS, batch_max_pixels=SMALL_BATCH_MAX_PIXELS,
              batch_max_axis=SMALL_BATCH_MAX_AXIS,
              output_scales={name: [scale for scale in OUTPUT_SCALES if scale <= row["native_scale"]]
                             for name, row in models.items()}))
    loaded_name, model = None, None
    protected_batch_outputs = ()

    def ensure_inference_runtime():
        nonlocal torch, ImageModelDescriptor, ModelLoader, runtime_failure
        if torch is not None:
            return
        if runtime_failure is not None:
            raise RuntimeError(runtime_failure)
        try:
            import torch as tensor
            from spandrel import ImageModelDescriptor as descriptor, ModelLoader as loader
            if not tensor.backends.mps.is_available() or os.environ.get("PYTORCH_ENABLE_MPS_FALLBACK") == "1":
                raise RuntimeError("This worker requires actual MPS without silent CPU fallback")
            tensor.set_num_threads(2)
        except Exception as error:
            runtime_failure = f"Inference runtime unavailable: {type(error).__name__}: {error}"
            raise RuntimeError(runtime_failure) from error
        torch, ImageModelDescriptor, ModelLoader = tensor, descriptor, loader

    def check_cancel():
        if args.cancel_file is not None and args.cancel_file.exists():
            raise InterruptedError("Offline upscale cancelled between inference calls")

    def process_request(request):
        # A cache hit/error returns immediately. Only a genuine authenticated
        # miss yields an inference job; publication resumes in this same scope.
        nonlocal loaded_name, model
        key, output_scale, output_format = None, None, None
        try:
            if request.get("op") != "upscale":
                raise ValueError("Unknown operation")
            name = request["model"]
            if name not in models:
                raise ValueError("Unknown model")
            output_scale = output_scale_for(request.get("output_scale", 2), models[name]["native_scale"])
            output_format = output_format_for(request.get("output_format", "png"))
            width, height = request["width"], request["height"]
            input_extent(width, height)
            if asset_output_scale(width, height, output_scale, models[name]["native_scale"]) != output_scale:
                raise ValueError("Selected output exceeds256MiB decoded texture budget; use the per-asset capped scale")
            if output_format == "webp" and max(width, height) * output_scale > 16383:
                raise ValueError("Selected output exceeds the WebP16383px dimension limit")
            source_sha, key = request["rgba_sha256"], request["key"]
            if not re.fullmatch("[0-9a-f]{64}", source_sha) or key != key_for(source_sha, width, height, name, models[name]["sha256"], output_scale, output_format):
                raise ValueError("Input/model/cache-key mismatch")
            input_path = Path(request["rgba_path"]).absolute()
            if input_path.parent != cache / "inputs" or input_path.name != key + ".rgba" or input_path.is_symlink():
                raise ValueError("Unowned input path")
            image_path, meta_path = cache / "images" / (key + "." + output_format), cache / "images" / (key + ".json")
            if image_path.is_symlink() or meta_path.is_symlink():
                raise ValueError("Linked output refused")
            pin_path = cache / "pins" / (key + ".json")
            if pin_path.exists() or pin_path.is_symlink():
                # A crash during explicit clearing can retain an orphan pin.
                # Refuse it before conversion/inference/publication; existence
                # alone must never relabel a newly generated image as pinned.
                if inspect_pair(cache, key, models) is None:
                    raise ValueError("Orphan generated-art pin retained; inspect it before regenerating this key")
            with input_path.open("rb") as source:
                info = os.fstat(source.fileno())
                if not stat.S_ISREG(info.st_mode) or info.st_size != width * height * 4:
                    raise ValueError("Input file size/type outside authenticated RGBA bound")
                raw = source.read(width * height * 4 + 1)
            if len(raw) != width * height * 4 or hashlib.sha256(raw).hexdigest() != source_sha:
                raise ValueError("Input bytes changed, including on cache hit")
            # Both producers use the same object. Offline work promotes a
            # completed JIT result by adding a pin, without inference or copying.
            if image_path.exists() and meta_path.exists():
                prior = json.loads(meta_path.read_bytes())
                if (prior.get("key") == key and prior.get("output_sha256") == sha(image_path) and
                        metadata_scale(prior) == output_scale and
                        metadata_format(prior) == output_format and
                        prior.get("size") == [width * output_scale, height * output_scale] and prior.get("model") == name and
                        prior.get("rgba_sha256") == source_sha and prior.get("weights_sha256") == models[name]["sha256"] and
                        prior.get("algorithm") == ALGORITHM and
                        prior.get("alpha_rgb_policy") == ALPHA_RGB_POLICY and prior.get("generated_only") is True and
                        image_extent(image_path, output_format) == prior["size"]):
                    inspect_pair(cache, key, models)
                    if args.cache_kind == "offline":
                        pin_pair(cache, key)
                    os.utime(meta_path, None)
                    if input_path.exists():
                        input_path.unlink()
                    return dict(prior, output_scale=output_scale, output_format=output_format,
                              op="result", status="PASS", output_path=str(image_path), cache_hit=True,
                              cache_written=False, pinned=(cache / "pins" / (key + ".json")).exists(),
                              inference_seconds=0)
                raise ValueError("Existing cached output changed; retained for inspection")
            if image_path.exists() or meta_path.exists():
                if args.cache_kind != "offline":
                    raise ValueError("Partial cached output retained; do not overwrite it")
                # A stopped offline publisher can leave an image before its JSON.
                # Preserve each exact orphan under a fresh quarantine directory;
                # authenticated input/model key is then safe to regenerate.
                quarantine = cache / "quarantine"
                if quarantine.is_symlink():
                    raise ValueError("Linked quarantine refused")
                quarantine.mkdir(exist_ok=True)
                retained = quarantine / (key + "-" + str(time.time_ns()))
                retained.mkdir()
                for orphan in (image_path, meta_path):
                    if orphan.exists():
                        orphan.rename(retained / orphan.name)
            # Lossless re-encoding reuses the already generated/authenticated
            # same-input/model/scale PNG. Preserve it and its JSON unchanged;
            # never run inference merely because the selected container changed.
            converted = None
            if output_format == "webp":
                png_key = key_for(source_sha, width, height, name, models[name]["sha256"], output_scale)
                for source_root in [cache]:
                    prior_image = source_root / "images" / (png_key + ".png")
                    prior_meta = source_root / "images" / (png_key + ".json")
                    if not prior_image.exists() and not prior_meta.exists():
                        continue
                    if (prior_image.is_symlink() or prior_meta.is_symlink() or
                            not prior_image.is_file() or not prior_meta.is_file() or
                            prior_image.stat().st_size > OUTPUT_LIMIT or prior_meta.stat().st_size > 65536):
                        raise ValueError("Unbounded/partial/linked PNG conversion source retained")
                    prior_meta_raw = prior_meta.read_bytes()
                    prior = json.loads(prior_meta_raw)
                    if (prior.get("key") != png_key or prior.get("model") != name or
                            prior.get("rgba_sha256") != source_sha or
                            prior.get("weights_sha256") != models[name]["sha256"] or
                            metadata_scale(prior) != output_scale or metadata_format(prior) != "png" or
                            prior.get("size") != [width * output_scale, height * output_scale] or
                            prior.get("algorithm") != ALGORITHM or prior.get("alpha_rgb_policy") != ALPHA_RGB_POLICY or
                            prior.get("generated_only") is not True or
                            prior.get("output_sha256") != sha(prior_image) or png_extent(prior_image) != prior["size"]):
                        raise ValueError("PNG conversion source identity changed; retained")
                    with Image.open(prior_image) as existing:
                        existing.load()
                        if existing.format != "PNG" or existing.size != tuple(prior["size"]) or existing.mode != "RGBA":
                            raise ValueError("PNG conversion source decoded geometry/mode changed")
                        converted = existing.copy()
                    if sha(prior_image) != prior["output_sha256"] or prior_meta.read_bytes() != prior_meta_raw:
                        raise ValueError("PNG conversion source changed during decoding")
                    converted_metadata = dict(prior, key=key, output_scale=output_scale, output_format=output_format,
                                              native_scale=models[name]["native_scale"], model_load_seconds=0,
                                              inference_seconds=0, reencoded_from_png=True, source_png_key=png_key,
                                              source_png_sha256=prior["output_sha256"])
                    break
            if converted is not None:
                metadata = publish_image(converted, image_path, meta_path, converted_metadata, output_format)
                input_path.unlink()
                if args.cache_kind == "offline":
                    pin_pair(cache, key)
                retention = trim_generated_cache(cache, models, (*protected_batch_outputs, image_path, prior_image), args.cache_mib)
                return dict(metadata, op="result", status="PASS", output_path=str(image_path), cache_hit=True,
                          cache_written=True, pinned=(cache / "pins" / (key + ".json")).exists(),
                          cache_retention=retention)
            if args.offline_only or request.get("offline_only") is True:
                input_path.unlink()
                return dict(op="result", status="MISS", key=key, output_scale=output_scale,
                          output_format=output_format, offline_hit=False)
            check_cancel()
            ensure_inference_runtime()
            original = Image.frombytes("RGBA", (width, height), raw)
            load_seconds = 0
            if loaded_name != name:
                model = None
                loaded_name = None
                torch.mps.empty_cache()
                tick = time.perf_counter()
                path = models[name]["path"]
                if sha(path) != models[name]["sha256"]:
                    raise ValueError("Checkpoint changed after startup")
                if path.suffix == ".safetensors":
                    from safetensors.torch import load_file
                    state = load_file(str(path), device="cpu")
                else:
                    state = torch.load(path, map_location="cpu", weights_only=True)
                model = ModelLoader().load_from_state_dict(state)
                if not isinstance(model, ImageModelDescriptor) or model.input_channels != 3 or model.output_channels != 3:
                    raise ValueError("Unsupported model channels")
                if type(model.scale) is not int or model.scale != models[name]["native_scale"]:
                    raise ValueError("Loaded model native scale differs from the registry")
                model = model.to(device="mps", dtype=torch.float32).eval()
                del state
                torch.mps.synchronize()
                loaded_name = name
                load_seconds = time.perf_counter() - tick
            # Whole DAT/RCAN frames are too memory hungry for interactive use.
            # Bounded tiles discard a32px context halo. This is a separate cache
            # algorithm from the whole-frame benchmark, not claimed equivalent.
            tiled = (name not in ("realcugan-conservative", "apisr-2x") or width * height > 1024 * 1024) and max(width, height) > 256
            rgb = prepare_rgb(original)
            assembled, batch_stats, inference_seconds = yield (rgb, tiled)
            check_cancel()
            target_size = (width * output_scale, height * output_scale)
            if assembled.size != (width * models[name]["native_scale"], height * models[name]["native_scale"]):
                raise ValueError("Assembled native output extent changed")
            # Native4x remains4x when selected.3x is explicit Lanczos reduction;
            # native2x models can never manufacture3x/4x by interpolation.
            up = assembled if assembled.size == target_size else assembled.resize(target_size, Image.Resampling.LANCZOS)
            up.putalpha(original.getchannel("A").resize(up.size, Image.Resampling.LANCZOS))
            metadata = dict(key=key, rgba_sha256=source_sha, model=name, weights_sha256=models[name]["sha256"],
                            model_load_seconds=load_seconds, inference_seconds=inference_seconds,
                            native_scale=int(model.scale), output_scale=output_scale, output_format=output_format,
                            generated_only=True, batching=batch_stats)
            metadata.update(algorithm=ALGORITHM, alpha_rgb_policy=ALPHA_RGB_POLICY,
                            tile=256 if tiled else 0, tile_padding=32 if tiled else 0,
                            whole_frame_equivalence=False if tiled else True)
            metadata = publish_image(up, image_path, meta_path, metadata, output_format)
            input_path.unlink()
            if args.cache_kind == "offline":
                pin_pair(cache, key)
            retention = trim_generated_cache(cache, models, (*protected_batch_outputs, image_path), args.cache_mib)
            return dict(metadata, op="result", status="PASS", output_path=str(image_path), cache_hit=False,
                      cache_written=True, pinned=(cache / "pins" / (key + ".json")).exists(),
                      cache_retention=retention)
        except Exception as error:
            return dict(op="result", status="FAILED", key=key, output_scale=output_scale, output_format=output_format,
                      error_type=type(error).__name__, error=str(error))


    def finish(generator, value=None, error=None):
        try:
            if error is None: generator.send(value)
            else: generator.throw(error)
        except StopIteration as stopped:
            return stopped.value
        raise RuntimeError("Worker request yielded more than one inference")

    def process_requests(requests, grouped):
        nonlocal protected_batch_outputs
        # Replies are delivered together. A later publication must not evict
        # an earlier hit/new object before the parent receives its output path.
        protected_batch_outputs = tuple(cache / "images" / (request["key"] + "." + request.get("output_format", "png"))
            for request in requests if type(request.get("key")) is str and
            re.fullmatch("[0-9a-f]{64}", request["key"]) and request.get("output_format", "png") in OUTPUT_FORMATS)
        results, pending = [None] * len(requests), []
        for index, request in enumerate(requests):
            generator = process_request(request)
            try: job = next(generator)
            except StopIteration as stopped: results[index] = stopped.value
            else: pending.append((index, generator, job))
        if not pending:
            return results
        if grouped:
            try:
                if any(tiled for _, _, (_, tiled) in pending):
                    raise ValueError("A small batch unexpectedly requires tiling")
                torch.mps.synchronize()
                started = time.perf_counter()
                images, stats = upscale_small_images([job[0] for _, _, job in pending], model,
                                                     check_cancel=check_cancel)
                torch.mps.synchronize()
                elapsed = time.perf_counter() - started
                for offset, ((index, generator, _), image) in enumerate(zip(pending, images)):
                    individual = dict(stats, shared_inference_seconds=elapsed,
                                      shared_inference_count=len(pending), shared_inference_index=offset)
                    results[index] = finish(generator, (image, individual, elapsed / len(pending)))
            except Exception as error:
                for index, generator, _ in pending:
                    if results[index] is None: results[index] = finish(generator, error=error)
        else:
            for index, generator, (rgb, tiled) in pending:
                try:
                    torch.mps.synchronize()
                    started = time.perf_counter()
                    image, stats = upscale_rgb(rgb, model, tiled=tiled,
                                               batch_size=args.tile_batch, check_cancel=check_cancel)
                    torch.mps.synchronize()
                    results[index] = finish(generator, (image, stats, time.perf_counter() - started))
                except Exception as error:
                    results[index] = finish(generator, error=error)
        return results

    while True:
        line = sys.stdin.readline(8193)
        if not line:
            return
        if len(line) > 8192 or not line.endswith("\n"):
            send(dict(op="result", status="FAILED", key=None, error_type="ValueError", error="Oversized or incomplete request frame"))
            return
        frame = None
        try:
            frame = json.loads(line)
            if type(frame) is not dict:
                raise ValueError("Object request frame required")
            if frame.get("op") == "quit":
                return
            if frame.get("op") == "upscale_batch":
                requests = small_batch_requests(frame)
                send(dict(op="batch_result", results=process_requests(requests, True)))
            else:
                send(process_requests([frame], False)[0])
        except Exception as error:
            if type(frame) is dict and frame.get("op") == "upscale_batch":
                send(dict(op="batch_result", status="FAILED", results=[],
                          error_type=type(error).__name__, error=str(error)))
            else:
                send(dict(op="result", status="FAILED", key=None, error_type=type(error).__name__, error=str(error)))


if __name__ == "__main__":
    main()
