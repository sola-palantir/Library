# Contributing to Library

GitHub is the source of truth. Preserve the user's real media, catalog and
credentials on their local computer; cloud CI uses synthetic fixtures only.

## Branches and review
- `main`: integration branch, always intended to be buildable. Start feature
  branches from current main, use focused commits and pull requests, and never
  force-push main.
- Before merge, require the `Validate / test`, `Validate / windows-compile`,
  `Qualify preview bundle / package-and-qualify`, and
  `Qualify preview bundle / windows-components` checks. Configure the equivalent
  required status checks/ruleset in GitHub Settings (server-side administration);
  this document does not itself enforce them.
- Describe the change, regression test, known limitations and rollback/data
  implications. Add a changelog entry for user-facing changes.
- Keep the development and preview installations separate. Never point test code
  at the local media library, production database, Plex, or an optical device.
  Real-hardware/media operations require separate explicit operator qualification.

## Licensing

[PolyForm Strict 1.0.0](LICENSE) governs Library-owned software only. This
document does not grant a general right to distribute or modify Library.
Third-party components keep their own licenses. Obtain separate permission
for uses not granted by the license; public release and signing decisions
remain independent.

## Versioning and channels

Library uses semantic versions; the source version is in Directory.Build.props.
The three intended channels are:

| Channel | Example | Purpose |
|---|---|---|
| Development | 0.3.0-dev.42 | CI runs and synthetic artifacts; not an operator update |
| Preview | 0.3.0-preview.1 | Human-approved, immutable GitHub prerelease |
| Stable | 0.3.0 | Reserved until stable delivery and production qualification |

The manager currently supports catalog-only preview delivery; dev/stable
installation is deliberately not enabled by this milestone. Never reuse a
published version. Increment preview numbers for compatible preview updates,
or the release series for breaking/dependency changes. Use `v<version>` tags.
Annotate migrations and compatibility boundaries in the changelog.

See [release operations](docs/release-process.md), [development](docs/development.md)
and [deployment](docs/deployment.md). A green CI run is not proof of real Windows
Docker Desktop, optical hardware, production media, or playback qualification.
