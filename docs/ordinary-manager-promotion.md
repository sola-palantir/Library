# Inactive trusted Manager promotion service

This implementation deliberately adds no selectable production action, CLI
entry, browser path/key input, generic signing or ordinary job execution.
The following internal service is intended for a future reviewed local
administrative adapter. That adapter must obtain independently reviewed
historical evidence from the stopped witnessed queue and an independently
approved exact local review. It must hold an existing exclusive maintenance
lease, not create a missing lock, and use the exact installed Manager package.

The canonical `CatalogPromotionAdminReview` contains historical history and
digest, immutable catalog promotion plan and digest, independent publisher
public SPKI, exact historical plan path, native copy plan and digest, and a
separate external receipt directory. Source, staging, library, copy-journal
and receipt roots are exact, physically distinct local NTFS directories; the
writable roots must be disjoint from the installation, historical plan and
tools. Historic source/stage mappings and job/command/selection are re-derived
from the exact retained installed plan and invocation. The private publisher
key is a separately supplied local ECDSA key, not contained in a review,
network payload, Docker command or browser response.

Three independent calls, with exact local approval digests, are required:

1. `ProvisionAsync` verifies the existing Ready installation's exact owned
   healthy Docker container, image, named local data-only volume, localhost
   binding and ordinary Windows-worker environment, then invokes only the
   fixed v2 container-admin promotion provision command including the exact
   request digest. The public response must match exact reviewed
   history/plan/key/context/request and destination-binding digests. The
   ordinary per-plan destination root ID is deterministic from the exact
   approved Windows path; generic catalog roots may be empty. Native physical
   root isolation, fresh unused output/journal/receipt and sufficient space
   for staged bytes plus 64 MiB are required before provisioning and checked
   again by the native copy. No approval is created.
2. The user must separately approve the exact plan through the existing
   ordinary catalog UI. Then `PublishAsync` revalidates the current owned
   container and reads the actual exact durable approved revision 1, including
   source, stage, library destination and no archive authority. The local key
   must match the separately reviewed public key. Only the existing native
   no-overwrite publisher can create the physical library candidate, verify
   and sign its actual native evidence. The canonical signed receipt and
   native evidence are retained in a fresh create-only pinned external
   `promotion-publication-receipt.json`. Physical publication does not import
   anything. Interrupted or collided publication is not retried.
3. `ImportAsync` requires separate approved raw receipt SHA-256 and exact
   public authority. It verifies the signed publication and its exact native
   evidence, freshly checks all three durable copy-journal digests, and
   independently rehashes original, staged and published files using pinned
   deny-write/delete handles retained across the fixed catalog completion
   request. It never auto-approves, auto-publishes or retries. The API still
   owns final current selection/root/lease CAS and immutable derived lineage.
   An exact previously accepted receipt can be replayed only as the same
   output IDs, without registering anything new. Stale or expired new import
   refuses. Source and staged files always remain untouched.

Linux deterministic tests exercise canonical review/copy/root binding,
actual generated-catalog approval projection, owned Docker inspection and
fixed argument construction, public authority binding and structural signed
receipt tampering. No actual Docker exec, Windows publication, import against
an installed ordinary container or user media is run by those tests. An
invented-only exact installed Manager/publisher/ordinary Docker qualification,
separate operator review and explicit activation are still required.
