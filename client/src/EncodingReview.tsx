import { useState } from "react";
import { api } from "./types";
import type { Row } from "./types";
import { inspectProbe, parseMediaJson } from "./mediaPolicy";
import type { Inspection } from "./mediaPolicy";
import {
  defaultGpuQuality,
  encodingPreview,
  gpuQualities,
  type EncodingMethod,
  type GpuQuality,
} from "./encodingPreview";

type Evidence = {
  label: string;
  inspection: Inspection | null;
  error?: string;
};

export function EncodingReview({
  inspection,
  origin,
  eligible,
}: {
  inspection: Inspection | null;
  origin: string;
  eligible: Row[];
}) {
  const [method, setMethod] = useState<EncodingMethod>("gpu-fast");
  const [cq, setCq] = useState<GpuQuality>(defaultGpuQuality);
  const [selected, setSelected] = useState<string[]>([]);
  const [batch, setBatch] = useState<Evidence[]>([]);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");

  async function scanBatch() {
    const selectedRows = eligible.filter((r) =>
      selected.includes(String(r.copy.id)),
    );
    if (
      !selectedRows.length ||
      selectedRows.length !== selected.length ||
      selectedRows.length > 20
    )
      return;
    setBusy(true);
    setBatch([]);
    setError("");
    try {
      for (const r of selectedRows) {
        const label = r.copy.relativePath;
        try {
          const native = r.copy.rootId.startsWith("review-");
          const result = await api<{ probe: unknown }>(
            native
              ? `/review-scan/copies/${r.copy.id}`
              : `/media/inspect/${r.copy.id}`,
            native ? undefined : {},
          );
          setBatch((prior) => [
            ...prior,
            { label, inspection: inspectProbe(result.probe) },
          ]);
        } catch (e) {
          setBatch((prior) => [
            ...prior,
            { label, inspection: null, error: (e as Error).message },
          ]);
        }
      }
    } finally {
      setBusy(false);
    }
  }
  async function importBatch(files: File[]) {
    setError("");
    if (!files.length || files.length > 20) {
      setError("Choose 1–20 probe JSON files.");
      return;
    }
    setBatch([]);
    setBusy(true);
    try {
      for (const file of files) {
        try {
          if (file.size > 4 * 1024 * 1024)
            throw new Error("Probe exceeds 4 MiB.");
          const parsed = inspectProbe(parseMediaJson(await file.text()));
          setBatch((prior) => [
            ...prior,
            { label: file.name + " (unverified import)", inspection: parsed },
          ]);
        } catch (e) {
          setBatch((prior) => [
            ...prior,
            { label: file.name, inspection: null, error: (e as Error).message },
          ]);
        }
      }
    } finally {
      setBusy(false);
    }
  }
  const sources = [
    ...(inspection ? [{ label: origin, inspection }] : []),
    ...batch,
  ];
  return (
    <section className="media-card">
      <h2>Encoding method preview</h2>
      <p>
        Choose a proposed method. This is a read-only routing preview, not a
        processing job. GPU CQ24 is the default from SDR sample comparisons;
        CQ25 and CQ26 trade quality for size. GPU and native HDR full-title
        execution require qualification.
      </p>
      <div className="media-controls">
        <label>
          Proposed encoding method
          <select
            value={method}
            onChange={(e) => setMethod(e.target.value as EncodingMethod)}
          >
            <option value="gpu-fast">GPU Fast · NVENC</option>
            <option value="cpu-archive">CPU Archive · x265 RF20</option>
          </select>
        </label>
        <label>
          GPU constant quality
          <select
            disabled={method !== "gpu-fast"}
            value={cq}
            onChange={(e) => setCq(Number(e.target.value) as GpuQuality)}
          >
            {gpuQualities.map((q) => (
              <option key={q} value={q}>
                CQ{q}
                {q === defaultGpuQuality ? " (default)" : ""}
              </option>
            ))}
          </select>
        </label>
      </div>
      <div className="media-controls">
        <label>
          Batch catalog files (Ctrl/Shift to select, up to 20)
          <select
            multiple
            size={4}
            disabled={busy}
            value={selected}
            onChange={(e) => {
              setSelected(Array.from(e.target.selectedOptions, (o) => o.value));
              setBatch([]);
            }}
          >
            {eligible.map((r) => (
              <option key={r.copy.id} value={r.copy.id}>
                {r.copy.relativePath}
              </option>
            ))}
          </select>
        </label>
        <button
          disabled={busy || !selected.length || selected.length > 20}
          onClick={() => void scanBatch()}
        >
          Inspect selected files read-only
        </button>
        <label>
          Import batch probe JSON
          <input
            multiple
            type="file"
            accept=".json,application/json"
            disabled={busy}
            onChange={(e) => {
              const files = Array.from(e.target.files ?? []);
              setSelected([]);
              void importBatch(files);
              e.target.value = "";
            }}
          />
        </label>
        <button
          disabled={busy || !batch.length}
          onClick={() => {
            setBatch([]);
            setSelected([]);
          }}
        >
          Clear batch
        </button>
      </div>
      {busy && <p role="status">Inspecting selected sources…</p>}
      {error && <p role="alert">{error}</p>}
      <p>
        Unknown means the available probe cannot prove absence; it is never
        interpreted as absent. No file is silently switched to CPU or stripped
        of HDR metadata.
      </p>
      {!sources.length ? (
        <p>
          Inspect a source or import a batch to see per-file recommendations.
        </p>
      ) : (
        <div className="media-table-wrap">
          <table>
            <thead>
              <tr>
                <th>Source evidence</th>
                <th>Dolby Vision</th>
                <th>HDR10+</th>
                <th>Proposed method / gate</th>
              </tr>
            </thead>
            <tbody>
              {sources.map((source, i) => {
                const preview = encodingPreview(source.inspection, method, cq);
                return (
                  <tr key={i}>
                    <td>
                      {source.label}
                      {"error" in source && <p role="alert">{source.error}</p>}
                    </td>
                    <td>{preview.dolbyVision}</td>
                    <td>{preview.hdr10Plus}</td>
                    <td>
                      {preview.profile}
                      <br />
                      <strong>{preview.status}</strong>
                      <br />
                      {preview.recommendation}
                    </td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        </div>
      )}
    </section>
  );
}
