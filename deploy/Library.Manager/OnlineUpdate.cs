using System.IO.Compression;
using System.Text;
using Library.Companion;
using Library.Execution;

namespace Library.Manager;

// No HTTP route can invoke this host-side operation. The operator runs the exact
// version/digest command after reviewing the Settings screen or check-updates.
public static class OnlineUpdate
{
    public const long ExtractLimit = 20L * 1024 * 1024 * 1024;

    public static async Task Apply(StateStore store, IRuntime runtime, GitHubReleases releases, string channel, string version, string archiveDigest, CancellationToken ct = default)
    {
        var current = store.Read() ?? throw new IOException("Online updates require an existing managed installation.");
        if (current.Phase != "Ready") throw new IOException("Recover the unfinished update first.");
        var approved = await releases.Exact(current.Candidate.Version, channel, version, archiveDigest, ct);
        // The only permitted write location is fresh staging inside the installation.
        using var home = new Scope(store.Home);
        var root = home.Resolve("downloads");
        Directory.CreateDirectory(root);
        using var stagingRoot = new Scope(root);
        var staging = stagingRoot.Resolve(Guid.NewGuid().ToString("N"));
        if (Directory.Exists(staging) || File.Exists(staging)) throw new IOException("Staging path collision.");
        Directory.CreateDirectory(staging);
        using var stagingScope = new Scope(staging);
        using var checksum = new MemoryStream();
        await releases.Download(approved, approved.Checksum!, checksum, ct);
        checksum.Position = 0;
        if (Bundle.Hash(checksum) != approved.Checksum!.Sha256) throw new InvalidDataException("GitHub checksum asset digest mismatch.");
        var checksumText = Encoding.ASCII.GetString(checksum.ToArray());
        if (checksumText != approved.Archive!.Sha256 + "  " + approved.Archive.Name + "\n" &&
            checksumText != approved.Archive.Sha256 + "  " + approved.Archive.Name + "\r\n")
            throw new InvalidDataException("Published checksum does not identify the exact approved archive.");
        using var manifestChecksum = new MemoryStream();
        await releases.Download(approved, approved.ManifestChecksum!, manifestChecksum, ct);
        manifestChecksum.Position = 0;
        if (Bundle.Hash(manifestChecksum) != approved.ManifestChecksum!.Sha256) throw new InvalidDataException("GitHub manifest checksum asset digest mismatch.");
        var manifestText = Encoding.ASCII.GetString(manifestChecksum.ToArray());
        if (manifestText.Length < 64 || !Bundle.Digest(manifestText[..64]) ||
            (manifestText[64..] != "  release.json\n" && manifestText[64..] != "  release.json\r\n"))
            throw new InvalidDataException("Published manifest checksum is invalid.");
        var expectedManifest = manifestText[..64];
        var archive = stagingScope.Resolve(approved.Archive.Name);
        using (var output = new FileStream(archive, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1024 * 1024, FileOptions.WriteThrough))
        { await releases.Download(approved, approved.Archive, output, ct); output.Flush(true); }
        var bundle = stagingScope.Resolve("bundle");
        string manifestDigest;
        // Keep the verified archive file read-only/locked against modifications while extracting.
        using (var file = stagingScope.Read(approved.Archive.Name))
        {
            if (OperatingSystem.IsWindows()) WindowsPublication.Observe(file, requireSingleLink: true);
            if (file.Length != approved.Archive.Size || Bundle.Hash(file) != approved.Archive.Sha256) throw new InvalidDataException("Approved release ZIP failed SHA-256 verification.");
            file.Position = 0;
            manifestDigest = ExtractVerified(file, bundle, version, ct);
            if (manifestDigest != expectedManifest) throw new InvalidDataException("Extracted manifest does not match published manifest SHA-256.");
        }
        // The existing coordinator is the sole process that may pause, back up,
        // migrate or activate the installation. It re-verifies all files during staging.
        ct.ThrowIfCancellationRequested();
        Console.WriteLine($"Verified immutable GitHub release {version}; applying the catalog-only update.");
        new Coordinator(store, runtime, checkpoint: s => Console.WriteLine($"{s.Phase}: {s.Candidate.Version}")).Apply(bundle, manifestDigest);
    }

