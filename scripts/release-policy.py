#!/usr/bin/env python3
"""Choose a strictly newer preview candidate and an authenticated upgrade baseline.
The source bootstrap is used only before the first published preview exists.
"""
import argparse
import json
import re
from pathlib import Path
import xml.etree.ElementTree as ET

REPO = "sola-palantir/Library"
BOOTSTRAP_VERSION = "0.2.0-preview.10"
BOOTSTRAP_COMMIT = "7890217c5e30e51910547f82cdb8ad5ec9115c19"
PATTERN = re.compile(r"(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)-preview\.(0|[1-9]\d*)\Z", re.ASCII)


def version_key(value):
    match = PATTERN.fullmatch(value)
    if not match or any(int(x) > 999_999_999 for x in match.groups()):
        raise ValueError(f"Invalid preview SemVer: {value!r}")
    return tuple(map(int, match.groups()))


def assets_for(version):
    name = f"library-{version}"
    return [f"{name}.zip", f"{name}.zip.sha256", f"{name}.manifest.sha256"]


def select(release_pages, requested, source_version, run_number):
    if not isinstance(release_pages, list):
        raise ValueError("Invalid GitHub release response")
    releases = [r for page in release_pages for r in (page if isinstance(page, list) else [page])]
    published = []
    for release in releases:
        tag = release.get("tag_name", "")
        if release.get("draft") is not False or not tag.startswith("v"):
            continue
        version = tag[1:]
        if PATTERN.fullmatch(version):
            published.append((version_key(version), release, version))
    baseline, baseline_tag, baseline_commit = BOOTSTRAP_VERSION, "", BOOTSTRAP_COMMIT
    if published:
        _, release, baseline = max(published, key=lambda entry: entry[0])
        if release.get("immutable") is not True or release.get("prerelease") is not True:
            raise ValueError(f"Newest published preview v{baseline} is not an immutable prerelease")
        assets = release.get("assets", [])
        for name in assets_for(baseline):
            matches = [a for a in assets if a.get("name") == name]
            if len(matches) != 1 or not re.fullmatch(r"sha256:[a-f0-9]{64}", matches[0].get("digest", "")) or matches[0].get("state") != "uploaded":
                raise ValueError(f"Missing or non-verifiable release asset: {name}")
        baseline_tag, baseline_commit = "v" + baseline, ""
    previous = version_key(baseline)
    source = version_key(source_version)
    used_tags = {r.get("tag_name") for r in releases}
    if requested:
        if version_key(requested) <= previous:
            raise ValueError("Candidate must be strictly newer than the upgrade baseline")
        if version_key(requested)[:3] < source[:3]:
            raise ValueError("Candidate must not predate the source's release series")
        candidate = requested
    else:
        series = max(previous[:3], source[:3])
        ordinal = max(previous[3] + 1 if series == previous[:3] else 1,
                      source[3] if series == source[:3] else 1, run_number)
        candidate = ".".join(map(str, series)) + f"-preview.{ordinal}"
        while "v" + candidate in used_tags:
            ordinal += 1
            candidate = ".".join(map(str, series)) + f"-preview.{ordinal}"
    version_key(candidate)
    if "v" + candidate in used_tags:
        raise ValueError("Candidate tag already belongs to a release; choose a new version")
    return {"version": candidate, "baseline_version": baseline, "baseline_tag": baseline_tag,
            "baseline_commit": baseline_commit}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--releases", type=Path, required=True)
    parser.add_argument("--requested", default="")
    parser.add_argument("--run-number", type=int, required=True)
    parser.add_argument("--props", type=Path, default=Path("Directory.Build.props"))
    args = parser.parse_args()
    source = ET.parse(args.props).findtext("./PropertyGroup/Version")
    if not source or args.run_number < 1:
        parser.error("Invalid source version or run number")
    result = select(json.loads(args.releases.read_text()), args.requested, source, args.run_number)
    # Strict SemVer and fixed constants only; safe as GitHub Actions output values.
    for key, value in result.items():
        print(f"{key}={value}")


if __name__ == "__main__":
    main()
