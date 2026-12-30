#!/usr/bin/env python3
import importlib.util
from pathlib import Path
import unittest

spec = importlib.util.spec_from_file_location("release_policy", Path(__file__).with_name("release-policy.py"))
policy = importlib.util.module_from_spec(spec)
spec.loader.exec_module(policy)


def release(version, immutable=True, draft=False, prerelease=True):
    return dict(tag_name="v" + version, immutable=immutable, draft=draft, prerelease=prerelease,
                assets=[dict(name=n, state="uploaded", digest="sha256:" + "a" * 64)
                        for n in policy.assets_for(version)])


class ReleasePolicyTests(unittest.TestCase):
    def test_first_version_uses_pinned_bootstrap(self):
        result = policy.select([], "0.3.0-preview.1", "0.3.0-preview.1", 1)
        self.assertEqual(result["baseline_commit"], policy.BOOTSTRAP_COMMIT)
        self.assertEqual(result["version"], "0.3.0-preview.1")

    def test_latest_immutable_preview_numeric_not_lexical(self):
        result = policy.select([[release("0.3.0-preview.9"), release("0.3.0-preview.10")]], "",
                               "0.3.0-preview.1", 3)
        self.assertEqual(result["baseline_tag"], "v0.3.0-preview.10")
        self.assertEqual(result["version"], "0.3.0-preview.11")

    def test_downgrade_and_duplicate_draft_are_refused(self):
        with self.assertRaises(ValueError):
            policy.select([release("0.3.0-preview.3")], "0.3.0-preview.2", "0.3.0-preview.1", 1)
        with self.assertRaises(ValueError):
            policy.select([release("0.3.0-preview.1", draft=True)], "0.3.0-preview.1", "0.3.0-preview.1", 1)

    def test_bad_immutable_or_digest_fails_closed(self):
        with self.assertRaises(ValueError):
            policy.select([release("0.3.0-preview.2", immutable=False)], "", "0.3.0-preview.1", 3)
        current = release("0.3.0-preview.2")
        current["assets"][0]["digest"] = ""
        with self.assertRaises(ValueError):
            policy.select([current], "", "0.3.0-preview.1", 3)

    def test_automatic_candidate_skips_draft_collision(self):
        current = release("0.3.0-preview.1", draft=True)
        self.assertEqual(policy.select([current], "", "0.3.0-preview.1", 1)["version"], "0.3.0-preview.2")

    def test_invalid_versions(self):
        for value in ("v0.3.0-preview.1", "0.3.0-preview.01", "0.3.0", "0.3.0-preview.1\nbranch=evil"):
            with self.subTest(value=value), self.assertRaises(ValueError):
                policy.version_key(value)

    def test_automatic_build_respects_new_release_series(self):
        result = policy.select([release("0.4.0-preview.12")], "", "0.3.0-preview.1", 1)
        self.assertEqual(result["version"], "0.4.0-preview.13")
        with self.assertRaises(ValueError):
            policy.select([], "0.2.0-preview.11", "0.3.0-preview.1", 1)


if __name__ == "__main__":
    unittest.main()
