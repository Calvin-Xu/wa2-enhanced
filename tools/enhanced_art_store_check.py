#!/usr/bin/env -S uv run --script
# /// script
# requires-python = ">=3.12,<3.14"
# dependencies = []
# ///
"""Pure generated-art store regression checks; authored temporary data only."""
import hashlib
import json
import os
from pathlib import Path
import struct
import subprocess
import sys
import tempfile
import unittest
from unittest import mock
import zlib
sys.path.insert(0, str(Path(__file__).resolve().parent))
import enhanced_art_store as art

def png():
    def chunk(kind, data):
        return struct.pack('>I', len(data)) + kind + data + struct.pack('>I', zlib.crc32(kind + data))
    return b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', struct.pack('>IIBBBBB', 2, 2, 8, 6, 0, 0, 0)) + chunk(b'IDAT', zlib.compress((b'\0' + b'\xff\0\0\xff' * 2) * 2)) + chunk(b'IEND', b'')

def pair(root, label='1', model='test-model', padding=0, algorithm=art.ALGORITHM):
    rgba = hashlib.sha256(label.encode()).hexdigest()
    weight = hashlib.sha256(model.encode()).hexdigest()
    key = art.key_for(rgba, 1, 1, model, weight, algorithm=algorithm)
    image = root/'images'/(key+'.png')
    with image.open('xb') as stream:
        stream.write(png())
        if padding:
            stream.write(b'\0' * padding)
    meta = dict(key=key, rgba_sha256=rgba, weights_sha256=weight, model=model, native_scale=2,
                output_scale=2, output_format='png', size=[2,2], generated_only=True,
                algorithm=algorithm, alpha_rgb_policy=art.ALPHA_RGB_POLICY, output_sha256=art.sha(image))
    art.atomic_json(image.with_suffix('.json'), meta)
    return key

class StoreTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory(prefix='wa2-art-store-tests-')
        self.base = Path(self.tmp.name).resolve()
        self.root = art.ensure_store(self.base/'store')
    def tearDown(self):
        self.tmp.cleanup()
    def test_pin_promotes_without_image_copy_or_changes(self):
        with art.exclusive_lease(self.root):
            key=pair(self.root)
            before=art.inspect_pair(self.root,key)
            data=before.image.read_bytes(); ino=before.image.stat().st_ino
            art.pin_pair(self.root,key); art.pin_pair(self.root,key)
            after=art.inspect_pair(self.root,key)
            self.assertTrue(after.pinned)
            self.assertEqual(ino,after.image.stat().st_ino)
            self.assertEqual(data,after.image.read_bytes())
        status=art.store_status(self.root)
        self.assertEqual((1,0),(status['pinned_count'],status['unpinned_count']))
    def test_temporary_clear_preserves_pin_unknown_partial(self):
        with art.exclusive_lease(self.root):
            pinned=pair(self.root,'p'); temporary=pair(self.root,'t')
            art.pin_pair(self.root,pinned)
            partial=self.root/'images'/('b'*64+'.png'); partial.write_bytes(b'unique failed partial')
            unknown=self.root/'images'/'notes.txt'; unknown.write_text('preserve')
            input_path=self.root/'inputs'/('c'*64+'.rgba'); input_path.write_bytes(b'failed input')
        result=art.clear(self.root,'temporary',self.base/'clear.json')
        self.assertEqual(1,result['pairs']); self.assertTrue(result['pinned_untouched'])
        self.assertTrue(art.inspect_pair(self.root,pinned).pinned)
        self.assertIsNone(art.inspect_pair(self.root,temporary))
        self.assertTrue(partial.exists() and unknown.exists() and input_path.exists())
    def test_pinned_clear_is_explicit_and_temporary_survives(self):
        with art.exclusive_lease(self.root):
            p=pair(self.root,'p'); t=pair(self.root,'t'); art.pin_pair(self.root,p)
        self.assertEqual(1,art.clear(self.root,'pinned',self.base/'pinned.json')['pairs'])
        self.assertIsNone(art.inspect_pair(self.root,p)); self.assertIsNotNone(art.inspect_pair(self.root,t))
        self.assertFalse((self.root/'pins'/(p+'.json')).exists())
    def test_invalid_pin_protects_pair_from_clear(self):
        with art.exclusive_lease(self.root):
            key=pair(self.root)
            art.atomic_json(self.root/'pins'/(key+'.json'),dict(schema=art.PIN_SCHEMA,key=key,output_sha256='0'*64))
        self.assertEqual(0,art.clear(self.root,'all',self.base/'all.json')['pairs'])
        self.assertTrue((self.root/'images'/(key+'.png')).exists())
    def test_corrupt_image_is_preserved(self):
        with art.exclusive_lease(self.root):
            key=pair(self.root)
            with (self.root/'images'/(key+'.png')).open('ab') as out: out.write(b'changed')
        self.assertEqual(0,art.clear(self.root,'all',self.base/'all.json')['pairs'])
        self.assertTrue((self.root/'images'/(key+'.png')).exists())
    def test_legacy_key_contract_preserved_and_batch_identity_distinct(self):
        expected=hashlib.sha256(('a'*64+'|1|2|m|'+'b'*64+'|3|v3-alpha-zero-extend|webp-lossless-v1').encode()).hexdigest()
        self.assertEqual(expected,art.key_for('a'*64,1,2,'m','b'*64,3,'webp',algorithm='v3-alpha-zero-extend'))
        self.assertNotEqual(expected,art.key_for('a'*64,1,2,'m','b'*64,3,'webp'))
    def test_legacy_pins_and_temporary_entries_remain_manageable(self):
        with art.exclusive_lease(self.root):
            pinned=pair(self.root,'old-p',algorithm='v3-alpha-zero-extend')
            temporary=pair(self.root,'old-t',algorithm='v3-alpha-zero-extend')
            art.pin_pair(self.root,pinned)
        self.assertEqual(1,art.store_status(self.root)['pinned_count'])
        self.assertEqual(1,art.clear(self.root,'temporary',self.base/'old-temp-clear.json')['pairs'])
        self.assertTrue(art.inspect_pair(self.root,pinned).pinned)
        self.assertIsNone(art.inspect_pair(self.root,temporary))
        self.assertEqual(1,art.clear(self.root,'pinned',self.base/'old-pin-clear.json')['pairs'])
    def test_symlink_rejected(self):
        linked=self.base/'link'; linked.symlink_to(self.root)
        with self.assertRaises(ValueError): art.ensure_store(linked)
    def test_old_marker_requires_migration(self):
        old=self.base/'old'; old.mkdir(); art.atomic_json(old/'.wa2-art-cache.json',dict(schema='wa2.enhanced-art-cache.v1',generated_only=True))
        with self.assertRaises(ValueError): art.ensure_store(old)
    def test_marker_and_output_links_rejected(self):
        with art.exclusive_lease(self.root):
            key=pair(self.root); path=self.root/'images'/(key+'.png')
            other=self.base/'other.png'; path.rename(other); path.symlink_to(other)
        self.assertEqual(0,art.clear(self.root,'all',self.base/'all.json')['pairs'])
        self.assertTrue(other.exists())
    def test_global_eviction_includes_other_model_and_preserves_pin(self):
        with art.exclusive_lease(self.root):
            a=pair(self.root,'a','first-model',33<<20)
            b=pair(self.root,'b','second-model',33<<20)
            p=pair(self.root,'p','pinned-model'); art.pin_pair(self.root,p)
            os.utime(self.root/'images'/(a+'.json'),ns=(1,1))
            result=art.trim_unpinned(self.root,(),64,models={'second-model':{}})
            self.assertEqual(1,result['evicted_pairs']); self.assertTrue(result['qualified_budget_met'])
            self.assertIsNone(art.inspect_pair(self.root,a)); self.assertIsNotNone(art.inspect_pair(self.root,b))
            self.assertTrue(art.inspect_pair(self.root,p).pinned)
    def test_lock_excludes_other_producer_and_clear(self):
        code="import sys; sys.path.insert(0,sys.argv[2]); import enhanced_art_store as a\ntry:\n with a.exclusive_lease(sys.argv[1]): pass\nexcept BlockingIOError: sys.exit(0)\nsys.exit(1)"
        with art.exclusive_lease(self.root):
            child=subprocess.run([sys.executable,'-c',code,str(self.root),str(Path(art.__file__).parent)],capture_output=True)
            self.assertEqual(0,child.returncode,child.stderr.decode())
            with self.assertRaises(BlockingIOError): art.clear(self.root,'all',self.base/'blocked.json')
        self.assertFalse((self.base/'blocked.json').exists())
    def test_receipt_collision_refuses_before_removal(self):
        with art.exclusive_lease(self.root): key=pair(self.root)
        receipt=self.base/'receipt.json'; receipt.write_bytes(b'keep')
        with self.assertRaises(ValueError): art.clear(self.root,'all',receipt)
        self.assertIsNotNone(art.inspect_pair(self.root,key)); self.assertEqual(b'keep',receipt.read_bytes())
    def test_trim_never_hashes_valid_or_malformed_pinned_images(self):
        with art.exclusive_lease(self.root):
            valid=pair(self.root,'valid-pinned'); art.pin_pair(self.root,valid)
            malformed=pair(self.root,'malformed-pinned')
            (self.root/'pins'/(malformed+'.json')).write_bytes(b'invalid pin retained')
            temporary=pair(self.root,'temporary')
            protected={self.root/'images'/(key+'.png') for key in (valid,malformed)}
            original_sha=art.sha
            def only_temporary(path):
                if path in protected:
                    raise AssertionError('Pinned image opened for hashing')
                return original_sha(path)
            original_open=Path.open
            def only_temporary_open(path,*args,**kwargs):
                if path in protected:
                    raise AssertionError('Pinned image opened during temporary retention')
                return original_open(path,*args,**kwargs)
            with mock.patch.object(art,'sha',side_effect=only_temporary) as hashed, mock.patch.object(Path,'open',new=only_temporary_open):
                result=art.trim_unpinned(self.root,(),64)
            self.assertEqual(0,result['evicted_pairs'])
            self.assertTrue(result['qualified_budget_met'])
            self.assertEqual([self.root/'images'/(temporary+'.png')], [call.args[0] for call in hashed.call_args_list])
            self.assertTrue(all(path.exists() for path in protected))

    def test_status_read_does_not_acquire_worker_lease(self):
        with art.exclusive_lease(self.root):
            pair(self.root)
            self.assertEqual(1,art.store_status(self.root)['unpinned_count'])

if __name__=='__main__': unittest.main(verbosity=2)
