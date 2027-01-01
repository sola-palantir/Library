using System.ComponentModel;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Library.Companion;
using Library.Execution;

// Invented media only. Qualifies the same explicit local invocation API exposed
// by the operator script, never arbitrary source paths or catalog state.
public static class ReviewedPpsLocalInvocationHarness
{
    const string Cpu = "protected-reviewed-pps-v2-1080-rf20-slow-v1";
    const string Gpu = "protected-reviewed-pps-v2-1080-nvenc-p7-hq-cq24-v1";
    const string SourceAlgorithm = "avc-unspecified-colour-reviewed-pps-whole-title-v2";
    const string ClockPolicy = "discard-validated-progressive-avc-editorial-clock-v1";
    static string Digest<T>(T value) => DerivedMedia.Digest(ExecutionContract.Serialize(value));
    static string Hash(string path) { using var f = File.OpenRead(path); return Convert.ToHexStringLower(SHA256.HashData(f)); }
    static void Require(bool ok, string reason) { if (!ok) throw new IOException(reason); }
    static void Write(string path, string data, bool replaceFixtureJson = false)
    {
        using var f = new FileStream(path, replaceFixtureJson ? FileMode.Truncate : FileMode.CreateNew, FileAccess.Write, FileShare.None);
        f.Write(Encoding.UTF8.GetBytes(data)); f.Flush(true);
    }
    sealed record Approval(string Invocation, string Command, string Bytes);
    static Approval Display(string path)
    {
        using var doc = JsonDocument.Parse(ReviewedPpsLocalInvocation.ShowDigest(path));
        var json = doc.RootElement;
        Require(json.GetProperty("sourceCommit").GetString() == QualificationProvenance.Commit &&
            json.GetProperty("tree").GetString() == QualificationProvenance.Tree &&
            !json.GetProperty("executable").GetBoolean() && !json.GetProperty("archiveEligible").GetBoolean(),
            "Digest-only preview must disclose exact provenance and remain nonexecutable/nonarchivable.");
        var approval = new Approval(json.GetProperty("invocationSha256").GetString()!,
            json.GetProperty("commandSha256").GetString()!, json.GetProperty("invocationBytesSha256").GetString()!);
        ExecutionContract.Hash(approval.Invocation); ExecutionContract.Hash(approval.Command); ExecutionContract.Hash(approval.Bytes);
        Require(approval.Bytes == Hash(path), "Digest preview differs from exact invocation JSON bytes.");
        return approval;
    }
    static bool IsRefusal(Exception error) => error is IOException or ArgumentException or JsonException or Win32Exception or UnauthorizedAccessException;

    public static string Run(string testParent, string toolsRoot, string profile = "CPU") =>
        RunCore(testParent, toolsRoot, profile, false, null);

    // Only this explicit invented fixture entry point may opt into clock omission.
    // The package provides the exact immutable generated media, never an arbitrary filename.
    public static string RunOptionalEditorialClock(string testParent, string toolsRoot, string packageRoot) =>
        RunCore(testParent, toolsRoot, "GPU", true, packageRoot);

