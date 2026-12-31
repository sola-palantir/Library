import type { Inspection } from "./mediaPolicy";

export const gpuQualities = [24, 25, 26] as const;
export type GpuQuality = (typeof gpuQualities)[number];
export const defaultGpuQuality: GpuQuality = 24;
export type EncodingMethod = "gpu-fast" | "cpu-archive";

export function encodingPreview(
  inspection: Inspection | null,
  method: EncodingMethod,
  cq: GpuQuality = defaultGpuQuality,
) {
  if (!gpuQualities.includes(cq)) throw new Error("Unreviewed GPU CQ value.");
  // This is a routing preview, not an execution authorization. The existing
  // bounded stream probe cannot demonstrate absence of frame-level metadata.
  const videos = inspection?.tracks.filter((t) => t.type === "video") ?? [];
  const evidence = JSON.stringify([
    ...videos.map((v) => v.details),
    inspection?.raw.frames ?? [],
    inspection?.raw.packets ?? [],
  ]);
  const dolbyVision = /\bdovi\b|dolby[ _-]?vision/i.test(evidence)
    ? "detected"
    : "unknown";
  const hdr10Plus =
    /hdr10[+]|hdr10plus|hdr10[ _-]?plus|smpte[ _-]?2094[ _-]?40/i.test(evidence)
      ? "detected"
      : "unknown";
  const hdr =
    /smpte2084|arib-std-b67|bt2020|mastering display|content light|\bhdr\b/i.test(
      evidence,
    );
  const dynamic = dolbyVision === "detected" || hdr10Plus === "detected";
  const video = videos.length === 1 ? videos[0] : undefined;
  const d = video?.details;
  const sdrColors = ["bt709", "smpte170m", "bt470bg"];
  const dimension = (value: unknown, max: number) =>
    typeof value === "number" &&
    Number.isInteger(value) &&
    value >= 16 &&
    value <= max &&
    value % 2 === 0;
  const sdrCandidate =
    !dynamic &&
    !hdr &&
    !!d &&
    !!inspection &&
    inspection.format.split(",").includes("matroska") &&
    video?.codec === "h264" &&
    d.pix_fmt === "yuv420p" &&
    d.color_range === "tv" &&
    d.field_order === "progressive" &&
    [d.color_primaries, d.color_space, d.color_transfer].every(
      (v) => typeof v === "string" && sdrColors.includes(v),
    ) &&
    dimension(d.width, 1920) &&
    dimension(d.height, 1080) &&
    inspection.tracks.every((t) =>
      ["video", "audio", "subtitle"].includes(t.type),
    ) &&
    inspection.duration !== null &&
    inspection.duration > 0 &&
    inspection.duration <= 21600 &&
    inspection.bytes !== null &&
    inspection.bytes > 0 &&
    inspection.bytes <= 100 * 1024 ** 3 &&
    !video?.flags.includes("attached_pic") &&
    !/Display Matrix|Stereo 3D/i.test(evidence);
  let status: string;
  let recommendation: string;
  if (dynamic || hdr) {
    status =
      method === "gpu-fast"
        ? "GPU blocked — HDR preservation"
        : "CPU blocked — HDR qualification required";
    recommendation =
      "CPU Archive recommended for preservation review. Current GPU testing lost Dolby Vision and HDR10+; native HDR execution is not qualified.";
  } else if (!sdrCandidate) {
    status = "Blocked — unknown or unqualified source";
    recommendation =
      "Preserve source; review metadata and source format. CPU is the safer evaluation path, not automatic permission to encode.";
  } else {
    status = "SDR candidate — preflight required";
    recommendation =
      "Dynamic metadata absence is not verified. Full-title frame and packet evidence, exact approval and encoder qualification are required before encoding.";
  }
  return {
    dolbyVision,
    hdr10Plus,
    status,
    recommendation,
    profile:
      method === "gpu-fast"
        ? `GPU Fast · NVENC HEVC · p7 / HQ / VBR CQ${cq}`
        : "CPU Archive · x265 · RF20 / slow",
    executable: false as const,
  };
}
