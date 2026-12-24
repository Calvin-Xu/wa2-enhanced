"""Bounded same-shape tile batches for the shared JIT/offline SR worker.

Only the batch dimension changes. Every input halo, model-descriptor padding,
output crop and paste coordinate is identical to the serial tile algorithm.
This module imports no tensor framework until inference is explicitly called.
"""
from dataclasses import dataclass
import time

TILE = 256
HALO = 32
DEFAULT_BATCH_SIZE = 1
MAX_BATCH_INPUT_PIXELS = 4 * (TILE + 2 * HALO) ** 2
SMALL_BATCH_MAX_ITEMS = 4
SMALL_BATCH_MAX_PIXELS = 16384
SMALL_BATCH_MAX_AXIS = 256


@dataclass(frozen=True)
class Tile:
    box: tuple[int, int, int, int]
    crop: tuple[int, int, int, int]
    position: tuple[int, int]

    @property
    def shape(self):
        return self.box[2] - self.box[0], self.box[3] - self.box[1]


def batch_size_for(value):
    if type(value) is not int or value not in (1, 2, 4):
        raise ValueError("Tile batch size must be1,2 or4")
    return value


def tile_plan(width, height):
    if type(width) is not int or type(height) is not int or min(width, height) < 1:
        raise ValueError("Positive integer image extent required")
    result = []
    for top in range(0, height, TILE):
        for left in range(0, width, TILE):
            right, bottom = min(left + TILE, width), min(top + TILE, height)
            box = max(0, left - HALO), max(0, top - HALO), min(width, right + HALO), min(height, bottom + HALO)
            result.append(Tile(box, (left - box[0], top - box[1], right - box[0], bottom - box[1]), (left, top)))
    return result


