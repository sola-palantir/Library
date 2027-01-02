import { useCallback, useEffect, useRef, useState } from "react";
import type { Row } from "./types";
import { bytes } from "./types";
import { localTime } from "./time";
import {
  parseCandidatePromotion,
  canApprovePromotion,
  promotionApprovalRequest,
  promotionApprovalActive,
  promotionStatus,
  samePromotionPlan,
  type CandidatePromotion,
} from "./candidatePromotion";

export function CandidatePromotionReview({ row }: { row: Row }) {
  const [view, setView] = useState<CandidatePromotion | null>(null);
  const [online, setOnline] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const alive = useRef(false);
  const observationSequence = useRef(0);
  // MediaReview mounts this card with a key bound to the entire selected row.
  // Preserve that exact row across ordinary catalog polling object identities.
  const pinnedRow = useRef(row).current;
  const current = useRef<CandidatePromotion | null>(null);
  const attempted = useRef(new Set<string>());
  const pending = useRef(false);
  const base = "/api/media/candidate-promotion/" + pinnedRow.copy.id;
  const refresh = useCallback(async (): Promise<CandidatePromotion | null> => {
    const observation = ++observationSequence.current;
    const live = () =>
      alive.current && observationSequence.current === observation;
    try {
      const response = await fetch(base, {
        cache: "no-store",
        credentials: "same-origin",
        signal: AbortSignal.timeout(15000),
        headers: { Accept: "application/json" },
      });
      if (!live()) return null;
      if (response.status === 404) {
        current.current = null;
        setView(null);
        setOnline(false);
        setError("");
        return null;
      }
      if (!response.ok) throw new Error("Promotion unavailable");
      const next = parseCandidatePromotion(await response.json(), pinnedRow);
      if (!live()) return null;
      current.current = next;
      setView(next);
      setOnline(true);
      return next;
    } catch {
      if (live()) {
        setOnline(false);
        if (current.current)
          setError(
            "Promotion state unavailable. Showing historical evidence only; approval disabled.",
          );
      }
      return null;
    }
  }, [base, pinnedRow]);
  useEffect(() => {
    alive.current = true;
    void refresh();
    const timer = setInterval(() => {
      if (!pending.current && current.current) void refresh();
    }, 3000);
    return () => {
      alive.current = false;
      observationSequence.current++;
      clearInterval(timer);
    };
  }, [refresh]);

  async function approve(clicked: CandidatePromotion) {
    if (
      pending.current ||
      !online ||
      !canApprovePromotion(clicked, attempted.current.has(clicked.planSha256))
    )
      return;
    pending.current = true;
    setBusy(true);
    setError("");
    try {
      // Re-read the server-provisioned plan before any approval; guard exact
      // plan identity and revision, never approve a silent replacement.
      const latest = await refresh();
      if (!alive.current) return;
      if (
        !latest ||
        !samePromotionPlan(clicked, latest) ||
        latest.revision !== clicked.revision ||
        !canApprovePromotion(latest, attempted.current.has(latest.planSha256))
      ) {
        setError(
          "The exact promotion plan changed or expired. Review current state; no approval was sent.",
        );
        return;
      }
      attempted.current.add(clicked.planSha256);
      try {
        const response = await fetch(base + "/approve", {
          method: "POST",
          cache: "no-store",
          credentials: "same-origin",
          headers: {
            "Content-Type": "application/json",
            Accept: "application/json",
          },
          body: JSON.stringify(promotionApprovalRequest(clicked)),
          signal: AbortSignal.timeout(15000),
        });
        if (!alive.current) return;
        if (!response.ok) {
          setError(
            "Promotion approval refused. Refreshing disposition; no automatic retry.",
          );
        } else {
          const next = parseCandidatePromotion(
            await response.json(),
            pinnedRow,
          );
          if (
            !samePromotionPlan(clicked, next) ||
            !["approved", "completed"].includes(next.status) ||
            next.revision <= clicked.revision
          )
            throw new Error("Unconfirmed approval response");
          if (!alive.current) return;
          current.current = next;
          setView(next);
          setOnline(true);
        }
      } catch {
        if (alive.current)
          setError(
            "Promotion approval outcome unknown. Refreshing disposition; no automatic retry.",
          );
      }
      await refresh();
    } finally {
      pending.current = false;
      if (alive.current) setBusy(false);
    }
  }

  // No provisioned exact server plan means there is nothing for this browser
  // to approve. No arbitrary destination, receipt, public key or path input.
  if (!view) return null;
  const approveAllowed =
    online && canApprovePromotion(view, attempted.current.has(view.planSha256));
  return (
    <section className="media-card" data-testid="candidate-promotion-review">
      <h2>Separate candidate promotion review</h2>
      <p className="media-evidence">
        Server-provisioned exact plan bound to independently witnessed candidate
        receipt. Preserve the original source and staged candidate. No
        replacement, archive or Plex action.
      </p>
      <h3 data-testid="promotion-status">{promotionStatus(view)}</h3>
      <dl className="media-facts">
        <dt>Source</dt>
        <dd>
          {view.sourceName} · asset {view.sourceAssetId} / copy{" "}
          {view.sourceCopyId}
        </dd>
        <dt>Promotion ID</dt>
        <dd>
          <code>{view.promotionId}</code>
        </dd>
        <dt>Staged candidate</dt>
        <dd>
          {view.staged.relativePath} · {bytes(view.staged.bytes)}
        </dd>
        <dt>Staged SHA-256</dt>
        <dd>
          <code>{view.staged.sha256}</code>
        </dd>
        <dt>Candidate receipt SHA-256</dt>
        <dd>
          <code>{view.candidateReceiptSha256}</code>
        </dd>
        <dt>Catalog selection SHA-256</dt>
        <dd>
          <code>{view.selectionSha256}</code>
        </dd>
        <dt>Distinct destination (library root)</dt>
        <dd>
          {view.destination.rootId} / {view.destination.relativePath}
        </dd>
        <dt>Exact promotion plan SHA-256</dt>
        <dd>
          <code>{view.planSha256}</code>
        </dd>
        <dt>Approval window</dt>
        <dd>
          {localTime(view.issuedUtc)} – {localTime(view.expiresUtc)}
        </dd>
        <dt>Revision</dt>
        <dd>{view.revision}</dd>
      </dl>
      <p>
        Native publication must use this exact independently approved
        staging-copy plan and byte-verify a new destination without overwrite.
        The catalog registers only after accepting the independently
        authenticated signed native publication receipt. Approval alone neither
        runs the publisher nor registers a copy.
      </p>
      {!promotionApprovalActive(view) && view.status !== "completed" && (
        <p className="muted">
          Approval window not active. No automatic renewal.
        </p>
      )}
      {view.nativeAdmissionState === "started" &&
        view.status !== "completed" && (
          <p data-testid="promotion-native-started">
            A durable native start was recorded. The output is not confirmed;
            retain all evidence for review. No retry or no-start cancellation is
            allowed.
          </p>
        )}
      {view.status === "cancelled-before-start" && (
        <p data-testid="promotion-cancelled-before-start">
          The exact local no-start review released the source lease. This spent
          plan cannot publish or register another copy. Original and staging
          remain retained.
        </p>
      )}
      {view.status === "approved" && (
        <p data-testid="promotion-pending">
          Awaiting verified native publication and signed receipt; catalog
          registration is not confirmed. Return to the foreground local Manager
          promotion wizard for separate publication and signed receipt import
          confirmations. This page cannot start the publisher or attest to
          completion.
        </p>
      )}
      {(view.status === "approved" ||
        view.status === "expired" ||
        view.status === "review-required") &&
        view.revision === 1 &&
        view.nativeAdmissionState == null &&
        view.reviewAccessRequestSha256 && (
          <p data-testid="promotion-no-start-review">
            If no native publication started, independently review release of
            the exact source lease using the local Manager{" "}
            <code>promotion-cancel-wizard</code> before backup, update or stop.
            No browser cancellation or automatic retry.
          </p>
        )}
      {view.status === "review-required" && (
        <p>
          Retain original and staged files. Operator review required; no
          automatic retry or success assertion.
        </p>
      )}
      {view.status === "completed" && (
        <section data-testid="promotion-completed">
          <h4>New library copy registered</h4>
          <p>
            Catalog reports accepted signed publication and distinct registered
            asset / copy IDs. This is historical catalog evidence, not a fresh
            byte inspection or archive authority.
          </p>
          <dl className="media-facts">
            <dt>Output asset ID</dt>
            <dd>{view.outputAssetId}</dd>
            <dt>Output copy ID</dt>
            <dd>{view.outputCopyId}</dd>
          </dl>
        </section>
      )}
      {error && (
        <p className="media-error" role="alert">
          {error}
        </p>
      )}
      {!online && (
        <p className="muted">
          Controller not connected; no current approval authority.
        </p>
      )}
      <div className="media-controls">
        {approveAllowed && (
          <button
            className="primary"
            disabled={busy}
            onClick={() => void approve(view)}
          >
            Approve this exact promotion plan
          </button>
        )}
        <button disabled={busy} onClick={() => void refresh()}>
          Refresh promotion status
        </button>
      </div>
      {view.status === "review" && attempted.current.has(view.planSha256) && (
        <p>
          No automatic retry of the exact approval. Review current disposition.
        </p>
      )}
    </section>
  );
}
