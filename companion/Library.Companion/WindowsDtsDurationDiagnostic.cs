using System.Text.Json;
using Library.Execution;

namespace Library.Companion;

public sealed partial class WindowsHevcUnspecifiedOutputInspector
{
    // Separate read-only entry. No reservations, output file, catalog change,
    // worker re-run, success receipt or publication. Exact separately approved prior whole-file proof
    // and diagnostic receipts bind the rehashed bytes; only cheap inventory
    // and independent audio rows/raw track metadata are read anew.
    public async Task<DtsDurationDiagnostic> DiagnoseDtsDefaultDurationAsync(DtsDurationReview input,
        HevcReviewedPpsDiagnosticReview strictReview, AvcReviewedPpsSourceProof approvedSourceProof,
        HevcReviewedPpsDiagnosticEvidence approvedDiagnostic, IReadOnlySet<string> approvals,
        CancellationToken cancellation, Action<string>? phase=null)
    {
        var review=JsonSerializer.Deserialize<DtsDurationReview>(ExecutionContract.Serialize(input),ExecutionContract.Json)!;
        strictReview=JsonSerializer.Deserialize<HevcReviewedPpsDiagnosticReview>(ExecutionContract.Serialize(strictReview),ExecutionContract.Json)!;
        approvedSourceProof=JsonSerializer.Deserialize<AvcReviewedPpsSourceProof>(ExecutionContract.Serialize(approvedSourceProof),ExecutionContract.Json)!;
        approvedDiagnostic=JsonSerializer.Deserialize<HevcReviewedPpsDiagnosticEvidence>(ExecutionContract.Serialize(approvedDiagnostic),ExecutionContract.Json)!;
        var digest=DtsDefaultDurationNormalizationProof.ReviewDigest(review);
        var approved=approvals.ToHashSet(StringComparer.Ordinal);
        if(review.Policy!=DtsDefaultDurationNormalizationProof.Algorithm || !approved.Contains(digest) ||
            review.SourceProofSha256!=AvcUnspecifiedProofPolicy.Digest(approvedSourceProof) ||
            review.DiagnosticSha256!=AvcUnspecifiedProofPolicy.Digest(approvedDiagnostic) ||
            review.Source!=strictReview.SourceReview.Review.Source || review.Candidate!=strictReview.Candidate ||
            review.Source!=approvedDiagnostic.Source || review.Candidate!=approvedDiagnostic.Candidate ||
            review.SourceProofSha256!=strictReview.SourceProofSha256 || review.SourceProofSha256!=approvedDiagnostic.SourceProofSha256 ||
            strictReview.Algorithm!=DiagnosticAlgorithm || approvedDiagnostic.Algorithm!=DiagnosticAlgorithm ||
            approvedDiagnostic.ReviewSha256!=AvcUnspecifiedProofPolicy.Digest(strictReview) ||
            approvedDiagnostic.FullDecodePerformed || approvedDiagnostic.Executable || approvedDiagnostic.ArchiveEligible ||
            approvedDiagnostic.FfmpegSha256!=review.FfmpegSha256 || approvedDiagnostic.FfprobeSha256!=review.FfprobeSha256 ||
            approvedDiagnostic.Bitstream.ColourTripletEvidence!="explicit-unspecified" ||
            review.FfmpegSha256!=NativeMediaProcessor.FfmpegSha256 || review.FfprobeSha256!=NativeMediaProcessor.FfprobeSha256 ||
            !review.Candidate.RelativePath.EndsWith(".mkv.partial",StringComparison.OrdinalIgnoreCase))
            throw new IOException("Exact separate read-only DTS diagnostic approvals required.");
        var sourceApproval=new HashSet<string>(StringComparer.Ordinal){AvcUnspecifiedProofPolicy.Digest(strictReview.SourceReview)};
        AvcUnspecifiedProofPolicy.MatchReviewedPpsProof(strictReview.SourceReview,approvedSourceProof,sourceApproval);
        var envelope=new HevcUnspecifiedOutputReview(strictReview.SourceReview.Review,review.SourceProofSha256,review.Candidate);
        HevcUnspecifiedOutputPolicy.ValidateReviewEnvelope(envelope);
        WindowsMediaWorker.ValidateRoots(configuration);
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromHours(12));var ct=deadline.Token;
        var sourceRoot=configuration.Roots.Single(r=>r.Id==review.Source.RootId && r.Role is "source" or "library");
        var stageRoot=configuration.Roots.Single(r=>r.Id==review.Candidate.RootId && r.Role=="staging");
        using var sourceScope=new Scope(sourceRoot.Path);using var stageScope=new Scope(stageRoot.Path);using var tools=new Scope(toolsRoot);
        using var original=sourceScope.Read(review.Source.RelativePath);using var candidate=stageScope.Read(review.Candidate.RelativePath);
        using var ffmpeg=tools.Read("bin/ffmpeg.exe");using var ffprobe=tools.Read("bin/ffprobe.exe");
        void AssertScopes()
        {
            sourceScope.AssertPinnedRead(review.Source.RelativePath,original);stageScope.AssertPinnedRead(review.Candidate.RelativePath,candidate);
            tools.AssertPinnedRead("bin/ffmpeg.exe",ffmpeg);tools.AssertPinnedRead("bin/ffprobe.exe",ffprobe);
        }
        AssertScopes();
        await Check(original,review.Source,false,ct);await Check(candidate,review.Candidate,true,ct);
        phase?.Invoke("dts-check-approved-strict-receipts");
        // Exact approved whole-file hashes and continuously held read-only
        // handles bind historic source/video/packet proofs. Re-evaluate the
        // unchanged strict mismatch predicates from those exact receipts;
        // do not repeat the previous multi-minute video scan.
        var fresh=approvedSourceProof;
        var collected=approvedDiagnostic;
        foreach(var hash in new[]{collected.ProbeSha256,collected.ChapterSha256,
            collected.Container.CodecPrivateSha256,collected.Container.MetadataSha256,collected.Container.VpsSha256,
            collected.Container.SpsSha256,collected.Container.PpsSha256,collected.Container.VideoPayloadSha256,
            collected.Container.NonConfigNalSha256,collected.Bitstream.AnnexBSha256,collected.Bitstream.ParameterSetSha256,
            collected.Bitstream.NonConfigNalSha256,collected.Frames.RawSha256,collected.Frames.SemanticSha256,
            collected.VideoPackets.PayloadSha256,collected.VideoPackets.Sha256})
            ExecutionContract.Hash(hash);
        foreach(var copied in collected.CopiedPackets)ExecutionContract.Hash(copied.Sha256);
        var mismatches=HevcUnspecifiedOutputPolicy.Mismatches(fresh.Core,review.Candidate,collected.Container,collected.Bitstream,
            collected.VideoPackets,collected.Frames,collected.CopiedPackets);
        if(!mismatches.SequenceEqual(collected.Mismatches))
            throw new IOException("Reevaluated strict diagnostic predicates differ from approved evidence.");
        var selected=fresh.Core.SelectedStreams;
        if(review.CandidateIndex<0||review.CandidateIndex>=selected.Length||
            selected[review.CandidateIndex].Index!=review.SourceIndex||selected[review.CandidateIndex].Type!="audio"||
            selected[review.CandidateIndex].Codec!="dts")throw new IOException("Unapproved mapped copied audio track.");
        var rawIndex=Array.FindIndex(fresh.Core.CopiedPackets,x=>x.Index==review.SourceIndex);
        if(rawIndex<0 || !mismatches.SequenceEqual(new[]{"copiedPackets["+rawIndex.ToString(System.Globalization.CultureInfo.InvariantCulture)+"].sha256"}))
            throw new IOException("Only one copied DTS packet digest mismatch may be diagnosed.");
        var sourceRaw=fresh.Core.CopiedPackets[rawIndex];var candidateRaw=collected.CopiedPackets[rawIndex];
        // Independently query the same exact inventory again; digests bind it
        // to the strict proofs immediately above.
        async Task Probe(FileStream file,string[] args,Stream sink,long bound,CancellationToken token)
        {
            var result=await NativeProcess.RunFullTitle(tools.Resolve("bin/ffprobe.exe"),
                ["-v","error","-max_alloc","67108864","-threads","2","-protocol_whitelist","fd","-format_whitelist","matroska,webm",..args],
                file,sink,bound,token);
            if(result.ExitCode!=0 || !string.IsNullOrWhiteSpace(result.Stderr))
                throw new IOException(WindowsRf20CandidateWorker.NativeFailure("DTS diagnostic",result));
        }
        async Task<JsonElement> Inventory(FileStream file,string expected)
        {
            using var sink=new MemoryStream();
            await Probe(file,["-show_format","-show_streams","-show_chapters","-show_data_hash","sha256","-of","json","fd:"],sink,4<<20,ct);
            using var json=JsonDocument.Parse(sink.ToArray(),new JsonDocumentOptions{MaxDepth=64});
            var root=json.RootElement.Clone();
            if(AvcUnspecifiedProofPolicy.Digest(root)!=expected)throw new IOException("DTS inventory changed.");
            return root;
        }
        DtsTrackObservation Track(FileStream file,JsonElement root,int index,long number)
        {
            var streams=root.GetProperty("streams").EnumerateArray().ToArray();
            if(index<0||index>=streams.Length||streams[index].GetProperty("index").GetInt32()!=index)
                throw new IOException("Ambiguous raw DTS track order.");
            var j=streams[index];var raw=DtsRawMatroskaTrackReader.Read(file,index,number);
            string Value(string key)=>DerivedMedia.Text(j,key);
            if(Value("codec_type")!="audio"||Value("sample_rate")!=raw.SampleRate.ToString(System.Globalization.CultureInfo.InvariantCulture)||
                Value("channels")!=raw.Channels.ToString(System.Globalization.CultureInfo.InvariantCulture))
                throw new IOException("Raw DTS metadata and independent inventory differ.");
            return new(raw.Number,raw.TimestampScale,raw.CodecId,raw.DefaultDuration,raw.FlagLacing,raw.SampleRate,raw.Channels,
                raw.RawMetadataSha256,raw.ExplicitTimestampScale,index,Value("codec_name"),Value("profile"),Value("channel_layout"),
                Value("sample_fmt"),Value("time_base"));
        }
        var sourceInventory=await Inventory(original,fresh.Core.ProbeSha256);
        var candidateInventory=await Inventory(candidate,collected.ProbeSha256);
        if(HevcUnspecifiedOutputPolicy.ValidateInventory(fresh.Core,sourceInventory,candidateInventory,collected.Container,out _)!=collected.ChapterSha256)
            throw new IOException("Strict chapter or inventory evidence changed.");
        var sourceTrack=Track(original,sourceInventory,review.SourceIndex,review.SourceTrackNumber);
        var candidateTrack=Track(candidate,candidateInventory,review.CandidateIndex,review.CandidateTrackNumber);

