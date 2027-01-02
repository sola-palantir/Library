# Managed maintenance with unresolved promotion reservations

A promotion can leave a durable source reservation that is not an ordinary
drainable job. Do not stop the ordinary catalog or enter maintenance just to
clear this reservation. The exact local cancellation wizard needs the ordinary
catalog in Ready, unpaused state, and cancellation is only available before
native start admission. A started or uncertain publication remains retained
for manual review; maintenance cannot make it safe or release its source.

The schema-7 ordinary readiness response includes the nonnegative
`unresolvedPromotions` count. This is separate from `activeJobs`. It counts
nonterminal promotion ledger rows, including a missing or uncertain lease,
and any retained lease owned by a promotion job. An immutable, exact
cancelled-before-start admission with no remaining promotion-owned lease is
terminal, as is an exact completed promotion with no remaining lease.
Matching SQL identifiers alone never establish a terminal promotion. The
same validator checks exact canonical approval plan and previously accepted
candidate receipt, native admission request/receipt/digests and audit,
publication signature and historical readback when ordinary, accepted
asset/copy and immutable derived lineage. Orphaned/duplicate audit or
marker evidence refuses. Schema-seven guard checks compare exact known
fresh/migrated table/index/trigger SQL definitions, not only object names;
replaced or missing guards are never repaired automatically. Privileged
simultaneous fabrication or rollback of all independent evidence is not
proved safe. Ordinary jobs remain drainable under the existing pause
protocol.

Apply, Backup, Stop and Start require an independently verified current
catalog with zero unresolved promotions before changing the managed update
journal, primary container, target volumes, or pause marker. Apply and Backup
also request the race-checked quiesce before recording Prepared or creating
the new release/volume; if an already admitted promotion wins that race, the
request fails without entering maintenance. Quiesce serializes the promotion
count and marker with the SQLite writer transaction; promotion approval and
native admission independently recheck that marker at their commit boundary.
If the process is interrupted after successful quiesce but before the new
journal entry, the previous Ready release remains retained and paused; use
the exact managed Start/recover path after inspection, not deletion of a
promotion lease or marker.

For Start when the verified owned catalog is stopped, the Manager requires
no other running volume user and runs a fixed isolated read-only catalog
inspection using the exact retained image and read-only volume mount.
The inspection allows only a closed standalone catalog with matching schema,
integrity and foreign-key checks, no linked entries or WAL/journal sidecars.
It returns the same unresolved count and the exact standalone catalog SHA-256
and byte length, without changing catalog or media bytes.
A missing or malformed count from a schema-7 release (including a prior
schema-7 release that does not implement this check) is a refusal requiring
review, never interpreted as zero. The fallback for count-not-present applies
only to independently verified older schema (<7) releases, which predate the
promotion ledger. There is no downgrade or automatic repair.

Snapshots independently refuse unresolved promotions, including a missing
lease with no exact cancellation. Protected authority files and promotion
history are never edited by maintenance preflight. No cleanup, native job
retry, or archive activation is authorized by these checks.
