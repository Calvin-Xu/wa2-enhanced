#!/usr/bin/env -S uv run --script
# /// script
# requires-python = ">=3.13,<3.14"
# dependencies = ["scons==4.9.1"]
# ///
"""Build the unchanged legacy audio adapter for the Release engine ABI.

Building does not promote a lock or establish runtime/audio acceptance. Historical
Debug binaries remain unchanged. Packages retain Debug for editor/import and
select this separately compiled Release binary only for the Release engine.
"""
from __future__ import annotations

import argparse
from contextlib import contextmanager
import datetime as dt
import fcntl
import hashlib
import json
import os
from pathlib import Path, PurePosixPath
import re
import shutil
import signal
import stat
import subprocess
import sys
import tarfile
import time

ROOT = Path(__file__).resolve().parents[1]
SOURCE = ROOT / "experiments/godot_audio"
LOCK = ROOT / "runtime/native/audio_legacy_release.json"
BUILD = ROOT / "local/enhanced/native-audio-legacy-release"
SERIAL = ROOT / "local/phase1/godot-reuse-session.lock"
CPP = "27d9dd23c83871e0619fca5dc2cddfbfd69e926a"
ARCHIVE = ROOT / "local/deps/godot-reuse" / ("godot-cpp-" + CPP + ".tar.gz")
ARCHIVE_SHA = "c01332c0bc2444ca21da647be481eff5bf4dfa969351f51cc6bbf559b9512d84"
SOURCES = ("intro_loop.cpp", "SConstruct", "profile.json")
BINARY = "libwa2_intro_loop.dylib"
STAGED_BINARY = "wa2_audio_release.dylib"
SELECTOR = "wa2_audio.gdextension"
SELECTOR_TEXT = ('[configuration]\nentry_symbol="wa2_intro_loop_init"\ncompatibility_minimum="4.5"\n'
                 '[libraries]\nmacos.debug.arm64="res://addons/wa2_audio/wa2_audio.dylib"\n'
                 'macos.release.arm64="res://addons/wa2_audio/wa2_audio_release.dylib"\n')
SCHEMA = "wa2.enhanced-legacy-audio-release-build.v1"
BATCH = 1024**3


def need(value, message):
    if not value:
        raise ValueError(message)


def canonical(path):
    path = Path(path)
    need(path.is_absolute() and path.is_relative_to(ROOT) and path.resolve() == path and
         not any(p.is_symlink() for p in (path, *path.parents)), "Canonical unredirected project path")
    return path


def receipt(path):
    path = canonical(path)
    before = path.stat()
    need(stat.S_ISREG(before.st_mode) and before.st_nlink == 1 and before.st_size <= 32 * 1024**2,
         "Bounded independent regular input required")
    with path.open("rb") as stream:
        digest = hashlib.file_digest(stream, "sha256").hexdigest()
    after = path.stat()
    key = lambda row: (row.st_dev, row.st_ino, row.st_size, row.st_mtime_ns, row.st_ctime_ns)
    need(key(before) == key(after), "File changed during identity read")
    return dict(path=str(path.relative_to(ROOT)), bytes=before.st_size, sha256=digest)


def new_json(path, value):
    canonical(path)
    data = (json.dumps(value, indent=2, allow_nan=False) + "\n").encode()
    with path.open("xb") as stream:
        stream.write(data); stream.flush(); os.fsync(stream.fileno())
    need(path.read_bytes() == data, "Complete create-new result readback")


def headroom(owner=None, admission=False):
    free = shutil.disk_usage(ROOT).free
    need(free >= (12 if admission else 11) * BATCH, "Bounded native build requires12GiB admission/11GiB checkpoint")
    if owner is not None:
        size = sum(p.stat().st_size for p in owner.rglob("*") if p.is_file() and not p.is_symlink())
        need(size <= BATCH, "Native build exceeded1GiB output bound")
    return free


@contextmanager
def serial():
    canonical(SERIAL)
    before = SERIAL.lstat()
    need(stat.S_ISREG(before.st_mode) and before.st_nlink == 1, "Existing independent serial lease")
    with SERIAL.open("rb") as stream:
        need(os.fstat(stream.fileno()).st_ino == before.st_ino, "Serial lease changed")
        fcntl.flock(stream, fcntl.LOCK_EX | fcntl.LOCK_NB)
        try:
            yield dict(path=str(SERIAL.relative_to(ROOT)), inode=before.st_ino)
        finally:
            fcntl.flock(stream, fcntl.LOCK_UN)


