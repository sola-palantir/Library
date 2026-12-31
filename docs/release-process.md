# Build, qualify, review, and release Library

The repository (not an individual PC or cloud scratch directory) is authoritative.
GitHub-hosted runners build and test disposable code and synthetic fixtures. Never
attach the user's media, catalog, private config, Plex or optical hardware to CI.

## One-time repository settings (repository owner)

1. Set `main` as the default branch in Settings → General (retain the old
   `feat/library-foundation` branch as historical evidence).
2. Create a branch ruleset for main: require pull requests and prevent force
   pushes/deletions. Require successful checks named `test`, `windows-compile`,
   `package-and-qualify`, and `windows-components` from the GitHub Actions
   workflows; select the exact check contexts from an actual completed PR run.
   Require the branch up to date before merging. Solo maintenance can use zero
   mandatory reviewer approvals, while still requiring PR and CI.
3. Enable [immutable releases](https://docs.github.com/en/code-security/concepts/supply-chain-security/immutable-releases)
   in repository settings. No public binary should ship without this enabled.
4. Library-owned software is source-available under [PolyForm Strict 1.0.0](../LICENSE).
   This is a public repository, so published release assets and Actions artifacts
   are public to eligible readers. Public distribution is not approved; a
   third-party license/compliance audit and a separate publication decision are
   required before releasing binaries publicly. No Windows signing identity has
   been selected. Drafts are staged, not published.

## Normal development

Create a branch from main, add tests and a changelog entry, then open a PR.
CI runs the backend/companion tests, Win-x64 compilation, frontend/media tests,
browser smoke/E2E and release policy tests. The bundle workflow uses Ubuntu
Docker and a Windows runner to check the same exact archives. The Linux
qualification uses the production deployment coordinator and real API image;
Windows packaged-component checks do **not** prove real Docker Desktop
installation. See [deployment qualification](deployment-qualification.md).

## Preview build and promotion

The `Qualify preview bundle` workflow runs automatically on PRs and main.
The Linux packaging job explicitly uses classic Docker `overlay2` on its disposable
hosted runner, matching the currently qualified Windows Docker Desktop classic
image store. It checks the single linux/amd64 archive's configuration SHA-256
against the declared runnable image ID, including the historical bootstrap. OCI
index IDs from a containerd-backed builder are not accepted as runnable IDs.
The operator's Docker settings are never changed; containerd-store installation
remains unqualified and must fail closed if the retained identity cannot resolve.
GitHub ZIP provenance attestation remains enabled; it is independent of optional
BuildKit image-index provenance. The rejected 0.3.0-preview.1 draft is retained as
failure evidence; use a new version for a corrected build.
Automatic versions are disposable qualification candidates, not release tags.

For an approved preview, dispatch the workflow on **main** with a unique
`version` such as `0.3.0-preview.1` and leave `create_draft` false for a
build/test-only candidate. Set it true only when ready for a draft prerelease;
the workflow checks the exact main SHA has a successful Validate run, attests
the candidate ZIP, and makes a draft with the exact tested ZIP and both
SHA-256 sidecars. It never publishes. If a draft creation partially fails,
inspect the draft/assets; never overwrite a published version.

Before the first release, the baseline is the historical source commit
`7890217c5e30e51910547f82cdb8ad5ec9115c19`, packaged as `0.2.0-preview.10`.
This is a reproducible *synthetic bootstrap*, not proof of a previously
published binary or the user's existing local installation. After a released
preview exists, CI selects the most recent published immutable preview,
verifies each of its three assets with GitHub CLI release attestation, and
qualifies a strictly newer candidate against those exact released bytes.
A draft, mutable release, missing digest, downgrade or invalid tag cannot
qualify. Do not bypass the baseline if verification fails.

Release assets:
- `library-VERSION.zip`: catalog-only Linux API image + Windows manager and
  companion + per-file integrity manifest.
- `library-VERSION.zip.sha256`: SHA-256 of the exact ZIP.
- `library-VERSION.manifest.sha256`: hash of the extracted release.json.

Build once: both hosted qualifications and draft promotion consume this same
candidate archive, never independently rebuild a published version.

## Publication gate

Before publishing the draft:
- Confirm all required CI checks passed on the exact main commit and review
  synthetic deployment evidence.
- Qualify a separate Windows Docker Desktop installation using the new ZIP;
  keep the actual media/catalog untouched, and retain recovery evidence.
- Confirm repository immutable releases are enabled and distribution/licensing
  approved. Review runtime/dependency licensing and code-signing strategy.
  GitHub artifact build provenance is not Windows Authenticode signing.
- Confirm version, source commit, checksums, and release notes. Verify the build:
  `gh attestation verify library-VERSION.zip -R sola-palantir/Library`.
- Publish the ready draft manually in GitHub Releases as a prerelease. After
  publication, verify immutability and `gh release verify-asset vVERSION library-VERSION.zip -R sola-palantir/Library`.

Operator installs still need explicit approval via Library Manager, not an
unattended restart. The Manager retains the frozen prior catalog, checks the
candidate, and disallows rollback after mutations are re-enabled.
See [operator delivery and recovery](deployment.md).

Stable promotion, native pairing, real-media processing, Windows code signing,
production upgrade migrations outside the current schema compatibility envelope,
and consolidated preview installation remain separate milestones.
