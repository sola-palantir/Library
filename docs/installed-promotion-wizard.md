# Local staging promotion (separately approved strict ordinary workflow)

This operator workflow is for a **strict, signed, successfully completed**
ordinary catalog-bound candidate workspace that has stopped cleanly. It does
not apply to independently recovered DTS evidence, imported samples, unknown
HDR or unqualified media. The original and staging copy are retained. It
never replaces, deletes, archives, relocates, encodes or updates Plex.

Use the exact current installed `recovery-workspace/manager/Library.Manager.exe`.
Launch the local foreground `promotion-wizard` command (not a browser or URL
handler). The normal catalog must be running healthy, with the exact original
source selection and exact active read-only review access generation still current.
The protected ordinary v3 provision binds that generation to the reviewed plan. The Manager
holds the existing installation maintenance lease throughout. Do not update,
replace or stop the installation concurrently.

1. In the completed Candidate workspace, download **staging review JSON** and
   close the workspace completely. Keep the exact original
   `library-staging-review-<sha256>.json` filename, the prior
   `managed-candidate-plan.json`, its invocation, signed receipt ledger,
   witness, source and candidate. They are independently cross-checked; a
   browser download is not authority.
2. In the local wizard, choose that review and matching prior plan, the
   separately reviewed local NTFS destination folder, and a disjoint local
   NTFS scratch parent. The destination root must be at most **196 UTF-16
   characters** and the evidence parent at most **71 UTF-16 characters**.
   Before the evidence-creation approval, Library projects the exact final
   and partial destination names, review/audit, journal and signed receipt
   paths, with a 128-character relative reserve for the private apphost
   runtime extraction. All must fit the supported 259-character Windows
   native path limit. Choose shorter distinct local folders if refused;
   no existing files are moved or renamed and no native admission starts.
   The proposed new `library-promotion-<id>` workspace creates only `review`, `journal`, `receipt`, and `runtime` sibling folders
   after explicit approval. The current installed API is launched in a
   private, bounded Job Object to export the exact *stopped* witnessed
   history read-only. No generic subprocess, path, or key is accepted from
   the browser. Failure/timeout/changed evidence stops the workflow.
3. Review the source/stage/destination, candidate and history digests, exact
   destination mapping, physical NTFS identities of destination, journal and
   receipt directories, public publisher identity, plan and local review
   digests, and the absolute approval expiry (12-hour hard maximum). The
   one-use ephemeral signing key is held only in the foreground Manager's
   memory, not written or exported. Confirming this step provisions only the
   exact public plan through the trusted current catalog admin boundary.
4. In the ordinary browser, select the original source copy and separately
   approve the matching exact promotion plan. Then explicitly confirm the
   local wizard's one-copy action. The Manager independently re-reads the
   actual durable catalog approval; without it, publication refuses. The
   native start requires a fresh full SHA-256/identity verification of the
   original and staging bytes, all three pinned physical directory identities,
   absence of both deterministic final and partial names, and exact empty
   journal/receipt directories. The trusted catalog commits an immutable native
   admission marker for this exact local review, authority and preflight before
   native intent or copy; the Manager retains `promotion-native-start.json`
   beside the review and authority. Publication then copies exact staging bytes
   to a deterministic new name, independently reads them back, and retains a
   durable journal and signed receipt bound to that admission. An interrupted
   start, copy, or receipt operation leaves evidence and the reservation in
   place; an existing start marker always refuses a second start or no-start
   cancellation. No automatic retry or renewal is offered.
5. A retained signed receipt does **not** mean catalog registration. Review
   the exact receipt digest and separately authorize import. This verifies
   the source, staging, final bytes and completed journal again, then imports
   the authenticated receipt through the fixed trusted Manager Docker-admin
   channel and the exact live catalog CAS while those physical read handles
   remain held. The ordinary HTTP completion route refuses all new
   registrations, even when provided a valid signed publication; only an
   already accepted exact historical receipt can be read back there. New
   registration retains the exact canonical local readback attestation and
   native-start binding in the same immutable catalog transaction. Only
   the actual registered distinct asset/copy identifiers are reported as
   completed. If you decline registration or close the wizard after the signed
   receipt was retained, the separate local `promotion-import-wizard` can
   choose that exact evidence folder and explicitly review/import the receipt
   before approval expiry, with the same exact active review access generation
   and start marker. After expiry it can explicitly revalidate an actual
   previously completed catalog registration only; it cannot authorize a fresh
   registration or renew a plan. It cannot publish another copy or regenerate a
   key. If the key is lost before a signed receipt exists, the old plan is
   not resumable. Stale, partial, missing or uncertain evidence requires
   separate review, not a retry.
6. If the browser approved the plan but publication was never admitted,
   `promotion-cancel-wizard` can choose the exact retained evidence folder and
   request a separately confirmed, local administrator cancellation. This
   requires the exact approved revision-1 lease, no native start marker, the
   bound physical directories, fully verified original and staging bytes,
   absent final/partial names and empty journal/receipt directories. Only the
   authenticated durable `cancelled-before-start` disposition releases that
   reservation; it is permanent, retains local cancellation evidence and does
   not delete anything. An expired or revoked review can be disposed of this
   way if it meets all these conditions, but cannot be restarted or renewed.
   A merely provisioned, never-approved plan has no approved lease to cancel
   and refuses without mutation. Resolve genuinely untouched pending leases
   before maintenance; a started or uncertain operation stays held for separate
   explicit reconciliation, and maintenance is blocked until safely resolved.

Windows Manager and the installed Docker catalog retain their exact UTC
readback timestamps. Only the authenticated ordinary promotion cross-host
readback ordering comparison can accommodate up to one second of clock skew.
Same-host chronology, the five-minute fresh-observation maximum, the exact
active authorization and all absolute approval expiries remain strict.
The Manager also checks elapsed monotonic time against its wall clock across
pinned physical readback and the trusted administrative response. Clock
discontinuity, expiry, or an uncertain response is a refusal requiring
review, never an automatic retry or a changed receipt timestamp.

No local path, private key, filesystem permission, generic copy operation or
publication/import action is handed to the ordinary browser. The destination
root is bound to the independently selected canonical local path and exact
mapping; physically overlapping source, staging, installed/history/tools and
scratch roots, recreated physical directories and duplicate physical
destinations under different logical root identifiers refuse. The local Manager
and independent native publisher verify the pinned physical identities,
collision, hashes and no-overwrite before writing. A catalog
registration is not archive eligibility.

The exact [PR 39](https://github.com/sola-palantir/Library/pull/39) generated installed Windows/Docker native gates passed contained history capture, actual publication and independent registration, no-start cancellation, refusal cases and schema-7 backup/restore. [PR 40](https://github.com/sola-palantir/Library/pull/40) additionally passed the actual rendered ordinary browser workflow with generated GPU CQ24 registration and CPU RF20 no-start cancellation, with explicit local consent and unchanged source, staging and historical evidence. Both populated catalog backup/offline restores passed. Linux structural tests and builds alone do not qualify Windows filesystem or operator behavior, and invented-media qualification does not establish personal media readiness. Real source and playback evidence, separate permission for the first live copy and a reviewed deployment remain required.