def idle(owner, label):
    run = subprocess.run(["/bin/ps", "-axo", "pid=,comm="], capture_output=True, timeout=10, check=True)
    need(not run.stderr and run.stdout.endswith(b"\n"), "Complete process census required")
    target = owner / ("processes-" + label + ".txt")
    with target.open("xb") as stream:
        stream.write(run.stdout)
    blocked = []
    for line in run.stdout.decode().splitlines():
        fields = line.strip().split(None, 1)
        need(len(fields) == 2 and fields[0].isdigit(), "Typed process census")
        leaf = Path(fields[1]).name.casefold()
        if leaf in {"godot", "godot_mono", "dotnet", "scons", "clang", "clang++", "cc1", "ld", "wa2", "wa2playerbase", "wa2playerspecial"} or \
                leaf.startswith(("wine", "wineserver")) or leaf.endswith(".exe") or "white album2" in leaf:
            blocked.append(line)
    need(not blocked, "Serial native/compiler actor active; preserve census")
    return receipt(target)


def run(argv, cwd, owner, name, *, timeout=900):
    log = owner / (name + ".log")
    result = dict(argv=[str(x) for x in argv], cwd=str(cwd.relative_to(ROOT)), exit_code=None,
                  outer_timeout=False, owned_group_stopped=False)
    start = time.monotonic(); child = None
    env = {k: v for k, v in os.environ.items() if not k.startswith("WA2_")}
    env.update(MACOSX_DEPLOYMENT_TARGET="14.0")
    try:
        with log.open("xb") as stream:
            child = subprocess.Popen(result["argv"], cwd=cwd, env=env, stdout=stream,
                                     stderr=subprocess.STDOUT, start_new_session=True)
            result["pid"] = child.pid
            checkpoint = time.monotonic()
            while child.poll() is None:
                if time.monotonic() - start > timeout:
                    result["outer_timeout"] = True
                    raise TimeoutError("Owned native build deadline")
                if time.monotonic() >= checkpoint:
                    headroom(owner); checkpoint = time.monotonic() + 5
                time.sleep(.25)
            result["exit_code"] = child.returncode
    finally:
        if child is not None and (child.poll() is None or result["exit_code"] != 0):
            try:
                os.killpg(child.pid, signal.SIGTERM)
            except ProcessLookupError:
                pass
            try:
                child.wait(timeout=10)
            except subprocess.TimeoutExpired:
                try: os.killpg(child.pid, signal.SIGKILL)
                except ProcessLookupError: pass
                child.wait(timeout=10)
            # SCons can exit before a compiler child on a failed build. The
            # session is ours; retire remaining group members even then.
            try: os.killpg(child.pid, signal.SIGKILL)
            except ProcessLookupError: pass
            result["owned_group_stopped"] = True
            result["exit_code"] = child.returncode
        result["seconds"] = time.monotonic() - start
        if log.exists(): result["log"] = receipt(log)
        new_json(owner / (name + "-execution.json"), result)
    need(result["exit_code"] == 0, "Native build/tool failed; preserve log")
    return result


def extract_bindings(owner):
    need(receipt(ARCHIVE)["sha256"] == ARCHIVE_SHA, "Pinned cached bindings archive required")
    destination = owner / "bindings"; destination.mkdir()
    prefix = "godot-cpp-" + CPP
    with tarfile.open(ARCHIVE, "r:gz") as archive:
        members = archive.getmembers()
        need(0 < len(members) <= 8192 and sum(m.size for m in members) <= 64 * 1024**2,
             "Bounded binding source archive")
        names = set()
        for member in members:
            path = PurePosixPath(member.name)
            need(not path.is_absolute() and ".." not in path.parts and path.parts[0] == prefix and
                 member.name not in names and (member.isfile() or member.isdir()),
                 "Unique source-only contained archive members")
            names.add(member.name)
        archive.extractall(destination, members=members, filter="data")
    cpp = canonical(destination / prefix)
    need((cpp / "SConstruct").is_file() and (cpp / "LICENSE.md").is_file(), "Complete binding source root")
    return cpp


