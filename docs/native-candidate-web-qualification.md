# Isolated candidate queue web qualification

This standalone executable lives under **tests**, is never registered with the
Library API, and is not packaged for production. No browser route executes an
encoder, accepts a worker claim, creates approvals or credentials, imports a
catalog or publishes/archives a candidate. It binds exactly to ephemeral IPv4
loopback, validates the Host and any Origin against that address, serves four
fixed static assets, exposes only state and allowlisted revision-bound controls,
and requires the per-process token on controls. No path comes from HTTP.
This is a local test surface, not the production authentication model.

Build from the project checkout with the pinned SDK:

```sh
dotnet build tests/Library.CandidateWebQualification -c Release
mkdir /tmp/library-invented-queue
dotnet run --no-build -c Release --project tests/Library.CandidateWebQualification -- --invented-queue /tmp/library-invented-queue
```

On Windows use a new, empty canonical absolute scratch directory instead. Open
the printed `QUALIFICATION_URL`. The three invented jobs contain **structural
test metadata only** and one invented fixed encoder-progress snapshot; no
media is created, opened or encoded. It uses the real SQLite queue admission,
claim, progress, CAS revisions, and pause/resume/cancel transitions. The store
is reopened using the exact original UUID before serving any state. Active
cancel is a durable **request**, not a claim that an encoder stopped. Pending
cancel is terminal cancellation, not permission to retry. It cannot report a
successful candidate, change active reservations, dispatch a queued job or
synthesize native receipt authority. Start a new empty scratch directory for
another run; never delete/reuse old DB state as an operational retry.

For read-only evidence of an actual **generated** terminal qualification, use
the existing native receipt qualification console's `TERMINAL` mode, which
produces a fresh fixture directory named
`avc-reviewed-pps-synthetic-<uuid>`. Use its approved exact
`receipt-roundtrip-evidence.json` SHA-256 as the third parameter, **not** user
media, a real-title fixture or a production queue:

```powershell
dotnet run --no-build -c Release --project tests/Library.CandidateWebQualification -- --native-evidence C:\isolated\avc-reviewed-pps-synthetic-<uuid> <approved-evidence-sha256>
```

The native evidence mode pins the generated terminal harness evidence, exact
signed receipt, command, original fixture source/root, queue instance and
external witness; it opens the terminal ledger with its existing exact
history/witness validation and requires the actual persisted
`candidate-completed` evidence with the same signed receipt digest. The
witness must remain unchanged for every view. Only that completed job is shown;
this is not a new qualification run or archive authorization. Controls are
disabled and no token is issued. The ledger may acquire its existing
read/validation witness lock; no new state, media or receipt is written.
A valid record attests the previously verified candidate at that time, not a
fresh examination of its current media bytes. The qualification host does
not touch media. If the evidence, witness or ledger cannot be validated,
the host refuses it.

The separate browser tests instantiate the same executable and exercise the
real durable queue over the exact loopback endpoint, including refusal of
unapproved/stale controls. No actual application routes/services, release
package, worker credentials, production paths or Plex changes are involved.

Remaining actual-app gates: locally provisioned Companion key/role/root
identity with an OS-protected credential lifecycle; authenticated native
dispatch and heartbeat/cancellation acknowledgment, reconciliation after
disconnect or uncertain candidate; exact source-specific native approvals
and HDR guard, and sustained proof/export validity during real long-title
jobs. Integrate the queue presentation into the Library UI only when those
endpoints are scoped and enabled by reviewed deployment/manager gates.
Actual candidate completion remains distinct from archive eligibility, and
production promotion/opening native paths remains separately gated.

The isolated CI workflow also publishes a disposable, self-contained Windows
x64 host ZIP for the exact test branch revision, with an outer SHA-256 and
inner `qualification-manifest.json` recording commit, tree, and every file's
length and SHA-256 (including private .NET/ASP.NET runtime). It does not install
a system runtime, and it is not a Library release. Verify the archive and
complete extracted manifest independently before invoking
`CandidateWebQualification.exe --native-evidence <generated fixture dir> <approved evidence SHA-256>`.
No production configuration or media may be passed to this qualification
surface. Stop the host with Ctrl+C when done.
