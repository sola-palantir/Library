import { useCallback, useEffect, useState } from "react";
import { Copy, RefreshCw, ShieldCheck } from "lucide-react";
import { bytes } from "./types";

type Channel = "preview" | "stable";
interface Asset {
  name: string;
  size: number;
  sha256: string;
}
interface OnlineRelease {
  version: string;
  tag: string;
  notes: string;
  publishedAt: string | null;
  immutable: boolean;
  archive: Asset | null;
  checksum: Asset | null;
  manifestChecksum: Asset | null;
  canInstall: boolean;
  blockReason: string | null;
  url: string;
}
interface ReleaseCheck {
  currentVersion: string;
  channel: Channel;
  available: OnlineRelease | null;
  message: string | null;
}
const channelKey = "library-update-channel";
function getChannel(): Channel {
  try {
    return localStorage.getItem(channelKey) === "stable" ? "stable" : "preview";
  } catch {
    return "preview";
  }
}
export function useUpdates() {
  const [channel, setChannel] = useState<Channel>(getChannel);
  const [version, setVersion] = useState<ReleaseCheck | null>(null);
  const [pending, setPending] = useState(true);
  const [error, setError] = useState("");
  const [revision, setRevision] = useState(0);

  const check = useCallback(() => setRevision((n) => n + 1), []);
  const select = (value: Channel) => {
    setChannel(value);
    try {
      localStorage.setItem(channelKey, value);
    } catch {
      // The channel is still usable for this session if storage is unavailable.
    }
  };
  useEffect(() => {
    let cancelled = false;
    let current: AbortController | undefined;
    const refresh = async () => {
      current?.abort();
      const controller = new AbortController();
      current = controller;
      setPending(true);
      setError("");
      try {
        const response = await fetch(`/api/updates?channel=${channel}`, {
          cache: "no-store",
          signal: AbortSignal.any([
            controller.signal,
            AbortSignal.timeout(35000),
          ]),
        });
        if (!response.ok) throw new Error("Release check unavailable.");
        const result = (await response.json()) as ReleaseCheck;
        if (!cancelled && !controller.signal.aborted) setVersion(result);
      } catch {
        if (!cancelled && !controller.signal.aborted) {
          setVersion(null);
          setError("Unable to verify update status. Check again later.");
        }
      } finally {
        if (!cancelled && !controller.signal.aborted) setPending(false);
      }
    };
    setVersion(null);
    void refresh();
    const timer = window.setInterval(() => {
      if (document.visibilityState === "visible") void refresh();
    }, 3600000);
    return () => {
      cancelled = true;
      current?.abort();
      window.clearInterval(timer);
    };
  }, [channel, revision]);

  return {
    channel,
    select,
    version: version?.channel === channel ? version : null,
    pending,
    error,
    check,
  };
}
export type UpdateState = ReturnType<typeof useUpdates>;

export function SoftwareUpdates({ updates }: { updates: UpdateState }) {
  const { channel, select, version, pending, error, check } = updates;
  const release = version?.available;
  const digest = release?.archive?.sha256;
  const approvedKey =
    release?.canInstall && digest ? `${release.version}:${digest}` : "";
  const [approved, setApproved] = useState("");
  const [copied, setCopied] = useState("");
  const command =
    approvedKey &&
    channel === "preview" &&
    /^\d+\.\d+\.\d+-preview\.\d+$/.test(release?.version ?? "") &&
    /^[a-f0-9]{64}$/.test(digest ?? "")
      ? `& $manager update-from-github $install preview ${release!.version} ${digest}`
      : "";
  useEffect(() => {
    setApproved("");
    setCopied("");
  }, [approvedKey, channel, pending]);

  return (
    <section
      className="settings-card software-updates"
      aria-label="Software updates"
    >
      <h2>
        <RefreshCw size={19} /> Software updates
      </h2>
      <p>
        Library automatically checks its official GitHub repository when the app
        opens and while it is active. Updates are never installed automatically.
      </p>
      <dl className="updates-version">
        <dt>Installed version</dt>
        <dd>
          {version?.currentVersion ?? (pending ? "Checking…" : "Unavailable")}
        </dd>
        <dt>Update channel</dt>
        <dd>
          <select
            aria-label="Update channel"
            value={channel}
            onChange={(e) => select(e.target.value as Channel)}
          >
            <option value="preview">Preview</option>
            <option value="stable">Stable (information only)</option>
          </select>
        </dd>
      </dl>
      <div className="backup-actions">
        <button disabled={pending} onClick={check}>
          <RefreshCw size={14} /> {pending ? "Checking…" : "Check for updates"}
        </button>
        <a
          className="button"
          href="https://github.com/sola-palantir/Library/releases"
          target="_blank"
          rel="noopener noreferrer"
        >
          GitHub releases
        </a>
      </div>
      <p role="status" className="updates-status">
        {error ||
          (pending ? "Checking official release metadata…" : version?.message)}
      </p>
      {release && (
        <div className="root-card update-release">
          <h3>{release.version} available</h3>
          <p>
            {release.immutable
              ? "Immutable GitHub release"
              : "Mutable/unverified release"}{" "}
            {release.archive ? `· ${bytes(release.archive.size)} ZIP` : ""}
          </p>
          {release.notes && <pre className="update-notes">{release.notes}</pre>}
          <a href={release.url} target="_blank" rel="noopener noreferrer">
            View official release notes
          </a>
          {command ? (
            <>
              <p>
                <ShieldCheck size={14} /> Library Manager verifies the exact
                archive and checksum, waits for active work, backs up your
                catalog, verifies the candidate, and activates only after
                successful checks. If interrupted, it retains recovery evidence.
              </p>
              <p>
                On the Windows host, set <code>$manager</code> to the trusted
                installed Library Manager executable and <code>$install</code>{" "}
                to your existing managed installation. The browser cannot change
                your host or start Docker. Run the command in PowerShell only
                after approving this specific build.
              </p>
              <label className="update-approval">
                <input
                  type="checkbox"
                  checked={approved === approvedKey}
                  onChange={(e) =>
                    setApproved(e.target.checked ? approvedKey : "")
                  }
                />
                I have reviewed this release and approve the exact update.
              </label>
              {approved === approvedKey && (
                <>
                  <pre className="update-command">{command}</pre>
                  <button
                    className="primary"
                    onClick={async () => {
                      try {
                        await navigator.clipboard.writeText(command);
                        setCopied("Command copied. Run it locally to begin.");
                      } catch {
                        setCopied(
                          "Select and copy the displayed command manually.",
                        );
                      }
                    }}
                  >
                    <Copy size={14} /> Copy approved update command
                  </button>
                  <p role="status">{copied}</p>
                </>
              )}
            </>
          ) : (
            <p role="status">
              {release.blockReason ?? "Installation blocked."}
            </p>
          )}
        </div>
      )}
      <p>
        Stable releases are not qualified for installation yet. Development
        builds are distributed as CI artifacts, not automatic updates. Older
        Managers need a one-time verified offline update before this command is
        supported. Release checks transmit no catalog or media information.
      </p>
    </section>
  );
}
