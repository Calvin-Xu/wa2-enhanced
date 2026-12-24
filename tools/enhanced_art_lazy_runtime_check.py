#!/usr/bin/env -S uv run --script
# /// script
# requires-python = ">=3.12,<3.14"
# dependencies = ["pillow==11.3.0"]
# ///
"""Authored subprocess controls for cache serving before ML initialization.

Uses tiny fixture weights/images and blocked or authored tensor modules. No game
assets, user cache, real neural model, MPS device or inference is accessed.
"""
import hashlib
import json
import os
from pathlib import Path
import selectors
import subprocess
import sys
import tempfile
import unittest

from PIL import Image
import enhanced_art_store as art
import enhanced_art_worker as worker

ROOT = Path(__file__).resolve().parents[1]


class Fixture:
    def __init__(self, root, mode="blocked", offline=False, fallback=False):
        self.root = root
        self.cache = art.ensure_store(root / "cache")
        self.weights = root / "weights"
        self.weights.mkdir()
        self.guard = root / "guard"
        self.guard.mkdir()
        self.audit = root / "imports.jsonl"
        self.audit.write_text("")
        model = self.weights / "fixture.bin"
        model.write_bytes(b"authored fixture checkpoint, never loaded")
        self.weight_sha = hashlib.sha256(model.read_bytes()).hexdigest()
        url = "https://fixture.invalid/authored-model"
        receipt = dict(sha256=self.weight_sha, bytes=model.stat().st_size, url=url)
        model.with_suffix(".bin.receipt.json").write_text(json.dumps(receipt))
        rows = {"fixture": dict(filename=model.name, sha256=self.weight_sha, native_scale=4, url=url),
                "bad-receipt": dict(filename=model.name, native_scale=4, url=url + "/changed")}
        self.registry = root / "registry.json"
        self.registry.write_text(json.dumps(dict(models=rows)))
        (self.guard / "sitecustomize.py").write_text(
            "import importlib.abc,sys,os\n"
            "class Guard(importlib.abc.MetaPathFinder):\n"
            " def find_spec(self,fullname,path=None,target=None):\n"
            "  if fullname.split('.')[0] in ('torch','spandrel'):\n"
            "   with open(os.environ['WA2_FIXTURE_IMPORT_AUDIT'],'a') as log: log.write(fullname+'\\n')\n"
            "   if os.environ['WA2_FIXTURE_ML_MODE']=='blocked': raise ImportError('Authored tensor import blocked: '+fullname)\n"
            "sys.meta_path.insert(0,Guard())\n")
        if mode in ("no-mps", "fake-mps"):
            (self.guard / "torch.py").write_text(
                "import os,types\n"
                "def record(value):\n"
                " with open(os.environ['WA2_FIXTURE_IMPORT_AUDIT'],'a') as log: log.write(value+'\\n')\n"
                "def available():\n"
                " record('MPS_CHECK')\n"
                " return os.environ['WA2_FIXTURE_ML_MODE']=='fake-mps'\n"
                "backends=types.SimpleNamespace(mps=types.SimpleNamespace(is_available=available))\n"
                "def set_num_threads(value): record('THREADS_'+str(value))\n"
                "mps=types.SimpleNamespace(empty_cache=lambda:record('EMPTY_CACHE'))\n"
                "def load(*args,**kwargs):\n"
                " record('MODEL_LOAD')\n"
                " raise RuntimeError('Authored model load stop before inference')\n")
            (self.guard / "spandrel.py").write_text(
                "class ImageModelDescriptor: pass\n"
                "class ModelLoader:\n"
                " def __init__(self): raise AssertionError('No model may load without MPS')\n")
        self.environment = dict(os.environ, PYTHONPATH=str(self.guard),
                                WA2_FIXTURE_IMPORT_AUDIT=str(self.audit), WA2_FIXTURE_ML_MODE=mode)
        if fallback:
            self.environment["PYTORCH_ENABLE_MPS_FALLBACK"] = "1"
        self.command = [sys.executable, str(ROOT / "tools/enhanced_art_worker.py"),
                        "--registry", str(self.registry), "--weights", str(self.weights),
                        "--cache", str(self.cache)] + (["--offline-only"] if offline else [])
        self.child = None

    def pair(self, raw, codec="webp", pinned=True):
        digest = hashlib.sha256(raw).hexdigest()
        key = worker.key_for(digest, 2, 2, "fixture", self.weight_sha, 3, codec)
        metadata = dict(key=key, rgba_sha256=digest, model="fixture", weights_sha256=self.weight_sha,
                        native_scale=4, output_scale=3, generated_only=True,
                        algorithm=worker.ALGORITHM, alpha_rgb_policy=worker.ALPHA_RGB_POLICY,
                        inference_seconds=0, model_load_seconds=0)
        image = Image.frombytes("RGBA", (2, 2), raw).resize((6, 6), Image.Resampling.NEAREST)
        worker.publish_image(image, self.cache / "images" / (key + "." + codec),
                             self.cache / "images" / (key + ".json"), metadata, codec)
        if pinned:
            art.pin_pair(self.cache, key)
        return key

    def start(self):
        self.child = subprocess.Popen(self.command, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                                      stderr=subprocess.PIPE, text=True, env=self.environment)
        return self.receive()

    def receive(self):
        with selectors.DefaultSelector() as selector:
            selector.register(self.child.stdout, selectors.EVENT_READ)
            if not selector.select(10):
                raise TimeoutError("Authored worker reply deadline")
            line = self.child.stdout.readline()
        if not line:
            raise RuntimeError("Worker stdout closed: " + self.child.stderr.read())
        return json.loads(line)

    def request(self, raw, codec="webp", offline=False):
        digest = hashlib.sha256(raw).hexdigest()
        key = worker.key_for(digest, 2, 2, "fixture", self.weight_sha, 3, codec)
        path = self.cache / "inputs" / (key + ".rgba")
        path.write_bytes(raw)
        return dict(op="upscale", model="fixture", width=2, height=2, output_scale=3, output_format=codec,
                    rgba_sha256=digest, rgba_path=str(path), key=key, offline_only=offline)

    def send(self, request):
        self.child.stdin.write(json.dumps(request) + "\n")
        self.child.stdin.flush()
        return self.receive()

    def close(self):
        if self.child is None:
            return
        if self.child.poll() is None:
            self.child.stdin.write('{"op":"quit"}\n')
            self.child.stdin.flush()
        try:
            _, errors = self.child.communicate(timeout=10)
            if self.child.returncode != 0:
                raise RuntimeError(errors)
        finally:
            if self.child.poll() is None:
                self.child.kill()
                self.child.wait()