def tile_batches(tiles, batch_size):
    """Bounded metadata buckets; never pad unlike shapes to fill a batch."""
    batch_size = batch_size_for(batch_size)
    buckets = {}
    for tile in tiles:
        width, height = tile.shape
        if width * height > MAX_BATCH_INPUT_PIXELS:
            # Whole-image mode is always one image and is not admitted here.
            raise ValueError("Tile exceeds batched input-pixel budget")
        capacity = min(batch_size, MAX_BATCH_INPUT_PIXELS // (width * height))
        bucket = buckets.setdefault(tile.shape, [])
        bucket.append(tile)
        if len(bucket) == capacity:
            yield tuple(bucket)
            bucket.clear()
    for bucket in buckets.values():
        if bucket:
            yield tuple(bucket)


def is_mps_oom(error):
    # Do not retry arbitrary model/shape/kernel exceptions on another path.
    return isinstance(error, RuntimeError) and "MPS backend out of memory" in str(error)


def dispatch_batch(items, infer, check_cancel, recover_oom, stats):
    """Only a recognized MPS OOM can split a batch; a single-item OOM fails."""
    check_cancel()
    try:
        result = infer(items)
    except RuntimeError as error:
        if len(items) == 1 or not is_mps_oom(error):
            raise
        stats["oom_splits"] += 1
        stats["oom_messages"].append(str(error)[:400])
        # A failed tensor frame can retain allocations via its traceback.
        error.__traceback__ = None
        recover_oom()
        result = []
        for item in items:
            check_cancel()
            result.extend(dispatch_batch((item,), infer, check_cancel, recover_oom, stats))
        return result
    if len(result) != len(items):
        raise ValueError("Batch result cardinality changed")
    size = str(len(items))
    stats["successful_batches"][size] = stats["successful_batches"].get(size, 0) + 1
    return result


def new_stats(batch_size):
    return dict(requested_batch_size=batch_size, successful_batches={}, oom_splits=0,
                oom_messages=[], tile_count=0, maximum_batch_input_pixels=0,
                sampled_mps_allocated_peak_bytes=0, sampled_mps_driver_peak_bytes=0,
                inference_calls_seconds=0.0, cross_asset_wait=False)


def infer_images(images, model, stats, check_cancel):
    """The same float32 tensor/descriptor/readback path for tiles and UI cells."""
    import numpy as np
    from PIL import Image
    import torch
    scale = model.scale
    def memory_sample():
        stats["sampled_mps_allocated_peak_bytes"] = max(stats["sampled_mps_allocated_peak_bytes"], torch.mps.current_allocated_memory())
        stats["sampled_mps_driver_peak_bytes"] = max(stats["sampled_mps_driver_peak_bytes"], torch.mps.driver_allocated_memory())
    check_cancel()
    shapes = {image.size for image in images}
    if len(shapes) != 1 or any(image.mode != "RGB" for image in images):
        raise ValueError("Unlike RGB input shapes in one inference batch")
    width, height = next(iter(shapes))
    if len(images) > 1 and len(images) * width * height > MAX_BATCH_INPUT_PIXELS:
        raise ValueError("Inference batch exceeds input-pixel budget")
    stats["maximum_batch_input_pixels"] = max(stats["maximum_batch_input_pixels"], len(images) * width * height)
    start = time.perf_counter()
    # Division remains float32, exactly as in the serial worker path.
    arrays = [np.asarray(image, dtype=np.float32).transpose(2, 0, 1).copy() / 255 for image in images]
    tensor = torch.from_numpy(np.stack(arrays)).to("mps")
    del arrays
    try:
        memory_sample()
        with torch.inference_mode():
            result = model(tensor).detach().float().cpu()
        memory_sample()
        if tuple(result.shape) != (len(images), 3, height * scale, width * scale) or not bool(torch.isfinite(result).all()):
            raise ValueError("Invalid batched output tensor")
        outputs = []
        for row in result:
            pixels = row.permute(1, 2, 0).clamp(0, 1).numpy()
            outputs.append(Image.fromarray(np.rint(pixels * 255).astype(np.uint8)))
        stats["inference_calls_seconds"] += time.perf_counter() - start
        return outputs
    finally:
        del tensor


def upscale_small_images(images, model, *, check_cancel=lambda: None):
    """Batch only already-available equal-shape small images; no collection wait."""
    import torch
    images = tuple(images)
    if not 1 <= len(images) <= SMALL_BATCH_MAX_ITEMS or len({image.size for image in images}) != 1:
        raise ValueError("One to four equal-shape small images required")
    if any(image.mode != "RGB" or max(image.size) > SMALL_BATCH_MAX_AXIS or
           image.width * image.height > SMALL_BATCH_MAX_PIXELS for image in images):
        raise ValueError("Small image batch exceeds its extent budget")
    if type(model.scale) is not int or model.scale not in (2, 4):
        raise ValueError("Admitted native-scale model required")
    stats = new_stats(len(images))
    stats.update(tile_count=0, image_count=len(images), cross_asset_batch=True)
    result = dispatch_batch(images, lambda group: infer_images(group, model, stats, check_cancel),
                            check_cancel, torch.mps.empty_cache, stats)
    return result, stats


def upscale_rgb(rgb, model, *, tiled, batch_size=DEFAULT_BATCH_SIZE, check_cancel=lambda: None):
    """Native-scale single asset. Large tiles remain serial by measured default."""
    from PIL import Image
    import torch
    batch_size = batch_size_for(batch_size)
    scale = model.scale
    if type(scale) is not int or scale not in (2, 4) or rgb.mode != "RGB":
        raise ValueError("Admitted RGB/native-scale model required")
    stats = new_stats(batch_size)
    def infer(items):
        return infer_images([rgb.crop(item.box) for item in items], model, stats, check_cancel)
    jobs = tile_plan(rgb.width, rgb.height) if tiled else [Tile((0, 0, rgb.width, rgb.height), (0, 0, rgb.width, rgb.height), (0, 0))]
    stats["tile_count"] = len(jobs)
    batches = tile_batches(jobs, batch_size) if tiled else [(jobs[0],)]
    assembled = Image.new("RGB", (rgb.width * scale, rgb.height * scale))
    for group in batches:
        # Once memory pressure was observed, avoid repeatedly retrying a large
        # batch for the remaining tiles of this asset.
        groups = [(item,) for item in group] if stats["oom_splits"] else [group]
        for current in groups:
            pieces = dispatch_batch(current, infer, check_cancel, torch.mps.empty_cache, stats)
            for item, piece in zip(current, pieces):
                check_cancel()
                crop = tuple(value * scale for value in item.crop)
                assembled.paste(piece.crop(crop), tuple(value * scale for value in item.position))
    return assembled, stats
