"""Bounded disposable qualification package only; never a Library release."""
import hashlib
import json
import pathlib
import re
import subprocess
import sys
import zipfile

def sha(path):
    with path.open("rb") as f:
        return hashlib.file_digest(f, "sha256").hexdigest()

def main():
    if len(sys.argv) != 3:
        raise ValueError("Usage: package_host.py <fresh publish dir> <new package dir>")
    source, destination = map(pathlib.Path, sys.argv[1:])
    if not source.is_dir() or source.is_symlink() or destination.exists():
        raise ValueError("Explicit existing publish and unused destination required")
    commit = subprocess.check_output(["git", "rev-parse", "HEAD"], text=True).strip()
    tree = subprocess.check_output(["git", "rev-parse", "HEAD^{tree}"], text=True).strip()
    if not re.fullmatch(r"[0-9a-f]{40}", commit) or not re.fullmatch(r"[0-9a-f]{40}", tree):
        raise ValueError("Exact source provenance required")
    # ProjectReference links the API as a library. Do not deliver its
    # executable, standalone runtime manifest or default app configuration.
    excluded = {"Library.Api", "Library.Api.exe", "Library.Api.deps.json",
                "Library.Api.runtimeconfig.json", "Library.Api.staticwebassets.endpoints.json",
                "Library.Api.staticwebassets.runtime.json", "appsettings.json"}
    static_assets = {"index.html", "qualification.css", "qualification.mjs", "qualification-state.mjs"}
    files = {}
    total = 0
    for p in sorted(source.rglob("*")):
        if p.is_symlink():
            raise ValueError("Publish must not contain links")
        if p.is_dir():
            continue
        relative = p.relative_to(source).as_posix()
        if relative in excluded:
            continue
        if relative.startswith("wwwroot/") and relative.removeprefix("wwwroot/").removesuffix(".gz").removesuffix(".br") not in static_assets:
            raise ValueError("Only test-only static UI assets may be packaged")
        if not p.is_file() or not re.fullmatch(r"[A-Za-z0-9_.\-/]+", relative):
            raise ValueError("Unexpected published path")
        if relative.lower() in (k.lower() for k in files) or any(x in ("", ".", "..") for x in relative.split("/")):
            raise ValueError("Ambiguous published path")
        size = p.stat().st_size
        total += size
        files[relative] = {"bytes": size, "sha256": sha(p)}
        if len(files) > 800 or total > 300 * 1024 * 1024:
            raise ValueError("Disposable package exceeds byte or file budget")
    required = {"CandidateWebQualification.exe", "CandidateWebQualification.dll",
                "CandidateWebQualification.runtimeconfig.json", "hostfxr.dll", "coreclr.dll",
                "wwwroot/index.html", "wwwroot/qualification.mjs", "wwwroot/qualification-state.mjs",
                "wwwroot/qualification.css"}
    if not required <= files.keys() or "qualification-manifest.json" in files:
        raise ValueError("Incomplete self-contained qualification host")
    destination.mkdir()
    archive = destination / f"candidate-web-qualification-{commit[:12]}-win-x64.zip"
    manifest = json.dumps({"version": 1, "syntheticOnly": True, "sourceCommit": commit,
                           "tree": tree, "files": files}, sort_keys=True, separators=(",", ":")).encode()
    with zipfile.ZipFile(archive, "x", zipfile.ZIP_DEFLATED, compresslevel=6) as z:
        for name in files:
            z.write(source / name, name)
        z.writestr("qualification-manifest.json", manifest)
    # Independently verify entire zip inventory and every file hash before
    # artifact publication. The outer checksum is not a release signature.
    with zipfile.ZipFile(archive, "r") as z:
        if z.namelist() != [*files, "qualification-manifest.json"] or z.read("qualification-manifest.json") != manifest:
            raise ValueError("Package inventory or manifest changed")
        for name, expected in files.items():
            with z.open(name) as f:
                digest = hashlib.file_digest(f, "sha256").hexdigest()
            if digest != expected["sha256"] or z.getinfo(name).file_size != expected["bytes"]:
                raise ValueError("Package byte proof differs")
    (destination / (archive.name + ".sha256")).write_text(sha(archive) + "  " + archive.name + "\n", encoding="ascii")
    print(f"Verified {len(files)} files, {total} bytes: {archive.name}")

if __name__ == "__main__":
    main()
