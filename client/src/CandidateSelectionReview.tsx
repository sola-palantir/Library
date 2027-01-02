import { useState, useRef, useEffect } from "react";
import type { Row } from "./types";
import type { TrackReview } from "./mediaPolicy";
import { api } from "./types";
import {
  candidateCpuProfile,
  candidateGpuProfile,
  parseSelectionResponse,
  selectionRequest,
  type NativeSelectionEvidence,
  type SelectionProfile,
  type SelectionResponse,
} from "./candidateSelection";

export function CandidateSelectionReview({
  row,
  evidence,
  review,
  originals,
}: {
  row: Row;
  evidence: NativeSelectionEvidence;
  review: TrackReview | null;
  originals: string;
}) {
  const [profile, setProfile] = useState<SelectionProfile>(candidateGpuProfile);
  const [complete, setComplete] = useState(false);
  const [draft, setDraft] = useState<SelectionResponse | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const generation = useRef(0);
  useEffect(
    () => () => {
      generation.current++;
    },
    [],
  );
  const request = selectionRequest(
    row,
    evidence,
    review,
    originals,
    profile,
    complete,
  );
  const invalidate = () => {
    generation.current++;
    setDraft(null);
    setError("");
    setBusy(false);
  };
  async function prepare() {
    if (!request || busy) return;
    const epoch = ++generation.current;
    setBusy(true);
    setDraft(null);
    setError("");
    try {
      const raw = await api<unknown>("/media/candidate-selection", request);
      const value = await parseSelectionResponse(raw, request, row, evidence);
      if (generation.current === epoch) setDraft(value);
    } catch (e) {
      if (generation.current === epoch) setError((e as Error).message);
    } finally {
      if (generation.current === epoch) setBusy(false);
    }
  }
  async function download() {
    if (
      !draft ||
      !request ||
      busy ||
      draft.selection.eligibility !== "whole-title-proof-required"
    )
      return;
    const exact = draft;
    const epoch = ++generation.current;
    setBusy(true);
    setError("");
    try {
      // The prepared intent can grow stale even while this page remains open.
      // Revalidate the exact canonical bytes immediately before any download.
      const raw = await api<unknown>("/media/candidate-selection/verify", {
        selectionJson: exact.selectionJson,
        selectionSha256: exact.selectionSha256,
      });
      const verified = await parseSelectionResponse(
        raw,
        request,
        row,
        evidence,
      );
      if (
        verified.selection.eligibility !== "whole-title-proof-required" ||
        verified.selectionJson !== exact.selectionJson ||
        verified.selectionSha256 !== exact.selectionSha256
      )
        throw new Error(
          "Catalog source selection changed; inspect and review a new exact selection.",
        );
      if (generation.current !== epoch) return;
      const href = URL.createObjectURL(
        new Blob([verified.selectionJson], { type: "application/json" }),
      );
      const anchor = document.createElement("a");
      anchor.href = href;
      anchor.download =
        "library-candidate-selection-" + verified.selectionSha256 + ".json";
      anchor.click();
      setTimeout(() => URL.revokeObjectURL(href), 0);
    } catch (e) {
      if (generation.current !== epoch) return;
      setDraft(null);
      setComplete(false);
      setError(
        "Selection export refused: " +
          (e as Error).message +
          " Review and prepare a new exact selection.",
      );
    } finally {
      if (generation.current === epoch) setBusy(false);
    }
  }
  return (
    <section className="media-card" data-testid="candidate-selection-review">
      <h2>Full-title candidate selection</h2>
      <p>
        Prepare a source-bound review for a separate native whole-title proof
        and independent local administrator approval. This is not an encoding
        job, executable command or archive permission. The observed file is not
        content-verified.
      </p>
      <dl className="media-facts">
        <dt>Selected catalog file</dt>
        <dd>{row.copy.relativePath}</dd>
        <dt>Asset / copy ID</dt>
        <dd>
          {row.asset.id} / {row.copy.id}
        </dd>
        <dt>Completed native scan</dt>
        <dd>{evidence.scanId}</dd>
      </dl>
      {!evidence.candidateSelectionAvailable && (
        <p role="status">
          Connect the exact authorized native review root and refresh the scan
          observation before preparing a selection.
        </p>
      )}
      <div className="media-controls">
        <label>
          Full-title profile
          <select
            value={profile}
            disabled={busy}
            onChange={(e) => {
              invalidate();
              setProfile(e.target.value as SelectionProfile);
              setComplete(false);
            }}
          >
            <option value={candidateGpuProfile}>
              GPU Fast · NVENC P7/HQ CQ24
            </option>
            <option value={candidateCpuProfile}>CPU Archive · x265 RF20</option>
          </select>
        </label>
        <label>
          <input
            type="checkbox"
            checked={complete}
            disabled={busy || !evidence.candidateSelectionAvailable}
            onChange={(e) => {
              invalidate();
              setComplete(e.target.checked);
            }}
          />{" "}
          I confirm the observed source is complete and the reviewed track
          selection above is intentional.
        </label>
        <button disabled={!request || busy} onClick={() => void prepare()}>
          {busy ? "Preparing selection…" : "Prepare full-title selection"}
        </button>
      </div>
      <p>
        Only RF20 and CQ24 may be selected here. Imported presets, CQ25/26 and
        HDR routing previews do not grant execution.
      </p>
      {!request && !complete && (
        <p className="muted">
          Confirm source completeness and original language/track review to
          continue.
        </p>
      )}
      {complete && !request && (
        <p role="status">
          Review every flagged track and confirm the original language first.
        </p>
      )}
      {error && (
        <p className="media-error" role="alert">
          {error}
        </p>
      )}
      {draft && (
        <div data-testid="candidate-selection-result">
          <h3>
            {draft.selection.eligibility === "blocked"
              ? "Selection blocked"
              : "Whole-title proof required"}
          </h3>
          <p>
            Selection SHA-256: <code>{draft.selectionSha256}</code>
          </p>
          <p>
            Exact catalog observation ticks:{" "}
            <code>{draft.selection.observation.ticks}</code>
          </p>
          {draft.selection.blockers.length > 0 && (
            <ul>
              {draft.selection.blockers.map((b, i) => (
                <li key={i}>{b}</li>
              ))}
            </ul>
          )}
          <p>
            Native proof, source SHA-256, independent administrator approval and
            isolated staging plan are still required. No automatic approval or
            start.
          </p>
          {draft.selection.eligibility === "whole-title-proof-required" && (
            <>
              <button disabled={busy} onClick={() => void download()}>
                Download exact selection JSON
              </button>
              <p className="muted">
                Next: the administrator reviews the exact selection digest and
                performs read-only native proof with the installed Companion.
                See the{" "}
                <a href="https://github.com/sola-palantir/Library/blob/main/docs/native-candidate-managed-app.md#catalog-selection-handoff-p0-strict-candidate-preparation">
                  catalog selection handoff guide
                </a>
                .
              </p>
            </>
          )}
        </div>
      )}
    </section>
  );
}