    private static string RunCore(string testParent, string toolsRoot, string profile, bool optionalEditorialClock, string? packageRoot)
    {
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess) throw new PlatformNotSupportedException("Invented Windows x64 local invocation qualification only.");
        string profileId = profile switch { "CPU" => Cpu, "GPU" => Gpu, _ => throw new ArgumentException("Explicit CPU or GPU profile required.") };
        Require(!optionalEditorialClock || profileId == Gpu && !string.IsNullOrWhiteSpace(packageRoot),
            "Invented optional editorial-clock qualification requires the exact package and GPU profile.");
        string editorialClockDisposition = optionalEditorialClock ? "approved-discard-validated-editorial-clock" : "strict-no-editorial-clock";
        string evidenceProfile = optionalEditorialClock ? profile + "-editorial-clock" : profile;
        testParent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(testParent));
        toolsRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(toolsRoot));
        var drive = new DriveInfo(Path.GetPathRoot(testParent)!);
        Require(drive.DriveFormat == "NTFS" && drive.AvailableFreeSpace >= (51L << 30),
            "Isolated NTFS scratch with at least 51 GiB free required.");
        string fixtureEvidence = optionalEditorialClock
            ? AvcReviewedPpsProofHarness.RunOptionalEditorialClockGpu(testParent, toolsRoot, packageRoot!)
            : AvcReviewedPpsProofHarness.Run(testParent, toolsRoot);
        string home = Path.GetDirectoryName(fixtureEvidence)!;
        using var homeScope = new Scope(home);
        using var fixtureDoc = JsonDocument.Parse(File.ReadAllBytes(fixtureEvidence), new JsonDocumentOptions { MaxDepth = 64 });
        Require(fixtureDoc.RootElement.GetProperty("passed").GetBoolean(), "Invented source fixture proof failed.");
        var proof = fixtureDoc.RootElement.GetProperty("proof").Deserialize<AvcReviewedPpsSourceProof>(ExecutionContract.Json)!;
        string fixtureName = optionalEditorialClock ? "invented-clock.mkv" : "invented.mkv";
        string source = Path.Combine(home, "source"), fixture = Path.Combine(source, fixtureName);
        // The preliminary read-only fixture may already hold worker inspection
        // journal/lease files. The operator invocation requires fresh empty roots.
        string stage = Directory.CreateDirectory(Path.Combine(home,"local-invocation-stage")).FullName;
        string state = Directory.CreateDirectory(Path.Combine(home,"local-invocation-state")).FullName;
        Require(proof.Algorithm == SourceAlgorithm && proof.Core.Source.RelativePath == fixtureName &&
            proof.Core.Source.Sha256 == Hash(fixture) && proof.Core.Frames.Count == 48 &&
            proof.ContainerPps == proof.AnnexBPps && !proof.Executable && !proof.ArchiveEligible,
            "Exact invented reviewed-PPS source proof missing.");
        if (optionalEditorialClock)
            Require(proof.Core.Source.Sha256 == fixtureDoc.RootElement.GetProperty("fixtureSha256").GetString() &&
                fixtureDoc.RootElement.GetProperty("gpuFixture").GetBoolean() &&
                proof.Core.Container.Width == 1920 && proof.Core.Container.Height == 1080 &&
                proof.Core.Frames.EditorialClockFrames == 48 && proof.ContainerEditorialClock is { } clock &&
                clock == proof.AnnexBEditorialClock && clock.Policy == ClockPolicy && clock.Clocks == 48 &&
                clock.NumUnitsInTick == 1001 && clock.TimeScale == 48000 && clock.TimeOffsetBits == 24,
                "Exact packaged invented editorial-clock proof and independent histories required.");
        else
            Require(proof.ContainerPps.VariantCount == 2 && proof.ContainerEditorialClock is null &&
                proof.AnnexBEditorialClock is null && proof.Core.Frames.EditorialClockFrames is null,
                "Strict default invented source proof must not admit editorial clocks.");
        var sourceHashes = Directory.GetFiles(source).ToDictionary(p => p, Hash, StringComparer.Ordinal);
        var review = new AvcUnspecifiedSourceReview(proof.Core.Source, 1, 1, ["eng"],
            [new(1, "eng", "main"), new(2, "eng", "subtitle")], true);
        var v2 = new AvcReviewedPpsSourceReview(review, SourceAlgorithm,
            EditorialClockPolicy: optionalEditorialClock ? ClockPolicy : null);
        Require(Digest(v2) == proof.ReviewSha256, "Generated source review digest differs.");
        var configuration = new WindowsWorkerConfiguration(state, [new("source", source, "source"), new("stage", stage, "staging")]);
        var command = new ReviewedPpsCandidateCommand(v2, Digest(proof), Guid.NewGuid().ToString("N"), "stage", profileId, true);
        var invocation = new ReviewedPpsLocalInvocation.Invocation(configuration, command, toolsRoot);
        string exactJson = ExecutionContract.Serialize(invocation);
        string invocations = Directory.CreateDirectory(Path.Combine(home, "local-invocations")).FullName;
        string alternateStage = Directory.CreateDirectory(Path.Combine(home, "alternate-stage")).FullName;
        string stagedJsonRoot = Directory.CreateDirectory(Path.Combine(home, "invalid-staged-json")).FullName;
        var checks = new List<string>();
        JsonElement? resultReceipt = null;
        bool SourceUnchanged() => Directory.GetFileSystemEntries(source).Length == sourceHashes.Count &&
            sourceHashes.All(p => File.Exists(p.Key) && Hash(p.Key) == p.Value);
        void Empty()
        {
            Require(!Directory.EnumerateFileSystemEntries(stage).Any() && !Directory.EnumerateFileSystemEntries(state).Any() &&
                !Directory.EnumerateFileSystemEntries(alternateStage).Any() && SourceUnchanged(),
                "Digest-only operation or refused invocation changed an invented source, state or staging root.");
        }
        void Refused(Func<string> action, string label, string? expected = null, bool checkEmpty = true)
        {
            try { _ = action(); }
            catch (Exception error) when (IsRefusal(error))
            {
                Require(expected == null || error.Message.Contains(expected, StringComparison.OrdinalIgnoreCase),
                    label + " refused for unexpected reason: " + error.Message);
                if (checkEmpty) Empty();
                checks.Add(label + ": " + error.Message);
                return;
            }
            throw new IOException("Expected refusal not observed: " + label);
        }
        void Mutation(string label, ReviewedPpsLocalInvocation.Invocation modified, bool commandChanges)
        {
            // Bind content changes to the SAME invocation filename, independently of
            // the separate changed-path check. This overwrites only a generated JSON fixture.
            string path = Path.Combine(invocations, label + ".json");
            Write(path, exactJson);
            var before = Display(path);
            Write(path, ExecutionContract.Serialize(modified), replaceFixtureJson: true);
            var after = Display(path);
            Require(after.Invocation != before.Invocation && after.Bytes != before.Bytes &&
                (after.Command != before.Command) == commandChanges && after.Command == Digest(modified.Command),
                label + " did not bind exact JSON bytes/configuration and typed command.");
            Empty();
            Refused(() => ReviewedPpsLocalInvocation.Run(path, before.Invocation, before.Command), label + " old approvals refused",
                "exact independently supplied invocation and command approvals");
            if (commandChanges)
            {
                Refused(() => ReviewedPpsLocalInvocation.Run(path, before.Invocation, after.Command), label + " old invocation approval refused",
                    "exact independently supplied invocation and command approvals");
                Refused(() => ReviewedPpsLocalInvocation.Run(path, after.Invocation, before.Command), label + " old command approval refused",
                    "exact independently supplied invocation and command approvals");
            }
        }
        try
        {
            string path = Path.Combine(invocations, "approved.json");
            Write(path, exactJson);
            var approved = Display(path);
            Require(approved == Display(path) && approved.Command == Digest(command), "Digest display not deterministic or command digest differs.");
            Empty(); checks.Add("digest-only preview twice; exact package, typed command and raw JSON digests, no media/state/stage changes");

            Refused(() => ReviewedPpsLocalInvocation.Run(path, new string('0',64), approved.Command), "incorrect invocation approval refused",
                "exact independently supplied invocation and command approvals");
            Refused(() => ReviewedPpsLocalInvocation.Run(path, approved.Invocation, new string('0',64)), "incorrect command approval refused",
                "exact independently supplied invocation and command approvals");

            string copiedPath = Path.Combine(invocations, "same-bytes-different-path.json");
            Write(copiedPath, exactJson);
            var copied = Display(copiedPath);
            Require(copied.Invocation != approved.Invocation && copied.Bytes == approved.Bytes && copied.Command == approved.Command,
                "Identical JSON moved to a different path must require a distinct invocation approval.");
            Refused(() => ReviewedPpsLocalInvocation.Run(copiedPath, approved.Invocation, approved.Command), "identical JSON different path refused",
                "exact independently supplied invocation and command approvals");

            string formattingPath = Path.Combine(invocations, "formatting.json");
            Write(formattingPath, exactJson);
            var beforeFormatting = Display(formattingPath);
            Write(formattingPath, exactJson + "\n", replaceFixtureJson: true);
            var afterFormatting = Display(formattingPath);
            Require(afterFormatting.Invocation != beforeFormatting.Invocation && afterFormatting.Bytes != beforeFormatting.Bytes &&
                afterFormatting.Command == beforeFormatting.Command, "Raw JSON formatting change must change invocation approval only.");
            Refused(() => ReviewedPpsLocalInvocation.Run(formattingPath, beforeFormatting.Invocation, beforeFormatting.Command), "same typed invocation formatting edit refused",
                "exact independently supplied invocation and command approvals");

            Mutation("changed-review", invocation with { Command = command with { SourceReview = v2 with { Review = review with { SourceAssetId = 2 } } } }, true);
            if (!optionalEditorialClock)
                Mutation("changed-profile", invocation with { Command = command with { Profile = profileId == Cpu ? Gpu : Cpu } }, true);
            Mutation("changed-source-relative-path", invocation with { Command = command with { SourceReview = v2 with
                { Review = review with { Source = review.Source with { RelativePath = optionalEditorialClock ? "invented-other-clock.mkv" : "part0.h264" } } } } }, true);
            if (optionalEditorialClock)
            {
                // Removing the opt-in and adding it again must invalidate the old
                // invocation and command approvals independently, in either direction.
                var strict = invocation with { Command = command with { SourceReview = v2 with { EditorialClockPolicy = null } } };
                Mutation("removed-editorial-clock-policy", strict, true);
                string reversePath = Path.Combine(invocations, "added-editorial-clock-policy.json");
                Write(reversePath, ExecutionContract.Serialize(strict));
                var strictApproval = Display(reversePath);
                Write(reversePath, exactJson, replaceFixtureJson: true);
                var optionalApproval = Display(reversePath);
                Require(strictApproval.Command == Digest(strict.Command) && optionalApproval.Command == Digest(command) &&
                    strictApproval.Command != optionalApproval.Command && strictApproval.Invocation != optionalApproval.Invocation &&
                    strictApproval.Bytes != optionalApproval.Bytes,
                    "Optional editorial clock policy must change exact review, command and invocation approvals.");
                Refused(() => ReviewedPpsLocalInvocation.Run(reversePath,strictApproval.Invocation,strictApproval.Command),
                    "default strict approvals refused after editorial-clock opt-in","exact independently supplied invocation and command approvals");
                Refused(() => ReviewedPpsLocalInvocation.Run(reversePath,strictApproval.Invocation,optionalApproval.Command),
                    "default strict invocation approval refused after editorial-clock opt-in","exact independently supplied invocation and command approvals");
                Refused(() => ReviewedPpsLocalInvocation.Run(reversePath,optionalApproval.Invocation,strictApproval.Command),
                    "default strict command approval refused after editorial-clock opt-in","exact independently supplied invocation and command approvals");
                checks.Add("optional editorial-clock review policy bound to exact independent approvals in both strict/optional directions");
                string invalidCpuPath = Path.Combine(invocations,"optional-clock-unsupported-cpu.json");
                Write(invalidCpuPath,ExecutionContract.Serialize(invocation with { Command=command with { Profile=Cpu } }));
                Refused(() => ReviewedPpsLocalInvocation.ShowDigest(invalidCpuPath),"optional-clock CPU preview refused","exact reviewed optional editorial clock policy with the GPU profile");
                Refused(() => ReviewedPpsLocalInvocation.Run(invalidCpuPath,approved.Invocation,approved.Command),"optional-clock CPU execution refused","exact reviewed optional editorial clock policy with the GPU profile");
                string invalidPolicyPath = Path.Combine(invocations,"unqualified-clock-policy.json");
                Write(invalidPolicyPath,ExecutionContract.Serialize(invocation with { Command=command with
                    { SourceReview=v2 with { EditorialClockPolicy="unqualified-clock-policy" } } }));
                Refused(() => ReviewedPpsLocalInvocation.ShowDigest(invalidPolicyPath),"unknown editorial-clock policy preview refused","exact reviewed optional editorial clock policy with the GPU profile");
                Refused(() => ReviewedPpsLocalInvocation.Run(invalidPolicyPath,approved.Invocation,approved.Command),"unknown editorial-clock policy execution refused","exact reviewed optional editorial clock policy with the GPU profile");
            }
            Mutation("added-dts-duration-policy", invocation with { Command=command with
                { DtsDurationPolicy="diagnostic-dts-hdma-matroska-default-duration-v1" } }, true);
            string invalidDtsPath=Path.Combine(invocations,"unknown-dts-policy.json");
            Write(invalidDtsPath,ExecutionContract.Serialize(invocation with
                { Command=command with { DtsDurationPolicy="invented-unqualified-tolerance" } }));
            Refused(() => ReviewedPpsLocalInvocation.ShowDigest(invalidDtsPath),"unknown DTS policy refused","exact reviewed DTS DefaultDuration");
            Refused(() => ReviewedPpsLocalInvocation.Run(invalidDtsPath,approved.Invocation,approved.Command),"unknown DTS execution refused","exact reviewed DTS DefaultDuration");
            Refused(()=>ReviewedPpsLocalInvocation.ShowCompletedDtsInspectionDigest(path),
                "completed DTS digest preview refuses strict policy","reviewed normalized DTS policy");
            string normalizedInspectionPath=Path.Combine(invocations,"normalized-final-inspection.json");
            Write(normalizedInspectionPath,ExecutionContract.Serialize(invocation with
                {Command=command with{DtsDurationPolicy=ReviewedPpsCandidateContract.DtsDurationPolicy}}));
            var normalizedInspection=Display(normalizedInspectionPath);
            using(var inspectionPreview=JsonDocument.Parse(ReviewedPpsLocalInvocation.ShowCompletedDtsInspectionDigest(normalizedInspectionPath)))
            {
                var inspectionEvidence=inspectionPreview.RootElement;
                Require(inspectionEvidence.GetProperty("invocationSha256").GetString()==normalizedInspection.Invocation&&
                    inspectionEvidence.GetProperty("commandSha256").GetString()==normalizedInspection.Command&&
                    !inspectionEvidence.GetProperty("terminalReceiptEligible").GetBoolean()&&!inspectionEvidence.GetProperty("executable").GetBoolean()&&
                    !inspectionEvidence.GetProperty("archiveEligible").GetBoolean(),"completed DTS read-only preview digest/disposition mismatch");
            }
            Empty();
            Refused(()=>ReviewedPpsLocalInvocation.InspectCompletedDts(normalizedInspectionPath,approved.Invocation,normalizedInspection.Command),
                "completed DTS inspection refuses stale invocation approval","exact independently supplied normalized completed invocation");
            Refused(()=>ReviewedPpsLocalInvocation.InspectCompletedDts(normalizedInspectionPath,normalizedInspection.Invocation,approved.Command),
                "completed DTS inspection refuses stale command approval","exact independently supplied normalized completed invocation");
            Refused(()=>ReviewedPpsLocalInvocation.InspectCompletedDts(normalizedInspectionPath,normalizedInspection.Invocation,normalizedInspection.Command),
                "completed DTS inspection refuses empty historical journal");

            Mutation("changed-stage-root", invocation with { Configuration = configuration with
                { Roots = [new("source",source,"source"),new("stage",alternateStage,"staging")] } }, false);

            // Preview has no reason to open the reviewed source or any worker root.
            // These entirely nonexistent invented paths prove it performs lexical validation only.
            string absentSource = Path.Combine(home,"not-created-source"), absentStage = Path.Combine(home,"not-created-stage");
            string absentState = Path.Combine(home,"not-created-state"), absentTools = Path.Combine(home,"not-created-tools");
            var absent = invocation with { Configuration = new(absentState,[new("source",absentSource,"source"),new("stage",absentStage,"staging")]), ToolsRoot = absentTools };
            string absentPath = Path.Combine(invocations,"absent-roots.json");
            Write(absentPath,ExecutionContract.Serialize(absent));
            Require(Display(absentPath).Command == approved.Command, "Digest-only preview unexpectedly accessed nonexistent worker roots.");
            Refused(() => ReviewedPpsLocalInvocation.Run(absentPath,approved.Invocation,approved.Command),
                "wrong approval refused before accessing nonexistent worker roots","exact independently supplied invocation and command approvals");
            Require(new[]{absentSource,absentStage,absentState,absentTools}.All(p=>!Directory.Exists(p)&&!File.Exists(p)),
                "Digest-only or refused invocation created nonexistent roots.");
            checks.Add("nonexistent source/tools/staging/state successfully previewed and untouched");

            var unknown = JsonNode.Parse(exactJson)!.AsObject(); unknown["unexpectedField"] = true;
            string unknownPath = Path.Combine(invocations,"unknown-field.json");
            Write(unknownPath,unknown.ToJsonString());
            Refused(() => ReviewedPpsLocalInvocation.ShowDigest(unknownPath),"unknown JSON field refused");
            Refused(() => ReviewedPpsLocalInvocation.Run(unknownPath,approved.Invocation,approved.Command),"unknown JSON field execution refused");
            string duplicatePath = Path.Combine(invocations,"duplicate-field.json");
            string duplicate = exactJson.TrimEnd(); Require(duplicate.EndsWith('}'),"Unexpected fixture JSON shape.");
            Write(duplicatePath,duplicate[..^1]+",\"toolsRoot\":"+JsonSerializer.Serialize(toolsRoot)+"}");
            Refused(() => ReviewedPpsLocalInvocation.ShowDigest(duplicatePath),"duplicate JSON field refused");
            Refused(() => ReviewedPpsLocalInvocation.Run(duplicatePath,approved.Invocation,approved.Command),"duplicate JSON field execution refused");
            string unconfirmedPath = Path.Combine(invocations,"unconfirmed.json");
            Write(unconfirmedPath,ExecutionContract.Serialize(invocation with { Command=command with { ConfirmFullTitle=false } }));
            Refused(() => ReviewedPpsLocalInvocation.ShowDigest(unconfirmedPath),"unconfirmed full title refused","explicit qualified full-title");
            string overlapPath = Path.Combine(invocations,"overlap.json");
            var overlap = invocation with { Configuration=configuration with { Roots=[new("source",source,"source"),new("stage",source,"staging")] } };
            Write(overlapPath,ExecutionContract.Serialize(overlap));
            Refused(() => ReviewedPpsLocalInvocation.ShowDigest(overlapPath),"overlapping source/staging roles refused","must not overlap");
            Refused(() => ReviewedPpsLocalInvocation.Run(overlapPath,approved.Invocation,approved.Command),"overlapping source/staging execution refused","must not overlap");

            // The invalid test JSON itself is the only intentionally created file
            // in this separate invented staging root. No worker output may appear.
            string insideStage = Path.Combine(stagedJsonRoot,"forbidden.json");
            var staged = invocation with { Configuration=configuration with
                { Roots=[new("source",source,"source"),new("stage",stagedJsonRoot,"staging")] } };
            Write(insideStage,ExecutionContract.Serialize(staged));
            string insideHash=Hash(insideStage);
            Refused(() => ReviewedPpsLocalInvocation.ShowDigest(insideStage),"invocation JSON inside staging refused","outside all media");
            Refused(() => ReviewedPpsLocalInvocation.Run(insideStage,approved.Invocation,approved.Command),"invocation JSON inside staging execution refused","outside all media");
            Require(Directory.GetFileSystemEntries(stagedJsonRoot).SequenceEqual(new[]{insideStage})&&Hash(insideStage)==insideHash,
                "Invalid staged invocation altered its JSON or created output.");

            Empty();
            string resultJson = ReviewedPpsLocalInvocation.Run(path,approved.Invocation,approved.Command);
            using (var doc=JsonDocument.Parse(resultJson,new JsonDocumentOptions { MaxDepth=64 })) resultReceipt=doc.RootElement.Clone();
            var receipt=resultReceipt.Value;
            Require(receipt.GetProperty("sourceCommit").GetString()==QualificationProvenance.Commit &&
                receipt.GetProperty("tree").GetString()==QualificationProvenance.Tree &&
                receipt.GetProperty("invocationSha256").GetString()==approved.Invocation &&
                receipt.GetProperty("invocationBytesSha256").GetString()==approved.Bytes &&
                receipt.GetProperty("commandSha256").GetString()==approved.Command &&
                receipt.GetProperty("editorialClockDisposition").GetString()==editorialClockDisposition &&
                receipt.GetProperty("dtsDurationDisposition").GetString()=="strict-copied-packet-digests" &&
                !receipt.GetProperty("archiveEligible").GetBoolean(),"Execution receipt lost exact approval/provenance/editorial-clock disposition or allowed archive.");
            var result=receipt.GetProperty("result").Deserialize<ReviewedPpsCandidateResult>(ExecutionContract.Json)!;
            string expectedName=$"{(profileId==Gpu?"reviewed-pps-nvenc-cq24":"reviewed-pps-rf20")}-{command.JobId}.mkv";
            string final=Path.Combine(stage,expectedName);
            Require(result.RelativePath==expectedName && result.TargetRootId=="stage" && result.CommandSha256==approved.Command &&
                receipt.GetProperty("resultSha256").GetString()==Digest(result) && result.Profile==profileId &&
                result.Source==review.Source && Digest(result.SourceProof)==command.SourceProofSha256 &&
                result.SourceProof.ReviewSha256==Digest(v2) &&
                result.OutputProof.SourceProofSha256==command.SourceProofSha256 &&
                result.OutputProof.Core.SourceProofSha256==command.SourceProofSha256 &&
                !result.ArchiveEligible && !result.OutputProof.ArchiveEligible && !result.OutputProof.Executable &&
                result.OutputProof.DtsNormalization is null && result.OutputProof.DtsNormalizationSha256 is null &&
                !result.SourceProof.ArchiveEligible && !result.SourceProof.Executable &&
                File.Exists(final) && !File.Exists(final+".partial") && Hash(final)==result.Sha256 &&
                new FileInfo(final).Length==result.Output.Bytes && result.Output.Bytes>0 &&
                Directory.GetFileSystemEntries(stage).SequenceEqual(new[]{final}) &&
                result.OutputProof.Core.Frames.Count==proof.Core.Frames.Count &&
                result.OutputProof.Core.Frames.EditorialClockFrames is null &&
                result.OutputProof.Core.Frames.SemanticSha256==proof.Core.Frames.SemanticSha256 &&
                result.OutputProof.Core.CopiedPackets.SequenceEqual(proof.Core.CopiedPackets) &&
                result.OutputProof.Core.Bitstream.ColourTripletEvidence=="explicit-unspecified" &&
                result.OutputProof.Core.Bitstream.RangeEvidence=="explicit-limited",
                "Local invocation failed to return only the verified candidate, preserving reviewed source semantics.");
            if (optionalEditorialClock)
            {
                // The proved progressive source clocks may be omitted only because
                // the exact local review explicitly permits it. All presentation
                // timestamps, copied packets and source hashes still match.
                var bits = result.OutputProof.Core.Bitstream;
                var container = result.OutputProof.Core.Container;
                Require(result.SourceProof.Core.Frames.EditorialClockFrames == 48 &&
                    result.SourceProof.ContainerEditorialClock == proof.ContainerEditorialClock &&
                    result.SourceProof.AnnexBEditorialClock == proof.AnnexBEditorialClock &&
                    result.SourceProof.ContainerEditorialClock?.Policy == ClockPolicy &&
                    bits.Pictures == 48 && bits.PictureTimingSeiPayloads == 48 && bits.Sei == 48 &&
                    container.PictureTimingSeiPayloads == bits.PictureTimingSeiPayloads && container.SeiNals == bits.Sei,
                    "Approved source clock history must remain bound; output must contain only declared GPU HRD timing SEIs and no editorial clock side data.");
                checks.Add("explicit approved editorial-clock omission: 48 independently proven source clocks retained in source evidence; zero output editorial-clock frames/SEIs; all 48 allowed output SEIs are ordinary declared GPU HRD timing; frame semantic timestamps and copied packets unchanged");
            }
            else Require(result.SourceProof.ContainerEditorialClock is null && result.SourceProof.AnnexBEditorialClock is null &&
                result.SourceProof.Core.Frames.EditorialClockFrames is null,
                "Strict default invocation must remain outside optional editorial-clock policy.");
            var progress=receipt.GetProperty("progress");
            var last=progress.GetProperty("last").Deserialize<Rf20Progress>(ExecutionContract.Json)!;
            long reports=progress.GetProperty("reports").GetInt64(); int emitted=progress.GetProperty("emitted").GetInt32();
            Require(reports>=11 && emitted is >0 and <=9000 && emitted<=reports &&
                last is { Phase:"candidate-ready", CompletedMilestones:11, TotalMilestones:11 } &&
                last.FramesEncoded==null && last.FramesPerSecond==null && last.EncodeEtaSeconds==null,
                "Local invocation progress receipt is incomplete or claims encode-only telemetry after completion.");
            Require(Hash(path)==approved.Bytes && SourceUnchanged(),"Approved JSON or generated source files changed during local invocation.");
            checks.Add("approved invocation created one verified candidate via real operator entry point, exact receipt and candidate-ready progress, all original invented bytes unchanged");
            // Re-execution with the same approvals must not silently retry/reuse
            // a populated local qualification state. Confirm retained output unchanged.
            string retained=Hash(final);
            var retainedState=Directory.GetFiles(state).ToDictionary(p=>p,Hash,StringComparer.Ordinal);
            Refused(() => ReviewedPpsLocalInvocation.Run(path,approved.Invocation,approved.Command),"populated local invocation cannot automatically retry","fresh isolated empty",checkEmpty:false);
            Refused(()=>ReviewedPpsLocalInvocation.InspectCompletedDts(normalizedInspectionPath,normalizedInspection.Invocation,normalizedInspection.Command),
                "completed strict generated journal cannot be relabeled normalized","completed journal is not the exact validated immutable result and intent",checkEmpty:false);

            Require(Hash(final)==retained && SourceUnchanged() &&
                Directory.GetFileSystemEntries(stage).SequenceEqual(new[]{final}) &&
                Directory.GetFileSystemEntries(state).Length==retainedState.Count &&
                retainedState.All(p=>File.Exists(p.Key)&&Hash(p.Key)==p.Value),
                "Refused retry changed retained candidate, source or durable journal.");
            string evidence=Path.Combine(home,"local-invocation-"+evidenceProfile+"-evidence.json");
            Write(evidence,ExecutionContract.Serialize(new {passed=true,profile,optionalEditorialClock,editorialClockDisposition,
                sourceCommit=QualificationProvenance.Commit,tree=QualificationProvenance.Tree,
                syntheticOnly=true,production=false,archiveEligible=false,checks,receipt}));
            Console.WriteLine("PASS invented reviewed-PPS local invocation "+evidenceProfile+": "+evidence);
            return evidence;
        }
        catch(Exception error)
        {
            Write(Path.Combine(home,"local-invocation-"+evidenceProfile+"-failure.json"),ExecutionContract.Serialize(new {
                passed=false,profile,optionalEditorialClock,requestedEditorialClockDisposition=editorialClockDisposition,
                sourceCommit=QualificationProvenance.Commit,tree=QualificationProvenance.Tree,
                syntheticOnly=true,checks,error=error.Message,inventedSourceUnchanged=SourceUnchanged(),resultReceipt}));
            throw;
        }
    }
}
