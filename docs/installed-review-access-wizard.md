# Installed local read-only review access

From the exact current retained Windows x64 Manager package, run:

```
Library.Manager.exe review-access-wizard
```

This is an explicit **local GUI** action. The ordinary browser does not launch
the executable, choose its paths, supply commands or create a credential.
The existing console `Library.Companion.exe review-authorize ...` behavior
is unchanged.

The Manager requires the exact Ready installed package and pre-existing
exclusive maintenance lease. It lets the operator select exactly one local
NTFS folder (one to eight supported top-level media files, at most 128
entries), a local pinned FFprobe tools folder, and an independent local
credential parent. It pins physical directory chains, verifies the known
FFprobe SHA, refuses overlapping source/tools/installation/credential roots,
and shows the actual selected scope and seven-day expiration.

A separate explicit GUI approval creates only a fresh
`library-review-access-<guid>` credential workspace. The token is generated
locally; the DPAPI credential remains current-user encrypted:

- `worker.lock`, held exclusive by the foreground operator workflow;
- `worker-access.dpapi`, encrypted token and locally approved tools/scope;
- `api-profile.json`, canonical hash-only configuration;
- `review-access-provision.json`, exact public provision receipt only after success.

Files are fixed-name direct create-new, independently read back under native
directory/file identity pins. No rename, overwrite, partial adoption, service,
startup registration or automatic credential renewal. Interrupted files remain
for local operator review; do not remove/recreate a container profile to retry.

The second separate approval shows the exact hash-only profile digest, current
owned Docker container ID and request digest. The Manager inspects the actual
Ready retained Docker image, container, mount and port before and after the
fixed private administrative command. It refuses existing static review,
candidate scope or alternate config environment. The admin command receives
the canonical profile (approved folder, origin, expiry and token **hash**;
no raw token, tool path or media), and
returns exact public receipt. It does not Connect, scan or encode. The
original local bearer token is used later only by the established read-only
worker authentication protocol to its explicitly approved local API; it is
not persisted in the container or exposed to the browser.

The operator may separately choose to start a foreground worker. The
installation maintenance lease is released before local polling, allowing the
separately approved candidate wizard to open later. Source, tools, protected
credential files and native worker lock stay pinned until that foreground
process stops. The existing read-only protocol allows explicit Connect and
Scan with one-hour session bounds; the wizard never requests a scan itself.
Click **Cancel** in the local progress window to stop the foreground polling.
No automatic connection renewal or background relaunch occurs. The local
trusted Docker/loopback boundary must remain under operator control.

This is not archive or encode authorization. Linux deterministic tests cover
exact Docker/request/profile bindings and source/root consent checks. The
Windows-only generated namespace test covers direct credential file creation,
readback and collision/rename/write refusal; it is not an actual provisioned
credential. The existing DPAPI test covers invented bytes. The exact generated installed Windows/Docker qualification using actual local
worker Connect, scan, revoke, expiry and duplicate refusal has passed the
reviewed P0 native gate. It exercises invented source media and does not grant
authority for real-source use or a live upgrade.

### Lifecycle and explicit renewal

One immutable initial hash-only profile per ordinary container/data lineage
is followed only by at most 64 explicitly approved linked generations. Each
generation permits at most a one-hour explicit Connect lease within its
seven-day authorization. Disconnect only stops the lease; **Forget access**
durably revokes the current identity. A still-active disconnected profile is
not eligible for renewal merely because the local worker has stopped.

From the exact current retained Manager package run:

```
Library.Manager.exe review-access-renew-wizard
```

This separate local GUI action accepts no command-line or browser paths.
Stop the old foreground worker and choose its exact previous protected
credential directory. The Manager opens the previous existing worker lock
read-only and exclusively, pins the fixed protected bytes/profile/receipt,
and validates the canonical prior initial or renewal receipt against the
current exact installation/container/image/volume/port and previous profile
digest, access ID, expiry, request digest and generation. It does not
decrypt the prior DPAPI credential. A mismatched, active-local-worker,
incomplete or torn credential is refused.

Confirm and explicitly approve the **exact same canonical source folder and
RootId** as the previous profile, pinned tools, and a fresh disjoint local
DPAPI credential directory. A new folder, case-only alias or different path
is not a renewal. The historical profile records the lexical path and derived
RootId, not an historical NTFS file ID. The Manager independently pins the
currently mapped prior path, verifies the selected path matches exactly and
retains its physical identity throughout preparation. This is not a claim
that historical physical identity was retained in the old receipt.
The new access ID and token are distinct. A second explicit approval binds
the full renewal envelope to the exact prior nested profile request digest,
access ID and next generation. Only the fixed trusted Docker-admin
`--admin-review-access-renew` command may request renewal. The backend must
independently prove the **actual current** previous generation was durably
revoked or expired, has no live lease and was applied. Local expiry/receipt
alone is not permission. The immutable new generation/adoption/revocation
markers are checked; a torn partial or mismatched marker/catalog record
fails closed. The complete public renewal receipt is retained create-only
in the new credential directory. Old credentials and files remain unchanged.
No browser minting, old token reuse, superseding active authority, automatic
renewal, retry, repair or profile/DB removal or recreation. The separately
approved foreground worker may start only after disposing the installation
maintenance lease, using the fresh local DPAPI credential and pinned source,
tools and credential files.

An ordinary service restart in the **same** container/volume clears the active
lease; a previously authorized, still-active and unrevoked local profile can
Connect again explicitly. Renewal is limited to that exact retained container,
image, manifest, named volume, installation and catalog port. Update or
offline restore makes a fresh catalog volume from the SQLite snapshot; it
does not activate/copy protected source profiles, per-job container signing
keys or local DPAPI credentials. No update/restore migration or adoption is
provided. Prior volumes remain retained, never silently adopted as current.
Rollback after ResumeIntent remains refused. No ordinary candidate starts
from old, absent or terminal authority.

Linux contract tests cover initial/renewal receipt reconstruction, exact
container/context and prior digest identity, next-generation bounds, fresh
access identity and fixed renewal arguments. The Windows native gated
credential test uses only invented bytes to verify old namespace read-only
pins and fresh create-only state. The separate [PR 38](https://github.com/sola-palantir/Library/pull/38) generated installed Docker renewal qualification passed actual current-user DPAPI, foreground Connect/scan/revoke, old bearer refusal and old signed authority refusal in the same catalog process. The follow-up new generation received a fresh signed proof without a second encode. Qualification uses only generated credentials and media; separate approval is still required for a real source.

### Clock discontinuity during a read-only scan

Each explicit Connect lease also has a process-local monotonic elapsed
deadline. Material UTC/elapsed drift greater than one second invalidates
that exact lease; correcting the wall clock cannot revive it. An observed
expired profile cannot be made active again by rolling UTC backward in the
same process. A new separately approved linked generation retains its own
identity and expiry. No deadline extension or automatic renewal applies.

The read-only worker's recent contact and each newly queued scan have
process-local elapsed-time limits. The scan also retains its exact absolute
session authorization and command deadline. A clock discontinuity (including a
backward UTC step that would reverse the job's recorded time order) refuses the
scan; a previous timestamp is retained rather than inventing a future failure
time. No partial inventory is registered, even if the discontinuity is detected
during the final catalog transaction. Reconnect and explicitly queue a fresh
scan only after the Windows host and Linux Docker clock are stable. No automatic
retry, clock change or authority extension is performed.
