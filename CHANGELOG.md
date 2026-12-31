# Changelog

Updates follow semantic versioning. Preview releases remain catalog-only and
must be explicitly approved before installation.

## Unreleased — 0.3.0 preview series
- Select PolyForm Strict 1.0.0 for Library-owned software; preserve third-party
  licenses and keep public binary publication gated.
- Match Windows Docker Desktop's classic image store in hosted packaging; reject
  an OCI index ID in place of the runnable configuration digest before delivery.
- Establish a main-based branch/review workflow and release policy.
- Build a single versioned bundle, verify archive and checksums, qualify synthetic
  installation/upgrade/recovery on Linux, and validate packaged Windows
  components before promoting the same artifact.
- Stage approved previews as draft GitHub prereleases, with build provenance.
  Public publication, licensing, immutable release settings and Windows signing
  are separate gates.
- Discover compatible preview updates from GitHub in Library and require explicit
  local operator approval before the existing safe Manager update path.

## 0.2.0 preview series
- Catalog and review UI, versioned delivery and local manager with safe catalog
  backup, copy-on-upgrade, health checks and interruption recovery.
- Read-only Windows worker scanning and fixture validation; production processing
  and persistent pairing remain disabled.
- Latest local review preview: 0.2.0-preview.10-local; no public release was
  published. Source bootstrap commit: 7890217c5e30e51910547f82cdb8ad5ec9115c19.