    public static string ExtractVerified(Stream verifiedArchive, string target, string version, CancellationToken ct = default)
    {
        using var zip = new ZipArchive(verifiedArchive, ZipArchiveMode.Read, leaveOpen: true);
        if (zip.Entries.Count is < 1 or > 8000) throw new InvalidDataException("Invalid ZIP entry count.");
        var names = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        var directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var canonicalPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (var entry in zip.Entries)
        {
            ct.ThrowIfCancellationRequested();
            var isDirectory = entry.FullName.EndsWith('/');
            var name = isDirectory ? entry.FullName[..^1] : entry.FullName;
            Scope.Relative(name);
            // Different-case directory aliases are unsafe on case-insensitive NTFS,
            // even when their leaf filenames are different. Check every prefix.
            var pieces = name.Split('/');
            for (var i = 1; i <= pieces.Length; i++)
            {
                var prefix = string.Join('/', pieces.Take(i));
                if (canonicalPaths.TryGetValue(prefix, out var existing) && existing != prefix)
                    throw new InvalidDataException("Case-colliding ZIP paths refused.");
                canonicalPaths[prefix] = prefix;
            }
            var unixKind = (entry.ExternalAttributes >> 16) & 0xf000;
            if ((entry.ExternalAttributes & 0x400) != 0 || (unixKind != 0 && unixKind != (isDirectory ? 0x4000 : 0x8000)))
                throw new InvalidDataException("Linked or special ZIP entry refused.");
            if (isDirectory)
            {
                if (entry.Length != 0 || !directories.Add(name) || names.ContainsKey(name)) throw new InvalidDataException("Duplicate or invalid ZIP directory.");
            }
            else
            {
                if (!names.TryAdd(name, entry) || directories.Contains(name) || entry.Length < 1 || entry.Length > ExtractLimit - total)
                    throw new InvalidDataException("Duplicate, empty or oversized ZIP entry.");
                total += entry.Length;
            }
        }
        if (!names.TryGetValue("release.json", out var manifestEntry) || manifestEntry.FullName != "release.json" || manifestEntry.Length > 1024 * 1024)
            throw new InvalidDataException("Missing or oversized release manifest.");
        foreach (var name in names.Keys)
            if (names.Keys.Any(other => other.StartsWith(name + "/", StringComparison.OrdinalIgnoreCase)) || directories.Any(d => d.StartsWith(name + "/", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("ZIP file/directory collision.");
        if (Directory.Exists(target) || File.Exists(target)) throw new IOException("Fresh staging destination required.");
        Directory.CreateDirectory(target);
        using var scope = new Scope(target);
        CopyEntry(manifestEntry, scope.Resolve("release.json"), manifestEntry.Length, ct);
        var digest = Bundle.HashFile(scope.Resolve("release.json"));
        var manifest = Bundle.Read(target, digest);
        if (manifest.Version != version) throw new InvalidDataException("Manifest version differs from the exact approved GitHub release.");
        if (names.Count != manifest.Files.Length + 1) throw new InvalidDataException("Archive contains missing or unauthorized files.");
        foreach (var artifact in manifest.Files)
        {
            if (!names.TryGetValue(artifact.Path, out var entry) || entry.FullName != artifact.Path || entry.Length != artifact.Bytes)
                throw new InvalidDataException("Archive entry differs from verified manifest.");
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(target, artifact.Path))!);
            var output = scope.Resolve(artifact.Path);
            CopyEntry(entry, output, artifact.Bytes, ct);
            if (Bundle.HashFile(output) != artifact.Sha256) throw new InvalidDataException("Extracted artifact failed SHA-256 verification.");
        }
        Bundle.Verify(target, digest); return digest;
    }

    static void CopyEntry(ZipArchiveEntry entry, string destination, long exact, CancellationToken ct)
    {
        using var input = entry.Open();
        using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1024 * 1024, FileOptions.WriteThrough);
        byte[] buffer = new byte[128 * 1024]; long total = 0; int count;
        while ((count = input.Read(buffer)) != 0)
        {
            ct.ThrowIfCancellationRequested();
            total += count;
            if (total > exact) throw new InvalidDataException("ZIP entry exceeded declared size.");
            output.Write(buffer, 0, count);
        }
        if (total != exact) throw new InvalidDataException("Incomplete ZIP entry.");
        output.Flush(true);
    }
}
