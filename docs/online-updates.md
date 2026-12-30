# Online update discovery and operator-approved preview installation

The application checks public release metadata at the fixed repository
[sola-palantir/Library](https://github.com/sola-palantir/Library/releases).
The Settings → Software updates panel shows the running version, update channel,
available version, release notes, archive size and whether the update is eligible.
The panel also displays an update indicator in the main navigation when an eligible
preview exists. It checks automatically at startup and hourly while visible.
The server caches successful or unsuccessful metadata checks for five minutes to
avoid exhausting GitHub's public API limit. An unavailable/unverified release is
**not** reported as an up-to-date installation.

## Channels

- Preview is the default, persisted in the local browser. It detects versions
  like `0.3.0-preview.1`. Only a strictly newer **preview** with verified
  metadata can be installed.
- Stable is informational until stable distribution is qualified.
- Development builds are CI artifacts and are intentionally excluded from
  automatic release checks. Local/unrecognized installation versions require a
  separately qualified migration rather than guessing version precedence.

## Approval and Windows host handoff

There is deliberately no web endpoint that can install software, access Docker or
execute a command on Windows. The locked-down Linux API serves discovery only,
so a malicious page cannot trigger an update. To review an exact immutable preview,
select its approval checkbox and copy the PowerShell command in Settings.

On the Windows host, use your existing trusted manager and installation path
as described in [deployment.md](deployment.md):

```powershell
# Replace the two paths with the existing verified manager and managed installation.
$manager = 'C:\LibraryData\VerifiedBundle\manager\Library.Manager.exe'
$install = 'C:\LibraryData\Library'
& $manager check-updates $install preview
# Copy the exact command from Settings, e.g.:
& $manager update-from-github $install preview 0.3.0-preview.1 <approved-zip-sha256>
```

The digest placeholder is not a usable value. The command from Settings includes
the real approved SHA-256 and does not download or execute anything until it is
run on the host. The CLI rechecks the same release and digest; changes since review
are refused. `check-updates` supports the `stable` informational channel too.
Older pre-updater versions of Library Manager must first use the existing offline
verified-bundle update procedure to install a Manager supporting these commands.
Do not point the manager at the development checkout or review pilot.

## Verification and activation

- Public metadata is fetched via HTTPS from GitHub's official REST API only;
  draft, unknown, development, wrong-channel and downgrade versions are refused.
  The release must report `immutable: true`, with exact uploaded assets
  `library-VERSION.zip`, `library-VERSION.zip.sha256`, and
  `library-VERSION.manifest.sha256`, sizes and GitHub's
  SHA-256 metadata. The sidecar must itself match its GitHub SHA-256 and say
  exactly `<zip-sha256>  library-VERSION.zip`; the second sidecar must identify
  `release.json` by SHA-256, verified again after extraction. Arbitrary URLs and redirects off
  GitHub-owned HTTPS asset delivery hosts are refused.
- The manager downloads to a unique local directory under the private existing
  installation's `downloads` subtree. It verifies compressed archive length,
  archive SHA-256, then safely extracts only manifest-listed artifacts within size
  limits. It rejects unsafe paths, duplicate or linked entries, unexpected files,
  incompatible manifests and mismatched versions or SHA-256 values.
- GitHub's immutable release and HTTPS metadata provide repository-bound
  provenance. This does **not** replace independent artifact attestation
  verification or Windows Authenticode; Windows signing still needs qualification.
  Do not run a manually acquired manager whose origin is not trusted.
- The existing Library Manager coordinator handles the actual lifecycle:
  compatibility validation, exclusive installation lease, catalog quiesce/drain,
  verified backup and candidate copy, health checks, and journaled activation.
  No production processing, pairing, real-media access or unattended restart is
  enabled. The updater inherits the existing schema/protocol compatibility limit
  and post-resume rollback prohibition.
- Failed and completed download staging remains on disk, along with the manager's
  retained releases and backups. Plan for free space for the ZIP, extracted bundle,
  retained release and catalog copies. Do not remove journaled release or backup
  resources. Inspect and manually clean only unreferenced `downloads` staging as
  a separate maintenance operation.
- If interrupted, follow the documented Manager `status` and `recover`
  procedure. A browser refresh alone does not perform recovery.

No GitHub credentials or media/catalog records are sent for discovery. This first
version intentionally provides an explicit local Manager handoff, not one-click
browser host execution; a trusted Windows bridge and end-to-end qualification
would be separate work.
