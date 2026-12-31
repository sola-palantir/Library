import hashlib
import io
import json
from pathlib import Path
import tempfile
import tarfile
import unittest
from portable_image import require_portable_identity


class PortableImageTests(unittest.TestCase):
    def archive(self, path, config=None, path_style="classic", duplicate=False, extra=False):
        config = config if config is not None else {"os": "linux", "architecture": "amd64"}
        raw = json.dumps(config).encode()
        sha = hashlib.sha256(raw).hexdigest()
        config_path = f"{sha}.json" if path_style == "classic" else f"blobs/sha256/{sha}"
        entries = [{"Config": config_path, "RepoTags": None, "Layers": []}]
        if extra:
            entries.append(entries[0])
        def add(tar, name, data):
            info = tarfile.TarInfo(name)
            info.size = len(data)
            tar.addfile(info, io.BytesIO(data))
        with tarfile.open(path, "w") as tar:
            add(tar, "manifest.json", json.dumps(entries).encode())
            add(tar, config_path, raw)
            if duplicate:
                add(tar, config_path, raw)
        return "sha256:" + sha

    def test_classic_and_blob_path_with_correct_id(self):
        with tempfile.TemporaryDirectory() as d:
            for style in ("classic", "oci"):
                path = Path(d) / f"{style}.tar"
                sha = self.archive(path, path_style=style)
                self.assertEqual(require_portable_identity(path, sha), sha)

    def test_index_id_mismatch(self):
        with tempfile.TemporaryDirectory() as d:
            path = Path(d) / "image.tar"
            self.archive(path, path_style="oci")
            with self.assertRaisesRegex(ValueError, "not the runnable config ID"):
                require_portable_identity(path, "sha256:" + "1" * 64)

    def test_refuses_non_amd64(self):
        with tempfile.TemporaryDirectory() as d:
            path = Path(d) / "image.tar"
            sha = self.archive(path, config={"os": "linux", "architecture": "arm64"})
            with self.assertRaisesRegex(ValueError, "linux/amd64"):
                require_portable_identity(path, sha)

    def test_refuses_multiple_platforms(self):
        with tempfile.TemporaryDirectory() as d:
            path = Path(d) / "image.tar"
            sha = self.archive(path, extra=True)
            with self.assertRaisesRegex(ValueError, "exactly one"):
                require_portable_identity(path, sha)

    def test_refuses_duplicate_metadata(self):
        with tempfile.TemporaryDirectory() as d:
            path = Path(d) / "image.tar"
            sha = self.archive(path, duplicate=True)
            with self.assertRaisesRegex(ValueError, "ambiguous"):
                require_portable_identity(path, sha)


if __name__ == "__main__":
    unittest.main()
