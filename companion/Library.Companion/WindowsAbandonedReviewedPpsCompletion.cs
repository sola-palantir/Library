using Library.Execution;

namespace Library.Companion;

public sealed partial class WindowsHevcUnspecifiedOutputInspector
{
    // Explicit staging-only recovery. A separate approval of the exact prior
    // read-only evidence is required; never invent a historical worker result,
    // encoder metrics, terminal receipt, catalog action or archive authority.
    public async Task<AbandonedReviewedPpsCompletionEvidence> CompleteAbandonedReviewedPpsAsync(
        AbandonedReviewedPpsCompletionReview input,AbandonedReviewedPpsRecoveryEvidence approvedRecovery,
        IReadOnlySet<string> approvals,bool reconcileOnly,CancellationToken cancellation,
        Action<string>? phase=null,Action<string>? checkpoint=null)
    {
        if(!OperatingSystem.IsWindows()||!Environment.Is64BitProcess)
            throw new PlatformNotSupportedException("Abandoned native staging completion requires Windows x64.");
        var (review,prior,reviewSha)=AbandonedReviewedPpsCompletionPolicy.Validate(input,approvedRecovery,approvals);
        var historical=review.RecoveryReview;
        var (recoveryReview,sourceProof,recoverySha)=ValidateAbandonedRecoveryReview(historical,prior.SourceProof,
            new HashSet<string>(StringComparer.Ordinal){prior.ReviewSha256});
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromHours(12));
        return await WithAbandonedPinnedAsync(recoveryReview,sourceProof,recoverySha,deadline.Token,
            (pinned,ct)=>CompletePinnedAbandonedAsync(pinned,review,prior,reviewSha,reconcileOnly,ct,phase,checkpoint));
    }

    private async Task<AbandonedReviewedPpsCompletionEvidence> CompletePinnedAbandonedAsync(
        AbandonedPinnedContext pinned,AbandonedReviewedPpsCompletionReview review,
        AbandonedReviewedPpsRecoveryEvidence prior,string reviewSha,bool reconcileOnly,CancellationToken ct,
        Action<string>? phase,Action<string>? checkpoint)
    {
        var historical=pinned.Review;
        var command=historical.HistoricalCommand;
        var stage=pinned.Stage;var state=pinned.State;
        NativeCandidatePathBudget.ValidateWorkerPaths(state.Root,stage.Root);
        string prefix=ReviewedPpsCandidatePolicy.JournalPrefix+command.JobId+".recovery-";
        string intentName=prefix+"intent.json",verifiedName=prefix+"verified.json",completedName=prefix+"completed.json";
        string partialName=historical.Candidate.RelativePath,finalName=ReviewedPpsCandidatePolicy.Destination(command);
        var expectedIntent=AbandonedReviewedPpsCompletionPolicy.CreateIntent(review,reviewSha);
        const int MaximumLineageBytes=262144;
        var writer=new WorkerJournal(state);
        // Keep every existing/newly written lineage record pinned through
        // native verification and publication. Never overwrite, repair or
        // discard a torn checkpoint. Existing legacy intent remains pinned in
        // the common historical context and is never written by this method.
        Dictionary<string,(FileStream File,byte[] Bytes,FileObservation Observation)> lineage=new(StringComparer.Ordinal);
        bool Exists(Scope scope,string name)
        {
            // Resolve refuses reparse paths. Enumerating exact names catches
            // directory and case-variant collisions even when File.Exists fails.
            _=scope.Resolve(name);
            var names=Directory.EnumerateFileSystemEntries(scope.Root).Select(Path.GetFileName)
                .Where(n=>string.Equals(n,name,StringComparison.OrdinalIgnoreCase)).ToArray();
            ReceiptRequire(names.Length<=1&&(names.Length==0||names[0]==name),"ambiguous recovery path");
            return names.Length==1;
        }
        T? Read<T>(string name) where T:class
        {
            if(!Exists(state,name))return null;
            var f=state.Read(name);
            try
            {
                var observation=WindowsPublication.Observe(f,true);
                byte[] bytes=ReceiptReadBytes(f,MaximumLineageBytes);
                var record=ReceiptParseCanonical<T>(bytes);
                lineage.Add(name,(f,bytes,observation));
                return record;
            }
            catch{f.Dispose();throw;}
        }
        void AssertLineage()
        {
            pinned.AssertPinned();
            string[] names=Directory.EnumerateFileSystemEntries(state.Root)
                .Select(Path.GetFileName).Where(n=>n is not null&&n.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))
                .Select(n=>n!).ToArray();
            ReceiptRequire(names.Length==lineage.Count&&names.ToHashSet(StringComparer.Ordinal).SetEquals(lineage.Keys),
                "unexpected, torn or changed recovery lineage");
            foreach(var pair in lineage)
            {
                var entry=pair.Value;
                state.AssertPinnedRead(pair.Key,entry.File);
                ReceiptRequire(WindowsPublication.Observe(entry.File,true)==entry.Observation&&
                    entry.Bytes.AsSpan().SequenceEqual(ReceiptReadBytes(entry.File,MaximumLineageBytes)),
                    "pinned recovery checkpoint changed");
            }
        }
        T Write<T>(string name,T value) where T:class
        {
            AssertLineage();ct.ThrowIfCancellationRequested();
            ReceiptRequire(!Exists(state,name)&&System.Text.Encoding.UTF8.GetByteCount(ExecutionContract.Serialize(value))<=MaximumLineageBytes,
                "new bounded recovery checkpoint required");
            writer.Write(name,value);
            var stored=Read<T>(name);
            ReceiptRequire(stored is not null&&ExecutionContract.Serialize(stored)==ExecutionContract.Serialize(value),
                "new recovery checkpoint reopened with different bytes");
            AssertLineage();
            return stored;
        }
        try
        {
            var intent=Read<AbandonedReviewedPpsCompletionIntent>(intentName);
            var verified=Read<AbandonedReviewedPpsCompletionVerified>(verifiedName);
            var completed=Read<AbandonedReviewedPpsCompletionEvidence>(completedName);
            AssertLineage();
            string mode=AbandonedReviewedPpsCompletionPolicy.Classify(expectedIntent,intent,verified,completed,prior,
                Exists(stage,partialName),Exists(stage,finalName),false);
            ReceiptRequire(reconcileOnly?mode!="new-partial":mode=="new-partial",
                "explicit fresh/reconcile choice differs from exact recovery lineage");
            if(mode is "new-partial" or "resume-partial" or "verified-partial")
            {
                // Acquire exact existing native reservation; no creation of a
                // candidate file, no write of media bytes. Exclusive handle is
                // held through fresh native proof, durable checkpoint and rename.
                using(var candidate=WindowsPublication.Open(stage,partialName,true))
                {
                    void AssertCandidate()
                    {
                        AssertLineage();
                        WindowsPublication.AssertReserved(stage,partialName,candidate);
                        ReceiptRequire(Exists(stage,partialName)&&!Exists(stage,finalName),
                            "candidate partial/final state changed");
                    }
                    var (fresh,output)=await VerifyAbandonedPinnedAsync(pinned,candidate,historical.Candidate,
                        false,AssertCandidate,phase,ct);
                    var evidence=RecoveryEvidence(pinned,fresh,output);
                    var freshVerified=AbandonedReviewedPpsCompletionPolicy.VerifyPartial(expectedIntent,prior,evidence);
                    if(intent is null)
                    {
                        intent=Write(intentName,expectedIntent);
                        checkpoint?.Invoke("recovery-intent");
                    }
                    if(verified is null)
                    {
                        verified=Write(verifiedName,freshVerified);
                        checkpoint?.Invoke("recovery-verified");
                    }
                    else
                        ReceiptRequire(ExecutionContract.Serialize(verified)==ExecutionContract.Serialize(freshVerified),
                            "fresh partial proof differs from pinned recovery checkpoint");
                    AssertCandidate();
                    // Repeat exact source/candidate bytes check under the same
                    // reservation before staging publication. This is the sole
                    // rename; WindowsPublication refuses overwrite atomically.
                    await Check(pinned.Original,historical.HistoricalCommand.SourceReview.Review.Source,false,ct);
                    await Check(candidate,historical.Candidate,true,ct);
                    AssertCandidate();ct.ThrowIfCancellationRequested();
                    phase?.Invoke("recovery-publishing");
                    AssertCandidate();ct.ThrowIfCancellationRequested();
                    WindowsPublication.Publish(stage,candidate,finalName);
                    ReceiptRequire(WindowsPublication.Observe(candidate,true)==historical.Candidate.Observation,
                        "renamed staging candidate identity changed");
                    checkpoint?.Invoke("recovery-published");
                }
            }
            // A final path can be inspected only after the actual durable
            // verified checkpoint exists, whether newly staged or explicitly
            // reconciled. Re-prove from exact final path on a read-only handle;
            // path-dependent hashes are independently reconstructed and compared.
            ReceiptRequire(intent is not null&&verified is not null&&
                !Exists(stage,partialName)&&Exists(stage,finalName),"verified recovery final path required");
            var final=historical.Candidate with{RelativePath=finalName};
            using var finalFile=stage.Read(finalName);
            void AssertFinal()
            {
                AssertLineage();
                stage.AssertPinnedRead(finalName,finalFile);
                ReceiptRequire(!Exists(stage,partialName)&&Exists(stage,finalName),"recovery final/partial state changed");
            }
            var (finalSource,finalOutput)=await VerifyAbandonedPinnedAsync(pinned,finalFile,final,true,AssertFinal,phase,ct);
            ReceiptRequire(ExecutionContract.Serialize(finalSource)==ExecutionContract.Serialize(prior.SourceProof),
                "final-path fresh source proof differs from historical approval");
            var result=AbandonedReviewedPpsCompletionPolicy.Complete(intent,verified,prior,finalOutput);
            AssertFinal();ct.ThrowIfCancellationRequested();
            if(completed is null)
            {
                completed=Write(completedName,result);
                checkpoint?.Invoke("recovery-completed");
            }
            else
                ReceiptRequire(ExecutionContract.Serialize(completed)==ExecutionContract.Serialize(result),
                    "fresh final-path proof differs from existing recovery completion");
            AssertFinal();ct.ThrowIfCancellationRequested();
            return completed;
        }
        finally{foreach(var record in lineage.Values)record.File.Dispose();}
    }
}