        // Four *separate* read-only verified handles so native processes never
        // share a file cursor. The original two handles stay pinned; read-only
        // sharing excludes modifying/deleting any of them on NTFS.
        using var sourcePacketFile=sourceScope.Read(review.Source.RelativePath);using var sourceFrameFile=sourceScope.Read(review.Source.RelativePath);
        using var candidatePacketFile=stageScope.Read(review.Candidate.RelativePath);using var candidateFrameFile=stageScope.Read(review.Candidate.RelativePath);
        void CheckRowHandles()
        {
            foreach(var file in new[]{sourcePacketFile,sourceFrameFile})
            {sourceScope.AssertPinnedRead(review.Source.RelativePath,file);if(WindowsPublication.Observe(file)!=review.Source.Observation)throw new IOException("DTS source row handle changed.");}
            foreach(var file in new[]{candidatePacketFile,candidateFrameFile})
            {stageScope.AssertPinnedRead(review.Candidate.RelativePath,file);if(WindowsPublication.Observe(file,true)!=review.Candidate.Observation)throw new IOException("DTS candidate row handle changed.");}
        }
        CheckRowHandles();
        using var rowDeadline=CancellationTokenSource.CreateLinkedTokenSource(ct);var rowCt=rowDeadline.Token;
        using var sp=new DtsProofRowSink<DtsPacketRow>(s=>DtsNativeProofRows.Packet(s,review.SourceIndex),rowCt);
        using var cp=new DtsProofRowSink<DtsPacketRow>(s=>DtsNativeProofRows.Packet(s,review.CandidateIndex),rowCt);
        using var sf=new DtsProofRowSink<DtsFrameRow>(s=>DtsNativeProofRows.Frame(s,review.SourceIndex),rowCt);
        using var cf=new DtsProofRowSink<DtsFrameRow>(s=>DtsNativeProofRows.Frame(s,review.CandidateIndex),rowCt);
        async Task Produce<T>(FileStream file,int index,bool frames,DtsProofRowSink<T> sink)
        {
            try {await Probe(file,DtsNativeProofRows.Arguments(index,frames),sink,Rf20CandidatePolicy.EvidenceBytes,rowCt);sink.Complete();}
            catch(Exception error) {sink.Complete(error);rowDeadline.Cancel();throw;}
        }
        phase?.Invoke("dts-compare-complete-packets-and-decoded-audio");
        var producers=new[]{Task.Run(()=>Produce(sourcePacketFile,review.SourceIndex,false,sp)),Task.Run(()=>Produce(candidatePacketFile,review.CandidateIndex,false,cp)),
            Task.Run(()=>Produce(sourceFrameFile,review.SourceIndex,true,sf)),Task.Run(()=>Produce(candidateFrameFile,review.CandidateIndex,true,cf))};
        DtsDurationDiagnostic evidence;
        try
        {
            evidence=await Task.Run(()=>DtsDefaultDurationNormalizationProof.Compare(review,approved,sourceTrack,candidateTrack,
                sourceRaw,candidateRaw,sp.ReadRows(),cp.ReadRows(),sf.ReadRows(),cf.ReadRows()),rowCt);
            await Task.WhenAll(producers);
        }
        finally
        {
            rowDeadline.Cancel();
            try {await Task.WhenAll(producers);}catch{/* primary error already observed by compare or await */}
        }
        CheckRowHandles();AssertScopes();
        phase?.Invoke("dts-recheck-original-candidate-and-tools");
        await Check(original,review.Source,false,ct);await Check(candidate,review.Candidate,true,ct);
        if(await Hash(ffmpeg,ct)!=review.FfmpegSha256||await Hash(ffprobe,ct)!=review.FfprobeSha256)
            throw new IOException("Pinned DTS diagnostic tools changed.");
        AssertScopes();
        return evidence;
    }
}
