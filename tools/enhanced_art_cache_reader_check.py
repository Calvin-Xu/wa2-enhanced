#!/usr/bin/env -S uv run --script
# /// script
# requires-python = ">=3.12,<3.14"
# dependencies = ["pillow==11.3.0"]
# ///
"""Read-only cache reader subprocess controls using authored temporary images."""
import hashlib
import json
from pathlib import Path
import select
import subprocess
import sys
import tempfile
import unittest

from PIL import Image
import enhanced_art_store as store

READER = Path(__file__).with_name("enhanced_art_cache_reader.py")


class ReaderTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory(prefix="wa2-cache-reader-")
        self.base = Path(self.temporary.name).resolve()
        self.cache = store.ensure_store(self.base / "store")
        self.weights = self.base / "weights"
        self.weights.mkdir()
        self.weight = self.weights / "test.safetensors"
        self.weight.write_bytes(b"authored fake checkpoint; no tensor deserialization")
        self.weight_sha = store.sha(self.weight)
        self.url = "https://example.invalid/authored-test-checkpoint"
        self.receipt = self.weight.with_suffix(".safetensors.receipt.json")
        self.receipt.write_text(json.dumps(dict(sha256=self.weight_sha, bytes=self.weight.stat().st_size, url=self.url)))
        self.registry = self.base / "registry.json"
        self.registry.write_text(json.dumps(dict(schema="wa2.upscaler-candidates.v1", models={
            "test-model": dict(filename=self.weight.name, native_scale=4, url=self.url, sha256=self.weight_sha)})))
        self.source = hashlib.sha256(b"authored source RGBA").hexdigest()

    def tearDown(self):
        self.temporary.cleanup()

    def request(self, **changes):
        return dict(dict(op="lookup", model="test-model", rgba_sha256=self.source,
                         width=2, height=3, output_scale=3, output_format="webp"), **changes)

    def key(self, scale=3, codec="webp"):
        return store.key_for(self.source, 2, 3, "test-model", self.weight_sha, scale, codec)

    def pair(self, scale=3, codec="webp", pinned=False):
        key = self.key(scale, codec)
        image = self.cache / "images" / (key + "." + codec)
        with Image.new("RGBA", (2 * scale, 3 * scale), (30, 90, 180, 127)) as data:
            data.save(image, format="PNG" if codec == "png" else "WEBP", lossless=True, exact=True)
        value = dict(key=key, rgba_sha256=self.source, weights_sha256=self.weight_sha, model="test-model",
                     native_scale=4, output_scale=scale, output_format=codec, size=[2 * scale, 3 * scale],
                     generated_only=True, algorithm=store.ALGORITHM,
                     alpha_rgb_policy=store.ALPHA_RGB_POLICY, output_sha256=store.sha(image))
        store.atomic_json(image.with_suffix(".json"), value)
        if pinned:
            store.pin_pair(self.cache, key)
        return key

    def snapshot(self):
        return {str(p.relative_to(self.base)): (p.stat().st_ino, p.stat().st_size, p.stat().st_mtime_ns, store.sha(p))
                for p in self.base.rglob("*") if p.is_file()}

    def run_reader(self, requests=(), raw=None, guard_imports=False, **changes):
        args = dict(registry=self.registry, weights=self.weights, cache=self.cache, model="test-model") | changes
        argv = [sys.executable]
        if guard_imports:
            code = """import builtins, runpy, sys
old = builtins.__import__
def guarded(name, *a, **k):
    if name.split('.')[0] in {'torch', 'torchvision', 'spandrel', 'numpy', 'PIL', 'enhanced_art_worker'}:
        raise AssertionError('Forbidden cache-reader import: ' + name)
    return old(name, *a, **k)
builtins.__import__ = guarded
sys.path.insert(0, sys.argv[1]); sys.argv = sys.argv[2:]
runpy.run_path(sys.argv[0], run_name='__main__')
"""
            argv += ["-c", code, str(READER.parent)]
        argv.append(str(READER))
        for key, value in args.items():
            argv += ["--" + key, str(value)]
        if raw is None:
            raw = b"".join((json.dumps(r) + "\n").encode() for r in requests)
        process = subprocess.run(argv, input=raw, capture_output=True, timeout=5)
        self.assertEqual(b"", process.stderr)
        replies = [json.loads(line) for line in process.stdout.splitlines()]
        self.assertTrue(replies and replies[0]["op"] == "ready")
        return process, replies

    def test_exact_pinned_pair_is_authenticated_without_mutation_or_tensor_imports(self):
        key = self.pair(pinned=True)
        before = self.snapshot()
        process, replies = self.run_reader([self.request(key=key)], guard_imports=True)
        self.assertEqual(0, process.returncode)
        self.assertEqual({"test-model": self.weight_sha}, replies[0]["models"])
        self.assertTrue(replies[0]["read_only"])
        hit = replies[1]
        self.assertEqual(("PASS", key, 6, 9, 3, "webp"),
                         tuple(hit[x] for x in ("status", "key", "width", "height", "output_scale", "output_format")))
        self.assertTrue(hit["pinned"])
        self.assertEqual(store.sha(Path(hit["output_path"])), hit["output_sha256"])
        self.assertEqual(before, self.snapshot())
        self.assertFalse((self.cache / ".worker.lock").exists())

    def test_held_worker_lease_does_not_block_reader(self):
        self.pair()
        with store.exclusive_lease(self.cache):
            _, replies = self.run_reader([self.request()])
        self.assertEqual("PASS", replies[1]["status"])

    def test_atomic_publication_and_changed_model_inputs_in_one_reader_process(self):
        key = self.pair()
        metadata = self.cache / "images" / (key + ".json")
        value = json.loads(metadata.read_bytes())
        metadata.unlink()
        argv = [sys.executable, str(READER), "--registry", str(self.registry), "--weights", str(self.weights),
                "--cache", str(self.cache), "--model", "test-model"]
        with store.exclusive_lease(self.cache):
            child = subprocess.Popen(argv, stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE)
            def reply():
                self.assertTrue(select.select([child.stdout], [], [], 5)[0], "Reader reply deadline")
                return json.loads(child.stdout.readline())
            def lookup():
                child.stdin.write((json.dumps(self.request()) + "\n").encode())
                child.stdin.flush()
                return reply()
            try:
                self.assertEqual("PASS", reply()["status"])
                self.assertEqual("RETRY", lookup()["status"])
                store.atomic_json(metadata, value)
                self.assertEqual("PASS", lookup()["status"])
                self.receipt.write_text(self.receipt.read_text() + " ")
                changed = lookup()
                self.assertEqual("FAILED", changed["status"])
                self.assertIn("model inputs changed", changed["error"])
                child.stdin.close()
                child.stdin = None
                _, stderr = child.communicate(timeout=5)
                self.assertEqual((0, b""), (child.returncode, stderr))
            finally:
                if child.poll() is None:
                    child.kill()
                    child.wait(timeout=5)

    def test_preferred_codec_then_same_scale_alternate_then_lower_scale(self):
        png = self.pair(codec="png")
        self.pair(scale=2)
        _, replies = self.run_reader([self.request()])
        self.assertEqual(("PASS", png, 3, "png"),
                         tuple(replies[1][x] for x in ("status", "key", "output_scale", "output_format")))
        preferred = self.pair()
        _, replies = self.run_reader([self.request()])
        self.assertEqual(preferred, replies[1]["key"])

    def test_lower_scale_prefers_largest_then_requested_codec(self):
        self.pair(scale=2, codec="png")
        expected = self.pair(scale=2)
        _, replies = self.run_reader([self.request(output_scale=4)])
        self.assertEqual(("PASS", expected, 2), tuple(replies[1][x] for x in ("status", "key", "output_scale")))

    def test_absence_is_miss_and_does_not_create_a_store(self):
        absent = self.base / "absent"
        before = self.snapshot()
        _, replies = self.run_reader([self.request()], cache=absent)
        self.assertEqual("MISS", replies[1]["status"])
        self.assertFalse(absent.exists())
        self.assertEqual(before, self.snapshot())

    def test_image_only_and_metadata_only_are_retry_and_never_fallback(self):
        self.pair(scale=2)
        key = self.pair()
        meta = self.cache / "images" / (key + ".json")
        raw = meta.read_bytes()
        meta.unlink()
        _, replies = self.run_reader([self.request()])
        self.assertEqual("RETRY", replies[1]["status"])
        meta.write_bytes(raw)
        (self.cache / "images" / (key + ".webp")).unlink()
        _, replies = self.run_reader([self.request()])
        self.assertEqual("RETRY", replies[1]["status"])

    def test_orphan_pin_is_failure_instead_of_a_fallback(self):
        self.pair(scale=2)
        key = self.key()
        store.atomic_json(self.cache / "pins" / (key + ".json"),
                          dict(schema=store.PIN_SCHEMA, key=key, output_sha256="a" * 64))
        _, replies = self.run_reader([self.request()])
        self.assertEqual("FAILED", replies[1]["status"])
        self.assertIn("Orphan", replies[1]["error"])

    def test_corrupt_preferred_digest_and_pin_are_explicit_failures(self):
        key = self.pair(pinned=True)
        self.pair(codec="png")
        image = self.cache / "images" / (key + ".webp")
        original = image.read_bytes()
        image.write_bytes(original + b"changed")
        _, replies = self.run_reader([self.request()])
        self.assertEqual("FAILED", replies[1]["status"])
        image.write_bytes(original)
        store.atomic_json(self.cache / "pins" / (key + ".json"), {"schema": "wrong"})
        _, replies = self.run_reader([self.request()])
        self.assertEqual("FAILED", replies[1]["status"])

    def test_metadata_key_model_algorithm_and_extent_mismatches_fail(self):
        key = self.pair()
        meta = self.cache / "images" / (key + ".json")
        original = json.loads(meta.read_bytes())
        for field, value in (("key", "a" * 64), ("model", "wrong-model"), ("algorithm", "unknown"), ("size", [9, 9])):
            with self.subTest(field=field):
                store.atomic_json(meta, original | {field: value})
                _, replies = self.run_reader([self.request()])
                self.assertEqual("FAILED", replies[1]["status"])

    def test_bad_request_key_model_types_scales_and_dimensions_fail(self):
        requests = [self.request(key="f" * 64), self.request(model="other"), self.request(width=True),
                    self.request(output_scale=True), self.request(output_scale=5), self.request(width=0),
                    self.request(width=1280, height=3362, output_scale=4), self.request(extra="unknown")]
        _, replies = self.run_reader(requests)
        self.assertEqual(["FAILED"] * len(requests), [r["status"] for r in replies[1:]])

    def test_model_acquisition_receipt_and_pinned_registry_hash_are_required(self):
        original = json.loads(self.receipt.read_bytes())
        for change in ({"sha256": "a" * 64}, {"bytes": True}, {"url": "wrong"}):
            with self.subTest(change=change):
                self.receipt.write_text(json.dumps(original | change))
                process, replies = self.run_reader()
                self.assertEqual(1, process.returncode)
                self.assertEqual("FAILED", replies[0]["status"])
        self.receipt.write_text(json.dumps(original))
        registry = json.loads(self.registry.read_bytes())
        registry["models"]["test-model"]["sha256"] = "b" * 64
        self.registry.write_text(json.dumps(registry))
        process, replies = self.run_reader()
        self.assertEqual(1, process.returncode)
        self.assertEqual("FAILED", replies[0]["status"])

    def test_linked_payload_and_unowned_store_are_rejected(self):
        key = self.pair()
        image = self.cache / "images" / (key + ".webp")
        other = self.base / "elsewhere.webp"
        image.rename(other)
        image.symlink_to(other)
        _, replies = self.run_reader([self.request()])
        self.assertEqual("FAILED", replies[1]["status"])
        unknown = self.base / "unowned"
        unknown.mkdir()
        process, replies = self.run_reader(cache=unknown)
        self.assertEqual(1, process.returncode)
        self.assertEqual("FAILED", replies[0]["status"])

    def test_invalid_json_recovers_but_oversized_and_incomplete_frames_stop(self):
        raw = b'{"op":"lookup","op":"lookup"}\nNaN\n' + b'[' * 2000 + b'0' + b']' * 2000 + b'\n' + (json.dumps(self.request()) + "\n").encode()
        process, replies = self.run_reader(raw=raw)
        self.assertEqual(0, process.returncode)
        self.assertEqual(["FAILED", "FAILED", "FAILED", "MISS"], [r["status"] for r in replies[1:]])
        for raw in (b"x" * 8193 + b"\n", b'{}'):
            process, replies = self.run_reader(raw=raw)
            self.assertEqual(1, process.returncode)
            self.assertEqual("FAILED", replies[1]["status"])

    def test_excessively_nested_metadata_fails_within_the_jsonl_protocol(self):
        key = self.pair()
        (self.cache / "images" / (key + ".json")).write_bytes(b'[' * 2000 + b'0' + b']' * 2000)
        process, replies = self.run_reader([self.request()])
        self.assertEqual(0, process.returncode)
        self.assertEqual("FAILED", replies[1]["status"])


if __name__ == "__main__":
    unittest.main(verbosity=2)
