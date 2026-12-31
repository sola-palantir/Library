"""Guard offline Docker archives against store-specific index IDs."""
import argparse
import hashlib
import json
from pathlib import Path
import re
import tarfile

MAX_METADATA = 4 * 1024 * 1024
DIGEST = re.compile(r"sha256:[0-9a-f]{64}")


def read_member(archive, name):
    matches = [entry for entry in archive.getmembers() if entry.name == name]
    if len(matches) != 1 or not matches[0].isfile() or matches[0].size > MAX_METADATA:
        raise ValueError(f"Untrusted or ambiguous image metadata: {name}")
    with archive.extractfile(matches[0]) as file:
        return file.read()


def configuration_identity(path):
    """A classic-store runnable image ID is the digest of its config JSON."""
    with tarfile.open(path, "r:*") as archive:
        manifest = json.loads(read_member(archive, "manifest.json"))
        if not isinstance(manifest, list) or len(manifest) != 1:
            raise ValueError("Expected exactly one runnable platform in Docker save archive.")
        entry = manifest[0]
        config_path = entry.get("Config", "")
        if not re.fullmatch(r"(?:blobs/sha256/[0-9a-f]{64}|[0-9a-f]{64}\.json)", config_path):
            raise ValueError("Unexpected Docker image configuration path.")
        config = read_member(archive, config_path)
        config_hash = hashlib.sha256(config).hexdigest()
        if config_path.split("/")[-1].removesuffix(".json") != config_hash:
            raise ValueError("Docker image configuration path/digest disagreement.")
        metadata = json.loads(config)
        if metadata.get("os") != "linux" or metadata.get("architecture") != "amd64":
            raise ValueError("Expected linux/amd64 API image.")
        return "sha256:" + config_hash


def require_portable_identity(path, expected):
    if not DIGEST.fullmatch(expected):
        raise ValueError("Invalid expected Docker image ID.")
    actual = configuration_identity(path)
    if actual != expected:
        raise ValueError(
            f"Image ID {expected} is not the runnable config ID {actual}. "
            "Build on a classic Docker image store; do not rewrite the bundle or switch an operator's store."
        )
    return actual


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("bundle", type=Path)
    args = parser.parse_args()
    manifest = json.loads((args.bundle / "release.json").read_text(encoding="utf-8-sig"))
    if manifest.get("imageFile") != "api-image.tar":
        raise ValueError("Unexpected packaged API archive.")
    print(require_portable_identity(args.bundle / "api-image.tar", manifest["imageId"]))
