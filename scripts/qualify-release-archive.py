#!/usr/bin/env python3
"""Check and expand a CI release ZIP; never execute anything in it.

Hash sidecars must already have arrived through the trusted build-artifact or
authenticated release channel. This is an integrity check, not authentication.
"""
import argparse
import hashlib
import json
from pathlib import Path, PurePosixPath
import re
import stat
import zipfile


def digest(path):
    checksum = hashlib.sha256()
    with path.open("rb") as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b""):
            checksum.update(block)
    return checksum.hexdigest()


def sidecar(path, expected_name):
    line = path.read_text(encoding="ascii").strip()
    if not re.fullmatch(r"[a-f0-9]{64}  " + re.escape(expected_name), line):
        raise ValueError(f"Invalid SHA-256 sidecar: {path}")
    return line[:64]


def safe_path(name):
    pieces = name.split("/")
    if not name or any(not piece or piece in (".", "..") or piece.endswith((".", " "))
                       or re.search(r'[<>:"\\|?*\x00-\x1f]', piece)
                       or re.fullmatch(r"(?:CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])", piece.split(".")[0], re.I)
                       for piece in pieces):
        raise ValueError(f"Unsafe archive path: {name!r}")
    return PurePosixPath(name)


def qualify_archive(archive, destination):
    expected = sidecar(archive.with_suffix(".zip.sha256"), archive.name)
    expected_manifest = sidecar(archive.with_suffix(".manifest.sha256"), "release.json")
    if digest(archive) != expected:
        raise ValueError("Archive SHA-256 mismatch")
    with zipfile.ZipFile(archive) as bundle:
        entries = {}
        seen = {}
        # ZIP writers may include explicit directory entries. They too must be safe
        # and case-unique, but the manifest enumerates only regular files.
        for info in bundle.infolist():
            name = info.filename[:-1] if info.is_dir() else info.filename
            safe_path(name)
            mode = (info.external_attr >> 16) & 0o170000
            if mode not in (0, stat.S_IFDIR if info.is_dir() else stat.S_IFREG):
                raise ValueError(f"Nonregular archive entry: {name}")
            if name.casefold() in seen:
                raise ValueError(f"Duplicate/case collision: {name}")
            seen[name.casefold()] = name
            if not info.is_dir():
                entries[name] = info
        manifest_entry = entries.get("release.json")
        if not manifest_entry or manifest_entry.file_size > 1024 * 1024:
            raise ValueError("Missing/oversized release manifest")
        manifest_bytes = bundle.read(manifest_entry)
        if hashlib.sha256(manifest_bytes).hexdigest() != expected_manifest:
            raise ValueError("Release manifest SHA-256 mismatch")
        manifest = json.loads(manifest_bytes)
        artifacts = {}
        for item in manifest["files"]:
            name = item["path"]
            safe_path(name)
            if name in artifacts:
                raise ValueError(f"Duplicate manifest file: {name}")
            if not isinstance(item["bytes"], int) or item["bytes"] <= 0 or not re.fullmatch(r"[a-f0-9]{64}", item["sha256"]):
                raise ValueError(f"Invalid manifest artifact: {name}")
            artifacts[name] = item
        if set(entries) != set(artifacts) | {"release.json"} or "release.json" in artifacts:
            raise ValueError("Archive entries differ from declared manifest")
        for name in ("manager/Library.Manager.exe", "companion/Library.Companion.exe", manifest["imageFile"]):
            if name not in artifacts:
                raise ValueError(f"Required release component missing: {name}")
        # Check prefixes before extracting to prevent collisions even when the ZIP
        # omits a directory entry or has case-varying names below directories.
        prefixes = {}
        if len(artifacts) > 4000:
            raise ValueError("Too many manifest files")
        for name in seen.values():
            parts = name.split("/")
            for i in range(1, len(parts) + 1):
                prefix = "/".join(parts[:i])
                previous = prefixes.setdefault(prefix.casefold(), prefix)
                if previous != prefix or (i < len(parts) and prefix in entries):
                    raise ValueError("Archive file/directory or case collision")
        destination.mkdir(parents=True, exist_ok=False)
        for name, info in entries.items():
            target = destination.joinpath(*safe_path(name).parts)
            target.parent.mkdir(parents=True, exist_ok=True)
            if name == "release.json":
                target.write_bytes(manifest_bytes)
                continue
            item = artifacts[name]
            if info.file_size != item["bytes"]:
                raise ValueError(f"Declared size mismatch: {name}")
            checksum = hashlib.sha256()
            size = 0
            with bundle.open(info) as source, target.open("xb") as output:
                for block in iter(lambda: source.read(1024 * 1024), b""):
                    size += len(block)
                    if size > item["bytes"]:
                        raise ValueError(f"Expanded size exceeds manifest: {name}")
                    checksum.update(block)
                    output.write(block)
            if size != item["bytes"] or checksum.hexdigest() != item["sha256"]:
                raise ValueError(f"Artifact SHA-256 mismatch: {name}")
        print(json.dumps({"archiveSha256": expected, "manifestSha256": expected_manifest,
                          "version": manifest["version"], "artifactCount": len(artifacts)}))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("archive", type=Path)
    parser.add_argument("destination", type=Path)
    args = parser.parse_args()
    qualify_archive(args.archive.resolve(), args.destination.resolve())
