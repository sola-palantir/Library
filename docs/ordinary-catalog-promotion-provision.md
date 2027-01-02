# Ordinary catalog promotion provisioning (local administrator only)

This layer adds no browser provisioning endpoint or private publisher key. The
native Windows Manager/publisher retains the independently reviewed publisher
key and must independently inspect the exact owned running Docker container ID,
image ID, named data volume, installation identity and installed manifest. The
fixed container command is invoked through that trusted Docker administrator
boundary; do not expose it over HTTP or forward arbitrary command arguments.

```
dotnet /app/Library.Api.dll --admin-candidate-promotion <installationId> <manifestSha256> <containerId> <volumeName> <imageId> <approvedRequestSha256>
```

Canonical, bounded UTF-8 `CatalogPromotionProvisionRequest` is supplied on a
private redirected stdin stream. It includes the exact witnessed history, its
independently approved digest, immutable promotion plan and digest,
canonical publisher **public** SPKI, and separately reviewed exact Windows
library destination binding. Scope is `installed-catalog-promotion-v2`; the
canonical outer request SHA must match the approved final command argument.
The destination root ID is deterministically derived from the canonical
uppercase Windows path; role, exact path/mapping digest, promotion ID, plan
digest and fixed unused destination leaf are bound together. The command has no private key input.
It must run inside an already-running Linux ordinary catalog container,
configured as Windows-worker mode with `/data`, with the actual Docker default
hostname matching the first twelve characters of the independent full ID.
The hostname check and inode checks are defense in depth, not a substitute for
trusted Manager and Docker daemon ownership inspection.

Before provisioning, the command checks the live internal ordinary API at the
fixed loopback port 8080, refuses redirects/proxies, rejects any conflicting configured library-role root or overlapping configured
Windows mapping, and calls the actual current catalog selection verification
endpoint. It does **not** require configured general roots: an ordinary
installation with an empty roots list uses only the exact approved per-plan
destination binding. This never creates a general storage root or grants
generic scans/copies. The actual Windows Manager pins all physical namespaces,
checks unused final/partial names and fresh journal/receipt roots, and checks
actual available destination space for candidate bytes plus 64 MiB before
provisioning; the native copy checks again immediately before creation. No source path or
media is opened by this command. Only public `CatalogPromotionProvisionAuthority`
canonical JSON (including exact request and destination-binding digests,
not the library path) is returned on stdout. Failure returns nonzero with a bounded
generic stderr message. No repair or replacement is attempted.

The protected, descriptor-relative create-only
`/data/candidate-promotion-v1/<sourceCopyId>/authority.json` record uses owned
0700 directories and a single-link 0600 regular file. It binds the actual data
directory identity. A torn or occupied directory, symlink, incorrect owner,
wrong host or mismatched record is refused, never adopted. Older v1 dynamic
records are not adopted or upgraded; a colliding per-copy directory still
refuses rather than replacing any prior record. Unlike a short-lived
current-selection challenge, the public promotion record deliberately survives
a same-container API process restart, to support exact historical accepted
receipt replay. It does not extend the independently approved plan lifetime;
new approval and import always remain subject to that exact expiry and current
source row, scan and lease CAS, plus root mapping and destination checks. An
unconfigured ordinary root cannot reuse an existing unrelated physical-copy
root ID; every previous promotion under that root must have the exact same
immutable mapping digest. Conflicting historical or configured roots refuse. A replacement container's different
hostname is refused; no migration or renewal is implied.

Catalog GET reads only sanitized existing review fields. Ordinary approval and
signed completion use the existing immutable schema-7 ledger and atomic import
logic. No new approval occurs from provisioning alone. A valid receipt from a
different public key is not accepted. Exact completed receipt replay imports
nothing new even after expiration. Source and staging files remain unchanged;
no archive permission is created. Explicit configured qualification/standalone
provisions retain their prior configured-root behavior and cannot provide an
ordinary destination binding from options or environment.

Qualification: Linux generated fixtures exercise actual ordinary candidate
selection verification and exact promotion APIs via loopback Kestrel, protected
record creation/collision/tampering, mismatched root/source/host/digest/key,
expiry, service restart and exact signed replay. These are invented metadata
and structural signed fixtures, not proof of Windows native publication or a
deployed Docker installation. Actual installed Docker exec with exact owned
container, source and publisher is a separate required end-to-end qualification.
