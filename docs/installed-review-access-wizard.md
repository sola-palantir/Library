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
credential. The existing DPAPI test covers invented bytes. A generated
installed Windows/Docker qualification with actual local worker Connect,
scan, revoke, expiry and duplicate refusal is required before real use.

### Lifecycle limits

This release permits one create-only approved hash-only profile per ordinary
container/data lineage, and at most a one-hour explicit Connect lease within
its seven-day authorization. Disconnect stops the lease; Forget access
durably revokes the identity. Expiry, revocation, a replaced/torn profile or an
older incompatible durable identity cannot be cleared by the browser, by
restarting the worker, or by retrying the fixed admin command. No automatic or
manual replacement/re-authorization mechanism is implemented in this slice.
Do not delete the protected record or catalog state to recreate access.

An ordinary service restart in the **same** container/volume clears the active
lease; the previously authorized, still-active and unrevoked local profile
can Connect again explicitly. An update/offline restore makes a fresh catalog
volume using the existing SQLite snapshot; it carries catalog settings and the
durable connection identity/revocation record, but does **not** activate/copy
the protected source profile, per-job container signing keys, or the local
DPAPI credential. A restored/updated installation with a previously recorded
identity may therefore require a separate reviewed reauthorization/migration
(which is intentionally not offered yet). Prior volumes are retained, never
silently adopted as current. Rollback after ResumeIntent remains refused.
No ordinary candidate starts from an old or absent authority.

### Clock discontinuity during a read-only scan

The read-only worker's recent contact and each newly queued scan have
process-local elapsed-time limits. The scan also retains its exact absolute
session authorization and command deadline. A clock discontinuity (including a
backward UTC step that would reverse the job's recorded time order) refuses the
scan; a previous timestamp is retained rather than inventing a future failure
time. No partial inventory is registered, even if the discontinuity is detected
during the final catalog transaction. Reconnect and explicitly queue a fresh
scan only after the Windows host and Linux Docker clock are stable. No automatic
retry, clock change or authority extension is performed.