def build(label):
    need(re.fullmatch(r"[a-z0-9][a-z0-9-]{0,79}", label), "Simple fresh build label")
    canonical(BUILD); BUILD.mkdir(parents=True, exist_ok=True)
    owner = canonical(BUILD / label); owner.mkdir()
    result = dict(schema=SCHEMA, passed=False, label=label, configuration="template_release", platform="macos",
                  architecture="arm64", bindings_commit=CPP, runtime_acceptance=False, lock_promoted=False,
                  old_adapter_modified=False, profile_or_device_access=False, source_only_until_compiled=True,
                  started_utc=dt.datetime.now(dt.timezone.utc).isoformat())
    try:
        result["free_before"] = headroom(admission=True)
        with serial() as lease:
            result["serial_lease"] = lease
            result["process_before"] = idle(owner, "before")
            result["generator"] = receipt(Path(__file__).resolve())
            result["bindings_archive"] = receipt(ARCHIVE)
            need(result["bindings_archive"]["sha256"] == ARCHIVE_SHA, "Exact bindings archive")
            original = [SOURCE / name for name in SOURCES] + [ROOT / "LICENSE"]
            result["source_files"] = [receipt(p) for p in original]
            need({p.name for p in SOURCE.iterdir()} == set(SOURCES), "Exact three-file original native source domain")
            source = owner / "source"; source.mkdir()
            for p in original: shutil.copyfile(p, source / p.name)
            result["staged_sources"] = [receipt(source / p.name) for p in original]
            (source / SELECTOR).write_text(SELECTOR_TEXT)
            result["selector"] = receipt(source / SELECTOR)
            cpp = extract_bindings(owner)
            result["binding_license"] = receipt(cpp / "LICENSE.md")
            result["build"] = run([sys.executable, "-m", "SCons", "platform=macos", "arch=arm64",
                "target=template_release", "macos_deployment_target=14.0", "godot_cpp_dir=" + str(cpp), "-j6"],
                source, owner, "build")
            binary = canonical(source / "bin" / BINARY)
            need(list((source / "bin").glob("*.dylib")) == [binary], "Exactly the selected new native binary")
            result["sign"] = run(["/usr/bin/codesign", "--force", "--sign", "-", str(binary)], source, owner, "sign", timeout=30)
            result["verify"] = run(["/usr/bin/codesign", "--verify", "--strict", str(binary)], source, owner, "verify", timeout=30)
            result["architecture_check"] = run(["/usr/bin/lipo", "-archs", str(binary)], source, owner, "architecture", timeout=30)
            need((owner / "architecture.log").read_text().strip() == "arm64", "Only arm64 native code")
            result["dependency_check"] = run(["/usr/bin/otool", "-L", str(binary)], source, owner, "dependencies", timeout=30)
            dependencies = [line.strip().split(" (compatibility version")[0]
                            for line in (owner / "dependencies.log").read_text().splitlines()[2:]]
            need(dependencies and all(p.startswith(("/usr/lib/", "/System/Library/")) for p in dependencies),
                 "Only system native dependencies")
            result["dependencies"] = dependencies
            result["outputs"] = {BINARY: receipt(binary), SELECTOR: receipt(source / SELECTOR), "LICENSE": receipt(source / "LICENSE")}
            need([receipt(p) for p in original] == result["source_files"] and
                 [receipt(source / p.name) for p in original] == result["staged_sources"] and
                 receipt(ARCHIVE) == result["bindings_archive"] and
                 receipt(Path(__file__).resolve()) == result["generator"] and
                 receipt(source / SELECTOR) == result["selector"] and
                 (source / SELECTOR).read_text() == SELECTOR_TEXT, "Frozen build input closure changed")
            result["process_after"] = idle(owner, "after")
            result["free_after"] = headroom(owner)
            result["passed"] = True
    except BaseException as error:
        result["failure"] = dict(type=type(error).__name__, message=str(error))
        raise
    finally:
        result["completed_utc"] = dt.datetime.now(dt.timezone.utc).isoformat()
        new_json(owner / "result.json", result)
    return owner / "result.json"


