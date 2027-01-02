"""Tests for the CI release archive gate (no Docker or package execution)."""
import contextlib
import hashlib
import importlib.util
import io
import json
from pathlib import Path
import stat
import tempfile
import unittest
import warnings
import zipfile

loader = importlib.util.spec_from_file_location(
    "qualification", Path(__file__).with_name("qualify-release-archive.py")
)
qualification = importlib.util.module_from_spec(loader)
loader.loader.exec_module(qualification)


class ArchiveQualificationTests(unittest.TestCase):
    def setUp(self):
        self.directory = tempfile.TemporaryDirectory()
        self.addCleanup(self.directory.cleanup)
        self.root = Path(self.directory.name)
        self.archive = self.root / "fixture.zip"
        self.destination = self.root / "expanded"
        self.files = {
            "api-image.tar": b"synthetic image",
            "manager/Library.Manager.exe": b"synthetic manager",
            "companion/Library.Companion.exe": b"synthetic companion",
        }

    def package(self, *, additional=None, changed=None, modify_manifest=None):
        manifest = {
            "version": "0.0.1-preview.1", "imageFile": "api-image.tar",
            "files": [{"path": name, "bytes": len(content),
                       "sha256": hashlib.sha256(content).hexdigest()}
                      for name, content in self.files.items()],
        }
        if modify_manifest:
            modify_manifest(manifest)
        manifest_bytes = json.dumps(manifest).encode()
        with zipfile.ZipFile(self.archive, "w") as z:
            z.writestr("manager/", b"")
            z.writestr("companion/", b"")
            for name, content in self.files.items():
                z.writestr(name, (changed or {}).get(name, content))
            z.writestr("release.json", manifest_bytes)
            for name, content in additional or []:
                with warnings.catch_warnings():
                    warnings.simplefilter("ignore", UserWarning)
                    z.writestr(name, content)
        self.archive.with_suffix(".manifest.sha256").write_text(
            hashlib.sha256(manifest_bytes).hexdigest() + "  release.json\n")
        self.rehash()

    def rehash(self):
        self.archive.with_suffix(".zip.sha256").write_text(
            qualification.digest(self.archive) + "  fixture.zip\n")

    def check(self):
        with contextlib.redirect_stdout(io.StringIO()):
            qualification.qualify_archive(self.archive, self.destination)

    def test_exact_archive(self):
        self.package()
        self.check()
        self.assertEqual(b"synthetic manager", (self.destination / "manager/Library.Manager.exe").read_bytes())

    def test_archive_hash_mismatch(self):
        self.package()
        with self.archive.open("ab") as stream:
            stream.write(b"tamper")
        with self.assertRaisesRegex(ValueError, "Archive SHA-256 mismatch"):
            self.check()
        self.assertFalse(self.destination.exists())

    def test_manifest_hash_mismatch(self):
        self.package()
        self.archive.with_suffix(".manifest.sha256").write_text("0" * 64 + "  release.json\n")
        with self.assertRaisesRegex(ValueError, "manifest SHA-256 mismatch"):
            self.check()

    def test_unlisted_file_is_refused(self):
        self.package(additional=[("hidden.exe", b"unexpected")])
        with self.assertRaisesRegex(ValueError, "differ"):
            self.check()

    def test_path_traversal_is_refused(self):
        self.package(additional=[("../escape", b"unexpected")])
        with self.assertRaisesRegex(ValueError, "Unsafe archive path"):
            self.check()
        self.assertFalse((self.root / "escape").exists())

    def test_symlink_is_refused(self):
        link = zipfile.ZipInfo("malicious")
        link.external_attr = (stat.S_IFLNK | 0o777) << 16
        link.create_system = 3
        self.package(additional=[(link, b"../escape")])
        with self.assertRaisesRegex(ValueError, "Nonregular"):
            self.check()

    def test_case_collision_is_refused(self):
        self.package(additional=[("MANAGER/Library.Manager.exe", b"unexpected")])
        with self.assertRaisesRegex(ValueError, "collision"):
            self.check()

    def test_case_collision_in_directory_is_refused(self):
        self.files["MANAGER/nested.dll"] = b"case collision"
        self.package()
        with self.assertRaisesRegex(ValueError, "collision"):
            self.check()

    def test_artifact_tampering_despite_matching_archive_hash_is_refused(self):
        self.package(changed={"api-image.tar": b"synthetic jmage"})
        with self.assertRaisesRegex(ValueError, "Artifact SHA-256 mismatch"):
            self.check()

    def test_bad_artifact_size_is_refused(self):
        self.package(changed={"api-image.tar": b"short"})
        with self.assertRaisesRegex(ValueError, "size mismatch"):
            self.check()

    def test_existing_destination_is_not_modified(self):
        self.package()
        self.destination.mkdir()
        (self.destination / "untouched").write_bytes(b"safe")
        with self.assertRaises(FileExistsError):
            self.check()
        self.assertEqual(b"safe", (self.destination / "untouched").read_bytes())

    def test_legacy_bundle_refuses_unadvertised_recovery_artifacts(self):
        self.files["recovery-workspace/api/Library.Api.exe"] = b"not advertised"
        self.package()
        with self.assertRaisesRegex(ValueError, "Unadvertised recovery"):
            self.check()
        self.assertFalse(self.destination.exists())

    def test_recovery_workspace_manifest_requires_complete_exact_capability(self):
        prefix = qualification.RECOVERY_PREFIX
        files = {prefix + name: {"bytes": 10000000 if name in qualification.RECOVERY_APPHOSTS else 1}
                 for name in qualification.RECOVERY_FIXED_FILES | {"api/wwwroot/assets/index-abcdef.js"}}
        manifest = {"recoveryWorkspace": qualification.RECOVERY_CAPABILITY,
                    "sourceCommit": "a" * 40, "sourceTree": "b" * 40}
        qualification.validate_recovery_workspace(manifest, files)
        for field, value in (("recoveryWorkspace", "future"), ("sourceCommit", "0" * 40), ("sourceTree", None)):
            with self.subTest(field=field), self.assertRaisesRegex(ValueError, "capability or missing exact"):
                qualification.validate_recovery_workspace({**manifest, field: value}, files)
        for name in ("api/Library.Api.exe", "api/wwwroot/index.html", "api/wwwroot/assets/index-abcdef.js",
                     "api/ASPNET-LICENSE.TXT", "manager/THIRD-PARTY-NOTICES.TXT"):
            incomplete = dict(files)
            del incomplete[prefix + name]
            with self.subTest(missing=name), self.assertRaisesRegex(ValueError, "Incomplete recovery"):
                qualification.validate_recovery_workspace(manifest, incomplete)
        for name in ("api/Library.Api.dll", "manager/hostfxr.dll", "companion/another.exe", "api/wwwroot/assets/evil.exe"):
            with self.subTest(extra=name), self.assertRaisesRegex(ValueError, "Unexpected recovery"):
                qualification.validate_recovery_workspace(manifest, {**files, prefix + name: {"bytes": 1}})
        with self.assertRaisesRegex(ValueError, "bounded private"):
            qualification.validate_recovery_workspace(manifest, {**files, prefix + "api/Library.Api.exe": {"bytes": 9}})
        with self.assertRaisesRegex(ValueError, "path casing"):
            qualification.validate_recovery_workspace(manifest, {**files, "Recovery-Workspace/extra": {"bytes": 1}})



if __name__ == "__main__":
    unittest.main()
