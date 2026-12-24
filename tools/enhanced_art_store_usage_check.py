#!/usr/bin/env -S uv run --script
# /// script
# requires-python = ">=3.12,<3.14"
# dependencies = []
# ///
"""Advisory usage regression checks; authored temporary stores, no user assets."""
import json
import os
from pathlib import Path
import tempfile
import unittest
from unittest import mock

import enhanced_art_store as art
from enhanced_art_store_check import pair


class UsageTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory(prefix="wa2-store-usage-")
        self.base = Path(self.temporary.name).resolve()
        self.store = art.ensure_store(self.base / "store")

    def tearDown(self):
        self.temporary.cleanup()

    def test_status_never_opens_or_hashes_image_payloads(self):
        temporary = pair(self.store, "temporary")
        pinned = pair(self.store, "pinned")
        art.pin_pair(self.store, pinned)
        original_open = Path.open

        def metadata_only(path, *args, **kwargs):
            if path.suffix in (".png", ".webp"):
                raise AssertionError("Usage refresh opened image payload")
            return original_open(path, *args, **kwargs)

        with mock.patch.object(art, "sha", side_effect=AssertionError("Usage refresh hashed payload")), \
                mock.patch.object(Path, "open", new=metadata_only):
            status = art.store_status(self.store)
        self.assertEqual((1, 1), (status["pinned_count"], status["unpinned_count"]))
        self.assertEqual("metadata-and-file-stat", status["accounting"])
        self.assertFalse(status["image_payloads_authenticated"])
        self.assertEqual(sum(p.stat().st_size for p in (self.store / "images").iterdir()) +
                         sum(p.stat().st_size for p in (self.store / "pins").iterdir()),
                         status["pinned_bytes"] + status["unpinned_bytes"])

    def test_advisory_count_does_not_make_corrupt_payload_reusable_or_removable(self):
        key = pair(self.store)
        image = self.store / "images" / (key + ".png")
        with image.open("ab") as stream:
            stream.write(b"corrupt retained payload")
        self.assertEqual(1, art.store_status(self.store)["unpinned_count"])
        with self.assertRaises(ValueError):
            art.inspect_pair(self.store, key)
        with self.assertRaises(ValueError):
            art.pin_pair(self.store, key)
        result = art.clear(self.store, "all", self.base / "clear.json")
        self.assertEqual(0, result["pairs"])
        self.assertTrue(image.exists())

    def test_malformed_metadata_and_pin_are_not_classified(self):
        bad_meta = pair(self.store, "metadata")
        meta_path = self.store / "images" / (bad_meta + ".json")
        value = json.loads(meta_path.read_bytes())
        value["output_scale"] = True
        art.atomic_json(meta_path, value)
        bad_pin = pair(self.store, "pin")
        art.atomic_json(self.store / "pins" / (bad_pin + ".json"), {"schema": "unknown"})
        status = art.store_status(self.store)
        self.assertEqual((0, 0), (status["pinned_count"], status["unpinned_count"]))
        self.assertGreaterEqual(status["preserved_other_files"], 5)

    def test_symlink_hardlink_and_absent_payloads_not_classified(self):
        for kind in ("symlink", "hardlink", "absent"):
            key = pair(self.store, kind)
            image = self.store / "images" / (key + ".png")
            target = self.base / (kind + ".png")
            image.rename(target)
            if kind == "symlink":
                image.symlink_to(target)
            elif kind == "hardlink":
                os.link(target, image)
        status = art.store_status(self.store)
        self.assertEqual((0, 0), (status["pinned_count"], status["unpinned_count"]))

    def test_entry_published_while_refreshing_is_not_misclassified(self):
        key = pair(self.store)
        pin = self.store / "pins" / (key + ".json")
        original_exists = Path.exists
        checks = 0

        def publish_during_read(path):
            nonlocal checks
            if path == pin:
                checks += 1
                if checks == 2:
                    metadata = json.loads((self.store / "images" / (key + ".json")).read_bytes())
                    art.atomic_json(pin, {"schema": art.PIN_SCHEMA, "key": key,
                                          "output_sha256": metadata["output_sha256"]})
            return original_exists(path)

        with mock.patch.object(Path, "exists", new=publish_during_read):
            status = art.store_status(self.store)
        self.assertEqual((0, 0), (status["pinned_count"], status["unpinned_count"]))
        self.assertEqual(1, art.store_status(self.store)["pinned_count"])

    def test_live_writer_does_not_need_to_release_lease_for_status(self):
        with art.exclusive_lease(self.store):
            key = pair(self.store)
            self.assertEqual(1, art.store_status(self.store)["unpinned_count"])
        self.assertIsNotNone(art.inspect_pair(self.store, key))


if __name__ == "__main__":
    unittest.main(verbosity=2)