def selected(inputs):
    """Reauthenticate the root-promoted exact build and complete source closure."""
    inputs.read(Path(__file__).resolve())
    lock = inputs.document(canonical(LOCK))
    need(set(lock) == {"schema", "build"} and lock["schema"] == "wa2.audio-legacy-release-lock.v1",
         "Explicit separately accepted legacy audio Release lock required")
    def checked(row):
        need(set(row) == {"path", "bytes", "sha256"} and isinstance(row["path"], str) and
             type(row["bytes"]) is int and 0 <= row["bytes"] <= 32 * 1024**2 and
             isinstance(row["sha256"], str) and re.fullmatch("[a-f0-9]{64}", row["sha256"]), "Exact bounded source receipt")
        relative = Path(row["path"])
        need(not relative.is_absolute() and ".." not in relative.parts, "Project-relative native input")
        path = canonical(ROOT / relative); inputs.read(path, row, limit=32 * 1024**2); return path
    report = checked(lock["build"])
    need(report.parent.parent == BUILD and report.name == "result.json", "Exact native build result namespace")
    data = inputs.document(report)
    need(data["schema"] == SCHEMA and data["passed"] is True and data["configuration"] == "template_release" and
         data["platform"] == "macos" and data["architecture"] == "arm64" and data["bindings_commit"] == CPP and
         data["lock_promoted"] is False and data["old_adapter_modified"] is False and data["label"] == report.parent.name,
         "Closed isolated legacy audio Release build required")
    need(checked(data["generator"]) == Path(__file__).resolve(), "Current native builder identity")
    need(checked(data["bindings_archive"]) == ARCHIVE and data["bindings_archive"]["sha256"] == ARCHIVE_SHA,
         "Exact pinned binding archive")
    expected = [SOURCE / name for name in SOURCES] + [ROOT / "LICENSE"]
    need({p.name for p in SOURCE.iterdir()} == set(SOURCES), "Exact current native source domain")
    need(len(data["source_files"]) == len(expected) and [checked(row) for row in data["source_files"]] == expected,
         "Complete current maintained native source inputs")
    need(len(data["staged_sources"]) == len(expected), "Complete frozen staged native sources")
    for origin, row in zip(data["source_files"], data["staged_sources"]):
        path = checked(row)
        need(path == report.parent / "source" / Path(origin["path"]).name and
             (row["bytes"], row["sha256"]) == (origin["bytes"], origin["sha256"]), "Exact staged-source join")
    command = data["build"]["argv"]
    need(command[1:3] == ["-m", "SCons"] and command[3:6] == ["platform=macos", "arch=arm64", "target=template_release"] and
         data["build"]["cwd"] == str((report.parent / "source").relative_to(ROOT)), "Actual Release compiler invocation")
    need(checked(data["binding_license"]) == report.parent / "bindings" / ("godot-cpp-" + CPP) / "LICENSE.md",
         "Retained isolated binding license")
    for key in ("build", "sign", "verify", "architecture_check", "dependency_check"):
        run = data[key]
        need(run["exit_code"] == 0 and run["outer_timeout"] is False and run["owned_group_stopped"] is False,
             "Closed native build/signature check required")
        checked(run["log"])
    need(set(data["outputs"]) == {BINARY, SELECTOR, "LICENSE"}, "Complete separate addon output set")
    for name, row in data["outputs"].items():
        need(checked(row) == report.parent / "source" / ("bin" if name == BINARY else "") / name,
             "Native output must belong to the selected build")
    need(checked(data["selector"]) == report.parent / "source" / SELECTOR and
         data["selector"] == data["outputs"][SELECTOR], "Frozen dual-feature selector identity")
    selector = inputs.read(ROOT / data["outputs"][SELECTOR]["path"]).decode()
    need(selector == SELECTOR_TEXT, "Exact Debug/Release selector and common class entry symbol")
    return dict(schema="wa2.enhanced-audio-legacy-release-inputs.v1", configuration="template_release",
                lock=inputs.receipt(LOCK), build=lock["build"], outputs=data["outputs"])



if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--label", required=True)
    args = parser.parse_args()
    print(json.dumps(dict(build=str(build(args.label).relative_to(ROOT)), lock_promoted=False, runtime_acceptance=False)))