class LazyRuntimeTests(unittest.TestCase):
    raw = bytes((50, 100, 150, 255)) * 4
    other = bytes((150, 100, 50, 128)) * 4

    def fixture(self, **options):
        temporary = tempfile.TemporaryDirectory(prefix="wa2-lazy-runtime-")
        self.addCleanup(temporary.cleanup)
        fixture = Fixture(Path(temporary.name).resolve(), **options)
        self.addCleanup(fixture.close)
        return fixture

    def handshake(self, fixture):
        ready = fixture.start()
        self.assertEqual("ready", ready["op"])
        self.assertEqual({"fixture": fixture.weight_sha}, ready["models"])
        self.assertIn("bad-receipt", ready["unavailable_models"])
        self.assertEqual("", fixture.audit.read_text())

    def test_pinned_hit_authenticates_without_tensor_imports(self):
        fixture = self.fixture()
        key = fixture.pair(self.raw)
        before = art.inspect_pair(fixture.cache, key)
        original = before.image.read_bytes()
        self.handshake(fixture)
        request = fixture.request(self.raw)
        Path(request["rgba_path"]).write_bytes(self.raw[:-4])
        self.assertEqual("FAILED", fixture.send(request)["status"])
        self.assertTrue(Path(request["rgba_path"]).exists())
        Path(request["rgba_path"]).write_bytes(self.raw)
        hit = fixture.send(request)
        self.assertEqual(("PASS", True, False, 0),
                         (hit["status"], hit["cache_hit"], hit["cache_written"], hit["inference_seconds"]))
        self.assertTrue(hit["pinned"])
        self.assertEqual(original, before.image.read_bytes())
        self.assertFalse(Path(request["rgba_path"]).exists())
        self.assertEqual("", fixture.audit.read_text())
        before.image.write_bytes(original + b"corrupt")
        self.assertEqual("FAILED", fixture.send(fixture.request(self.raw))["status"])
        self.assertEqual("", fixture.audit.read_text())

    def test_png_conversion_and_offline_only_miss_do_not_import_tensors(self):
        fixture = self.fixture(offline=True)
        png = fixture.pair(self.raw, "png")
        original = art.inspect_pair(fixture.cache, png).image.read_bytes()
        self.handshake(fixture)
        result = fixture.send(fixture.request(self.raw))
        self.assertEqual(("PASS", True, True, 0),
                         (result["status"], result["cache_hit"], result["reencoded_from_png"], result["inference_seconds"]))
        self.assertEqual(original, art.inspect_pair(fixture.cache, png).image.read_bytes())
        self.assertEqual("MISS", fixture.send(fixture.request(self.other))["status"])
        self.assertEqual("", fixture.audit.read_text())

    def test_blocked_inference_import_fails_lazily_and_cache_stays_usable(self):
        fixture = self.fixture()
        fixture.pair(self.raw)
        self.handshake(fixture)
        self.assertEqual("MISS", fixture.send(fixture.request(self.other, offline=True))["status"])
        self.assertEqual("", fixture.audit.read_text())
        for _ in range(2):
            failure = fixture.send(fixture.request(self.other))
            self.assertEqual("FAILED", failure["status"])
            self.assertIn("Inference runtime unavailable", failure["error"])
            self.assertIn("Authored tensor import blocked", failure["error"])
        self.assertEqual(["torch"], fixture.audit.read_text().splitlines())
        self.assertTrue(fixture.send(fixture.request(self.raw))["cache_hit"])

    def test_missing_mps_refuses_once_and_cache_stays_usable(self):
        fixture = self.fixture(mode="no-mps", fallback=True)
        fixture.pair(self.raw)
        self.handshake(fixture)
        for _ in range(2):
            failure = fixture.send(fixture.request(self.other))
            self.assertEqual("FAILED", failure["status"])
            self.assertIn("requires actual MPS without silent CPU fallback", failure["error"])
        self.assertEqual(["torch", "spandrel", "MPS_CHECK"], fixture.audit.read_text().splitlines())
        self.assertTrue(fixture.send(fixture.request(self.raw))["cache_hit"])

    def test_cpu_fallback_setting_refused_even_when_device_claims_available(self):
        fixture = self.fixture(mode="fake-mps", fallback=True)
        self.handshake(fixture)
        failure = fixture.send(fixture.request(self.other))
        self.assertEqual("FAILED", failure["status"])
        self.assertIn("requires actual MPS without silent CPU fallback", failure["error"])
        self.assertEqual(["torch", "spandrel", "MPS_CHECK"], fixture.audit.read_text().splitlines())

    def test_successful_runtime_initialization_is_once_and_precedes_model_load(self):
        fixture = self.fixture(mode="fake-mps")
        self.handshake(fixture)
        for _ in range(2):
            failure = fixture.send(fixture.request(self.other))
            self.assertEqual("FAILED", failure["status"])
            self.assertEqual("Authored model load stop before inference", failure["error"])
        self.assertEqual(["torch", "spandrel", "MPS_CHECK", "THREADS_2", "EMPTY_CACHE", "MODEL_LOAD",
                          "EMPTY_CACHE", "MODEL_LOAD"], fixture.audit.read_text().splitlines())


if __name__ == "__main__":
    unittest.main()
