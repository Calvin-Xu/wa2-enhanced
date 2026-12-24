#!/usr/bin/env -S uv run --script
# /// script
# requires-python = ">=3.12,<3.14"
# dependencies = []
# ///
"""Typed visible-UI artwork metadata and exact original-RGBA crop operations.

The manifest contains no game pixels. It admits named/extent-qualified visible
artwork, never general archive images, font sheets, masks or movies. Individual
atlas cells are cropped before inference, so neighboring hover/pressed states
cannot enter a model's receptive field. No padding is added here: the existing
v3-alpha-zero-extend worker remains the sole inference/input-color policy.
"""
import hashlib
import json
from pathlib import Path
import re

ROOT = Path(__file__).resolve().parents[1]
MANIFEST = ROOT / "research/enhanced/ui-art-regions-v1.json"
SCHEMA = "wa2.enhanced-ui-art-regions.v1"
FONT_SHEETS = frozenset({"sys_01013.tga", "sys_01015.tga", "page_01.tga", "page_02.tga"})
VECTOR_TITLE_SHEETS = {"base": (640, 640), "special": (800, 1040)}
NAME = re.compile(r"(?:sys_[0-9]{5}|t0[0-9]{3}|tv[0-9]{6}|vd[0-9]{2}|vd_title|bg_voicedrama)\.tga\Z")


def require(condition, message):
    if not condition:
        raise ValueError(message)


def extent(value):
    require(type(value) in (list, tuple) and len(value) == 2 and
            all(type(v) is int and 0 < v <= 8192 for v in value) and
            value[0] * value[1] <= 4 * 1024 * 1024, "Invalid bounded UI image extent")
    return tuple(value)


def rectangle(value, width, height):
    require(type(value) in (list, tuple) and len(value) == 4 and
            all(type(v) is int for v in value), "UI source crop must contain four integers")
    x, y, w, h = value
    require(x >= 0 and y >= 0 and w > 0 and h > 0 and
            x + w <= width and y + h <= height, "UI source crop exceeds the original image")
    return x, y, w, h


class Inventory:
    """Validated immutable policy shared by offline planning and runtime staging."""

    def __init__(self, value, raw_sha256=None):
        require(type(value) is dict and value.get("schema") == SCHEMA and
                value.get("crop_policy") == "original-rgba-crop-before-inference", "UI inventory owner mismatch")
        assets = value.get("assets")
        require(type(assets) is list and 0 < len(assets) <= 4096, "UI inventory asset bound")
        require(type(value.get("excluded_fonts")) is list and
                set(value["excluded_fonts"]) == FONT_SHEETS, "UI font exclusion domain changed")
        self.rows = {}
        self.sha256 = raw_sha256
        region_count = 0
        for asset in assets:
            require(type(asset) is dict, "UI asset row type")
            name, components = asset.get("name"), asset.get("components")
            require(type(name) is str and NAME.fullmatch(name) is not None and name not in FONT_SHEETS,
                    "Unclassified or font asset in UI inventory")
            require(type(components) is list and len(components) in (1, 2) and
                    len(set(components)) == len(components) and set(components) <= {"base", "special"},
                    "UI asset component domain")
            width, height = extent(asset.get("size"))
            require(asset.get("kind") in ("image", "atlas", "thumbnail") and
                    asset.get("allow_runtime_crop") is True, "UI artwork role/crop policy mismatch")
            regions = asset.get("regions")
            require(type(regions) is list and len(regions) <= 4096, "UI source region bound")
            regions = tuple(rectangle(r, width, height) for r in regions)
            require(len(set(regions)) == len(regions), "Duplicate UI source crop")
            if asset["kind"] in ("image", "thumbnail"):
                require((0, 0, width, height) in regions, "Whole UI artwork needs its canonical source region")
            if not regions:
                require(asset.get("offline_layout") == "runtime-crops-only" and asset["kind"] == "atlas",
                        "Unknown UI offline layout cannot become a whole-sheet job")
            if asset["kind"] == "thumbnail":
                require(re.fullmatch(r"tv[0-9]{6}\.tga", name) and (width, height) == (256, 144),
                        "Gallery thumbnail identity/extent mismatch")
            row = dict(name=name, size=(width, height), regions=regions, kind=asset["kind"])
            for component in components:
                key = component, name
                require(key not in self.rows, "Duplicate UI component/name identity")
                self.rows[key] = row
            region_count += len(regions)
        require(region_count <= 20000, "UI inventory source region total bound")

    def eligible(self, component, name):
        return (component, name.lower()) in self.rows

    def regions(self, component, name, width, height, *, vector_text=False):
        row = self.rows.get((component, name.lower()))
        if row is None:
            return ()
        require(row["size"] == (width, height), "Original UI dimensions disagree with typed inventory: " + name)
        # Every T0100 cell is primary title lettering replaced by the vector
        # renderer. The original remains available for its immediate fallback;
        # no neural copy is needed while that renderer is selected. T0101 glow,
        # T0200 help, T0201 footer and all other title artwork remain eligible.
        if vector_text and name.lower() == "t0100.tga":
            require(VECTOR_TITLE_SHEETS.get(component) == (width, height),
                    "Vector title sheet extent mismatch")
            return ()
        return row["regions"]


def load_inventory(path=MANIFEST):
    path = Path(path)
    require(path.is_file() and not path.is_symlink() and path.stat().st_size <= 512 << 10,
            "Bounded regular UI inventory required")
    raw = path.read_bytes()
    return Inventory(json.loads(raw), hashlib.sha256(raw).hexdigest())


def crop_rgba(raw, width, height, region):
    """Top-left RGBA rows, byte exact with Godot Image.GetRegion().GetData()."""
    extent((width, height))
    require(type(raw) is bytes and len(raw) == width * height * 4, "Original UI RGBA byte count")
    x, y, w, h = rectangle(region, width, height)
    view = memoryview(raw)
    return b"".join(view[((y + row) * width + x) * 4:((y + row) * width + x + w) * 4]
                    for row in range(h))


if __name__ == "__main__":
    inventory = load_inventory()
    print(json.dumps(dict(schema=SCHEMA, sha256=inventory.sha256,
                          component_assets=len(inventory.rows),
                          component_regions=sum(len(r["regions"]) for r in inventory.rows.values()))))
