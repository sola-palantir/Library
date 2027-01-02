using System.Net;
using System.Text.Json;
using Library.Execution;
using Library.Manager;

internal static partial class NativeReceiptQualification
{
    // Test-only generated ordinary installation. The exact product wizard
    // runs unchanged through the same interaction seam used by the generated
    // native source wizard. Manual browser action is represented by a real
    // local HTTP approval on the actual ordinary catalog, not a direct DB
    // write, mocked acknowledgement, or bypass to the native publisher.
    sealed class InventedPromotionInteraction(string stagingReview,string historicalPlan,string destination,string scratch,
        Func<int,string,bool> consent,CancellationToken cancellation):IPromotionWizardInteraction
    {
        readonly Queue<string> files=new([stagingReview,historicalPlan]);
        readonly Queue<string> folders=new([destination,scratch]);
        internal int Approvals{get;private set;}
        internal List<string> Operations{get;}=[];
        internal List<string> Notices{get;}=[];
        public bool Confirm(string text)
        {cancellation.ThrowIfCancellationRequested();return consent(++Approvals,text);}
        public string? File(string title)=>files.Dequeue();
        public string? Folder(string title)=>folders.Dequeue();
        public ICandidateWizardProgress Progress(string operation,string detail)
        {Operations.Add(operation);return new ProgressOnly(cancellation);}
        public void Info(string text)=>Notices.Add(text);
        sealed class ProgressOnly(CancellationToken cancellation):ICandidateWizardProgress
        {public bool Cancelled=>cancellation.IsCancellationRequested;public void Line(string text){}public void Dispose(){}}
    }

    sealed class InventedPromotionCancelInteraction(string workspace,Func<int,string,bool> consent,CancellationToken cancellation):IPromotionWizardInteraction
    {
        internal int Approvals{get;private set;}
        internal int Operations{get;private set;}
        internal List<string> Notices{get;}=[];
        bool folderChosen;
        public bool Confirm(string text){cancellation.ThrowIfCancellationRequested();return consent(++Approvals,text);}
        public string? File(string title)=>throw new InvalidDataException("No file selection expected.");
        public string? Folder(string title){Require(!folderChosen,"Repeated retained namespace selection.");folderChosen=true;return workspace;}
        public ICandidateWizardProgress Progress(string operation,string detail){Operations++;return new CancelProgress(cancellation);}
        public void Info(string text)=>Notices.Add(text);
        sealed class CancelProgress(CancellationToken cancellation):ICandidateWizardProgress
        {public bool Cancelled=>cancellation.IsCancellationRequested;public void Line(string text){}public void Dispose(){}}
    }

    static async Task<JsonElement> QualifyOrdinaryPromotionFromCandidate(string manager,string scratch,string source,
        Dictionary<string,string> sourceFiles,long copyId,JsonElement native,JsonElement beforeCatalog,string expectedReviewAccessSha,HttpClient client,CancellationToken ct,bool cancelBeforeStart=false,bool rendered=false)
    {
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException("Windows invented installed promotion only.");
        Require(Environment.Is64BitProcess&&
            native.GetProperty("passed").GetBoolean()&&native.GetProperty("ordinary").GetBoolean()&&
            native.GetProperty("cleanContainedStop").GetBoolean()&&!native.GetProperty("archiveEligible").GetBoolean()&&
            !native.GetProperty("executable").GetBoolean(),"Only actual generated cleanly stopped ordinary signed candidate may promote.");
        string historicalPlan=Text(native,"planPath"),parent=Path.GetDirectoryName(historicalPlan)!;
        var plan=ManagedCandidateAppPlanContract.ReadApproved(historicalPlan,Text(native,"planSha256"));
        var staged=native.GetProperty("candidate").Deserialize<WorkerSource>(ExecutionContract.Json)!;
        var stagingReview=native.GetProperty("stagingReview").Deserialize<CatalogStagingReview>(ExecutionContract.Json)!;
        string reviewSha=Digest(stagingReview);
        Require(reviewSha==Text(native,"stagingReviewSha256")&&stagingReview.QueueInstanceId==Text(native,"queueInstanceId")&&
            stagingReview.SignedReceiptSha256==Text(native,"terminalReceiptSha256")&&stagingReview.JobId==plan.Command.JobId&&
            plan.Command.SourceReview.Review.SourceCopyId==copyId&&beforeCatalog.GetProperty("total").GetInt32()==1,
            "Exact actual staging-review projection differs.");
        CatalogStagingReviewContract.MatchPlan(stagingReview,plan);
        string reviewPath=Path.Combine(scratch,CatalogStagingReviewContract.FileName(reviewSha));
        if(rendered)File.Copy(Path.Combine(scratch,"rendered-staging-review.json"),reviewPath,overwrite:false);
        else WriteNew(reviewPath,ExecutionContract.Serialize(stagingReview));
        Require(Hash(reviewPath)==reviewSha,"Retained exact exported staging review differs.");
        string stage=Path.Combine(parent,"invocation","receipt-worker-stage"),workerState=Path.Combine(parent,"invocation","receipt-worker-state");
        string controller=Path.Combine(parent,"controller-state"),witness=Path.Combine(parent,"admin-witness");
        var stageFiles=Files(stage);var workerFiles=Files(workerState);var controllerFiles=Files(controller);var witnessFiles=Files(witness);
        Require(stageFiles.Count==1&&stageFiles[staged.RelativePath]==staged.Sha256&&Same(sourceFiles,Files(source)),"Actual retained staging/source differs.");
        string library=Directory.CreateDirectory(Path.Combine(scratch,"promotion-library")).FullName;
        string metadata=Path.Combine(Path.GetDirectoryName(scratch)!,"promotion-evidence-"+Id());
        Require(!Directory.Exists(metadata)&&!File.Exists(metadata),"Fresh supported promotion evidence parent required.");
        CatalogPromotionPathBudget.ValidateNewWorkspace(library,metadata);
        Directory.CreateDirectory(metadata);
        string longLibrary=Path.Combine(scratch,new string('x',Math.Max(1,CatalogPromotionPathBudget.MaximumDestinationRootCharacters-scratch.Length)));
        string longMetadata=Path.Combine(scratch,"too-deep-promotion-evidence");
        if(longMetadata.Length<=CatalogPromotionPathBudget.MaximumEvidenceParentCharacters)
            longMetadata=Path.Combine(longMetadata,new string('y',Math.Max(1,CatalogPromotionPathBudget.MaximumEvidenceParentCharacters-longMetadata.Length)));
        Require(longLibrary.Length>CatalogPromotionPathBudget.MaximumDestinationRootCharacters&&longLibrary.Length<240&&
            longMetadata.Length>CatalogPromotionPathBudget.MaximumEvidenceParentCharacters&&!Directory.Exists(longLibrary)&&!Directory.Exists(longMetadata),
            "Fresh unsupported promotion fixture roots required.");
        Directory.CreateDirectory(longLibrary);Directory.CreateDirectory(longMetadata);
        string route="/api/media/candidate-promotion/"+copyId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        async Task<(HttpStatusCode Code,JsonElement Body)> Http(HttpMethod method,string path,object? body=null)
        {
            using var request=new HttpRequestMessage(method,path);
            if(body is not null)request.Content=new StringContent(ExecutionContract.Serialize(body),Utf8,"application/json");
            using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);
            using var stream=await response.Content.ReadAsStreamAsync(ct);var raw=await ReviewBounded(stream,2*1024*1024,ct);
            JsonElement result=default;
            if(raw.Length>0)
            {
                try{using var doc=JsonDocument.Parse(raw,new JsonDocumentOptions{AllowDuplicateProperties=false,MaxDepth=64});result=doc.RootElement.Clone();}
                catch(JsonException)when(!response.IsSuccessStatusCode){}
            }
            return(response.StatusCode,result);
        }
        async Task<JsonElement> Get(string path)
        {var result=await Http(HttpMethod.Get,path);Require(result.Code==HttpStatusCode.OK,"Actual generated ordinary promotion read refused.");return result.Body;}
        string Workspace()
        {
            var dirs=Directory.GetDirectories(metadata);
            Require(dirs.Length==1&&!Directory.EnumerateFiles(metadata).Any()&&ReviewNamed(dirs[0],RecoveryPinnedNamespace.PromotionWorkspacePrefix),
                "Exact one fresh generated promotion evidence namespace required.");return dirs[0];
        }
        string Artifact(string name)=>Path.Combine(Workspace(),"review",name);
        T Exact<T>(string path,int maximum)where T:class
        {
            using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            Require(file.Length>0&&file.Length<=maximum,"Generated exact metadata bound exceeded.");
            var raw=new byte[checked((int)file.Length)];file.ReadExactly(raw);
            return CatalogPromotionProvisionContract.Parse<T>(raw,maximum);
        }
        CatalogPromotionAdminReview? review=null;CatalogPromotionProvisionAuthority? authority=null;CatalogPromotionAdminReceipt? receipt=null;
        JsonElement browserApproval=default,renderedApproval=default,renderedOutcome=default;bool wrongDigestRefused=false,duplicateApprovalRefused=false,notRegisteredBeforeImport=false,directOrdinaryCompletionRefused=false;
        Require((await Http(HttpMethod.Get,route)).Code==HttpStatusCode.NotFound,"Ordinary promotion must not be enabled before exact local provision.");
        async Task RefuseUnsupported(string destination,string evidence)
        {
            var interaction=new InventedPromotionInteraction(reviewPath,historicalPlan,destination,evidence,(step,text)=>
                step==1&&text.Contains("stopped, signed staging candidate",StringComparison.Ordinal),ct);
            bool refused=false;
            try{InstalledPromotionWizard.PrepareAndPublish(manager,interaction);}
            catch(NativeCandidatePathBudgetException){refused=true;}
            Require(refused&&interaction.Approvals==1&&interaction.Operations.Count==0&&
                !Directory.EnumerateFileSystemEntries(destination).Any()&&!Directory.EnumerateFileSystemEntries(evidence).Any()&&
                (await Http(HttpMethod.Get,route)).Code==HttpStatusCode.NotFound&&Same(sourceFiles,Files(source))&&Same(stageFiles,Files(stage))&&
                Same(workerFiles,Files(workerState))&&Same(controllerFiles,Files(controller))&&Same(witnessFiles,Files(witness)),
                "Unsupported ordinary promotion path must refuse before local evidence approval, catalog provision, native admission or output.");
        }
        await RefuseUnsupported(longLibrary,metadata);
        await RefuseUnsupported(library,longMetadata);
        bool Consent(int step,string text)
        {
            ct.ThrowIfCancellationRequested();
            Require(step is >=1 and <=5,"Unexpected local generated promotion approval.");
            if(step==1)return text.Contains("stopped, signed staging candidate",StringComparison.Ordinal);
            if(step==2)
                return text.Contains(reviewSha,StringComparison.Ordinal)&&text.Contains(stagingReview.ApprovedCandidatePlanSha256,StringComparison.Ordinal)&&
                    text.Contains(library,StringComparison.Ordinal)&&!Directory.EnumerateFileSystemEntries(metadata).Any()&&!Directory.EnumerateFileSystemEntries(library).Any();
            if(step==3)
            {
                review=Exact<CatalogPromotionAdminReview>(Artifact(InstalledPromotionWizard.ReviewFile),InstalledPromotionWizard.MaximumReviewBytes);
                var history=Exact<CatalogPromotionHistory>(Artifact(InstalledPromotionWizard.HistoryFile),CatalogCandidatePromotionContract.MaximumHistoryBytes);
                CatalogStagingReviewContract.MatchHistory(stagingReview,history);
                Require(Digest(history)==review.HistorySha256&&review.CopyPlan.LibraryRoot==library&&review.Plan.Staged==staged&&
                    review.Plan.LibraryRootId==CatalogPromotionProvisionContract.LibraryRootId(library)&&text.Contains(review.PlanSha256,StringComparison.Ordinal)&&
                    text.Contains(Digest(review),StringComparison.Ordinal)&&text.Contains(review.Plan.PublisherKeySha256,StringComparison.Ordinal)&&
                    Http(HttpMethod.Get,route).GetAwaiter().GetResult().Code==HttpStatusCode.NotFound&&!Directory.EnumerateFileSystemEntries(library).Any(),
                    "Local review must precede protected catalog provision and publication.");
                return true;
            }
            Require(review is not null,"Exact generated local review missing.");
            if(step==4)
            {
                authority=Exact<CatalogPromotionProvisionAuthority>(Artifact(InstalledPromotionWizard.AuthorityFile),8192);
                Require(authority.PlanSha256==review.PlanSha256&&authority.ReviewAccessRequestSha256==expectedReviewAccessSha&&authority.DestinationBindingSha256==Digest(
                    CatalogPromotionProvisionContract.Destination(review.Plan,review.PlanSha256,library))&&
                    text.Contains(review.PlanSha256,StringComparison.Ordinal)&&text.Contains("ONE native copy",StringComparison.Ordinal)&&
                    !Directory.EnumerateFileSystemEntries(library).Any(),"Exact public protected provision must precede actual copy.");
                var view=Get(route).GetAwaiter().GetResult();
                Require(Text(view,"status")=="review"&&view.GetProperty("revision").GetInt32()==0&&view.GetProperty("approvalAllowed").GetBoolean()&&
                    Text(view,"planSha256")==review.PlanSha256&&Text(view,"reviewAccessRequestSha256")==expectedReviewAccessSha&&Text(view.GetProperty("destination"),"rootId")==review.Plan.LibraryRootId&&
                    Text(view.GetProperty("destination"),"relativePath")==review.Plan.Destination&&
                    !view.GetRawText().Contains(JsonSerializer.Serialize(library)[1..^1],StringComparison.OrdinalIgnoreCase)&&
                    !view.GetRawText().Contains("windowsPath",StringComparison.OrdinalIgnoreCase)&&!view.GetRawText().Contains("publisherPublicKeySpki",StringComparison.OrdinalIgnoreCase)&&
                    !view.GetRawText().Contains(review.PublisherPublicKeySpki,StringComparison.Ordinal),
                    "Actual browser projection is not exact reviewed plan or leaked local path/key.");
                wrongDigestRefused=Http(HttpMethod.Post,route+"/approve",new{planSha256=new string('f',64),expectedRevision=0}).GetAwaiter().GetResult().Code==HttpStatusCode.Conflict;
                if(rendered)
                {
                    renderedApproval=RenderedBrowser(scratch,"promotion-approve",client.BaseAddress!.Port,new{copyId,
                        planSha=review.PlanSha256,destination=review.Plan.LibraryRootId+" / "+review.Plan.Destination},ct).GetAwaiter().GetResult();
                    Require(renderedApproval.GetProperty("approved").GetBoolean()&&renderedApproval.GetProperty("mutationCount").GetInt32()==1,
                        "Actual rendered promotion approval refused.");
                    browserApproval=Get(route).GetAwaiter().GetResult();
                }
                else
                {
                    var approved=Http(HttpMethod.Post,route+"/approve",new{planSha256=review.PlanSha256,expectedRevision=0}).GetAwaiter().GetResult();
                    Require(approved.Code==HttpStatusCode.OK,"Exact separate ordinary HTTP approval refused.");
                    browserApproval=approved.Body;
                }
                Require(wrongDigestRefused&&Text(browserApproval,"status")=="approved"&&
                    browserApproval.GetProperty("revision").GetInt32()==1&&!browserApproval.GetProperty("approvalAllowed").GetBoolean(),
                    "Exact actual separate ordinary browser approval refused.");
                duplicateApprovalRefused=Http(HttpMethod.Post,route+"/approve",new{planSha256=review.PlanSha256,expectedRevision=0}).GetAwaiter().GetResult().Code==HttpStatusCode.Conflict;
                Require(duplicateApprovalRefused&&!Directory.EnumerateFileSystemEntries(library).Any(),"Duplicate approval accepted or copy started before local consent.");
                return !cancelBeforeStart; // Separate actual local decline; ephemeral publisher is discarded.
            }
            Require(authority is not null,"Exact generated protected authority missing.");
            receipt=Exact<CatalogPromotionAdminReceipt>(Path.Combine(Workspace(),"receipt",CatalogPromotionAdminService.ReceiptFile),256*1024);
            CatalogPromotionAdminService.MatchReceipt(receipt,review,Digest(review),Digest(authority),authority);
            var localAdmission=Exact<CatalogPromotionLocalAdmissionEvidence>(Artifact(InstalledPromotionWizard.NativeStartFile),65536);
            CatalogPromotionNativeAdmissionContract.ValidateReceipt(localAdmission.Request,localAdmission.Receipt,ordinaryCrossClock:true);
            Require(ExecutionContract.Serialize(localAdmission.Request)==ExecutionContract.Serialize(receipt.NativeAdmissionRequest)&&
                localAdmission.Receipt==receipt.NativeAdmission&&localAdmission.Receipt.ReviewAccessRequestSha256==expectedReviewAccessSha&&
                localAdmission.Receipt.Action==CatalogPromotionNativeAdmissionContract.Start,"Exact local pre-copy durable native admission differs from signed receipt.");
            string final=Path.Combine(library,review.Plan.Destination);
            var before=Get("/api/catalog").GetAwaiter().GetResult();
            var approvedRow=Get(route).GetAwaiter().GetResult();
            notRegisteredBeforeImport=before.GetRawText()==beforeCatalog.GetRawText()&&Text(approvedRow,"status")=="approved"&&
                (!approvedRow.TryGetProperty("outputCopyId",out var outputCopy)||outputCopy.ValueKind==JsonValueKind.Null)&&
                (!approvedRow.TryGetProperty("outputAssetId",out var outputAsset)||outputAsset.ValueKind==JsonValueKind.Null)&&
                Text(approvedRow,"nativeAdmissionState")==CatalogPromotionNativeAdmissionContract.Start&&
                Text(approvedRow,"nativeAdmissionReceiptSha256")==Digest(localAdmission.Receipt);
            Require(notRegisteredBeforeImport&&text.Contains(Digest(receipt),StringComparison.Ordinal)&&
                Hash(final)==staged.Sha256&&Same(stageFiles,Files(stage))&&Same(sourceFiles,Files(source)),
                "Signed distinct publication must remain unregistered until separate explicit local import.");
            // Actual public HTTP must refuse even this authentic signed
            // publication before the separate Manager-pinned readback.
            directOrdinaryCompletionRefused=Http(HttpMethod.Post,route+"/complete",receipt.SignedPublication).GetAwaiter().GetResult().Code==HttpStatusCode.Conflict;
            Require(directOrdinaryCompletionRefused&&Get("/api/catalog").GetAwaiter().GetResult().GetRawText()==beforeCatalog.GetRawText()&&
                Get(route).GetAwaiter().GetResult().GetRawText()==approvedRow.GetRawText(),
                "Authentic signed receipt illegally registered through ordinary HTTP or changed durable approval.");
            return true;
        }
        var interaction=new InventedPromotionInteraction(reviewPath,historicalPlan,library,metadata,Consent,ct);
        InstalledPromotionWizard.PrepareAndPublish(manager,interaction);
        if(cancelBeforeStart)
        {
            Require(interaction.Approvals==4&&interaction.Operations.Count==2&&interaction.Notices.Count==1&&
                interaction.Notices[0].Contains("no local copy was authorized",StringComparison.Ordinal)&&
                review is not null&&authority is not null&&receipt is null&&wrongDigestRefused&&duplicateApprovalRefused&&
                browserApproval.ValueKind==JsonValueKind.Object,"Actual native publication must be declined before separate cancellation wizard.");
            string workspace=Workspace(),journal=Path.Combine(workspace,"journal"),receipts=Path.Combine(workspace,"receipt");
            void Untouched()
            {
                Require(!Directory.EnumerateFileSystemEntries(library).Any()&&!Directory.EnumerateFileSystemEntries(journal).Any()&&
                    !Directory.EnumerateFileSystemEntries(receipts).Any()&&!File.Exists(Artifact(InstalledPromotionWizard.NativeStartFile))&&
                    Same(sourceFiles,Files(source))&&Same(stageFiles,Files(stage))&&Same(workerFiles,Files(workerState))&&
                    Same(controllerFiles,Files(controller))&&Same(witnessFiles,Files(witness)),
                    "Cancelled-before-start qualification changed a protected file or created publication evidence.");
            }
            Untouched();
            var held=await Get("/api/export");var heldLeases=held.GetProperty("processingLeases").EnumerateArray().ToArray();
            Require(heldLeases.Length==1&&Text(heldLeases[0],"jobId")==review.Plan.PromotionId&&
                heldLeases[0].GetProperty("sourceAssetId").GetInt64()==review.History.Selection.AssetId&&
                (await Get("/api/deployment/readiness")).GetProperty("unresolvedPromotions").GetInt32()==1,
                "Actual separately approved promotion must own exactly one durable source reservation before cancellation.");
            var cancelUi=new InventedPromotionCancelInteraction(workspace,(step,text)=>step switch
            {
                1=>text.Contains("permanent no-start cancellation",StringComparison.Ordinal),
                2=>text.Contains(Digest(authority),StringComparison.Ordinal)&&text.Contains(review.PlanSha256,StringComparison.Ordinal)&&
                    text.Contains("no native start was ever admitted",StringComparison.Ordinal),
                _=>false
            },ct);
            InstalledPromotionWizard.CancelRetained(manager,cancelUi);
            Require(cancelUi.Approvals==2&&cancelUi.Operations==1&&cancelUi.Notices.Count==1&&
                cancelUi.Notices[0].Contains("processing reservation was released",StringComparison.Ordinal),
                "Actual separate cancellation wizard did not complete its two independent confirmations.");
            var evidence=Exact<CatalogPromotionLocalAdmissionEvidence>(Artifact(InstalledPromotionWizard.CancelFile),65536);
            CatalogPromotionNativeAdmissionContract.ValidateReceipt(evidence.Request,evidence.Receipt,ordinaryCrossClock:true);
            Require(evidence.Request.Action==CatalogPromotionNativeAdmissionContract.Cancel&&evidence.Receipt.ReviewAccessRequestSha256==expectedReviewAccessSha&&
                evidence.Request.Authority==authority&&evidence.Request.Original==review.Plan.Original&&evidence.Request.Staged==review.Plan.Staged&&
                evidence.Receipt.ReviewSha256==Digest(review)&&cancelUi.Notices[0].Contains(Digest(evidence.Receipt),StringComparison.Ordinal),
                "Exact retained no-start receipt differs from independently reviewed candidate.");
            Untouched();
            var cancelled=(await Get(route)).Deserialize<PromotionCatalogView>(ExecutionContract.Json)!;
            CatalogPromotionAdminService.MatchCancellationView(cancelled,review,expectedReviewAccessSha,Digest(evidence.Receipt));
            var settled=await Get("/api/export");
            var audits=settled.GetProperty("history").EnumerateArray().Where(x=>Text(x,"action")=="catalog-candidate-promotion-native-cancelled-before-start").ToArray();
            Require(audits.Length==1&&!settled.GetProperty("history").EnumerateArray().Any(x=>Text(x,"action") is
                    "catalog-candidate-promotion-native-started" or "catalog-candidate-promotion-completed")&&
                !settled.GetProperty("processingLeases").EnumerateArray().Any()&&!settled.GetProperty("derivedAssets").EnumerateArray().Any(),
                "Actual durable cancellation must preserve exactly one terminal audit and release only its reservation.");
            using var cancelAuditDoc=JsonDocument.Parse(Text(audits[0],"detail"));var detail=cancelAuditDoc.RootElement;
            Require(Text(detail,"promotionId")==review.Plan.PromotionId&&Text(detail,"receiptSha256")==Digest(evidence.Receipt)&&
                Text(detail,"reviewAccessRequestSha256")==expectedReviewAccessSha&&Text(detail,"requestSha256")==Digest(evidence.Request),
                "Actual cancellation audit differs from retained exact request and receipt.");
            var readiness=await Get("/api/deployment/readiness");
            Require(readiness.GetProperty("ready").GetBoolean()&&!readiness.GetProperty("paused").GetBoolean()&&
                readiness.GetProperty("activeJobs").GetInt32()==0&&readiness.GetProperty("unresolvedPromotions").GetInt32()==0,
                "Actual cancellation must leave Ready ordinary maintenance preflight unblocked.");
            var metadataBefore=Files(Path.Combine(workspace,"review"));
            bool repeatedWizardRefused=false;
            try{InstalledPromotionWizard.CancelRetained(manager,new InventedPromotionCancelInteraction(workspace,(_,_)=>true,ct));}
            catch(IOException){repeatedWizardRefused=true;}catch(InvalidDataException){repeatedWizardRefused=true;}
            Require(repeatedWizardRefused,"Cancelled approval must never admit another wizard cancellation.");
            var repeatApproval=await Http(HttpMethod.Post,route+"/approve",new{planSha256=review.PlanSha256,expectedRevision=0});
            Require(repeatApproval.Code==HttpStatusCode.Conflict,"Cancelled approval must not reopen.");
            bool startRefused=false;CatalogPromotionNativeAdmissionReceipt replay;
            using(var state=new StateStore(InstalledCandidateWizard.InstalledHome(manager),requireExistingLease:true))
            {
                var release=state.Read()!.Candidate;
                var owned=DockerPromotionProvisioner.Inspect(state.Installation,release);
                new DockerRuntime(state.Installation).VerifyMaintenancePreflight(release);
                // Actual immutable admin replay is historical-only; exact receipt must be identical.
                replay=await DockerPromotionProvisioner.AdmitAsync(owned,evidence.Request,ct);
                try{_=await DockerPromotionProvisioner.AdmitAsync(owned,evidence.Request with{Action=CatalogPromotionNativeAdmissionContract.Start},ct);}
                catch(InvalidDataException ex)when(ex.Message.Contains("trusted fixed native admission refused or uncertain",StringComparison.Ordinal)){startRefused=true;}
            }
            Require(replay==evidence.Receipt&&startRefused&&Same(metadataBefore,Files(Path.Combine(workspace,"review")))&&
                (await Get("/api/catalog")).GetRawText()==beforeCatalog.GetRawText(),
                "Historical exact readback or new-start refusal changed cancellation evidence or catalog.");
            var finalView=(await Get(route)).Deserialize<PromotionCatalogView>(ExecutionContract.Json)!;
            CatalogPromotionAdminService.MatchCancellationView(finalView,review,expectedReviewAccessSha,Digest(evidence.Receipt));
            var after=await Get("/api/export");
            Require(after.GetProperty("history").GetRawText()==settled.GetProperty("history").GetRawText()&&
                !after.GetProperty("processingLeases").EnumerateArray().Any()&&!after.GetProperty("derivedAssets").EnumerateArray().Any(),
                "Replay and start refusal must not mutate durable audit, reservations, or derived copies.");
            Untouched();
            if(rendered)
            {
                renderedOutcome=await RenderedBrowser(scratch,"promotion-cancelled",client.BaseAddress!.Port,new{copyId,
                    planSha=review.PlanSha256,destination=review.Plan.LibraryRootId+" / "+review.Plan.Destination},ct);
                Require(renderedOutcome.GetProperty("cancelled").GetBoolean()&&renderedOutcome.GetProperty("mutationCount").GetInt32()==0,
                    "Rendered cancellation disposition differs.");
            }
            return JsonSerializer.SerializeToElement(new{
                passed=true,syntheticOnly=true,actualOrdinaryCatalog=true,actualPromotionWizard=true,actualProtectedProvision=true,
                longDestinationRefusedBeforeApproval=true,longEvidenceParentRefusedBeforeApproval=true,
                projectedLongDestinationCharacters=CatalogPromotionPathBudget.LongestDestinationPathCharacters(longLibrary),projectedLongEvidenceCharacters=CatalogPromotionPathBudget.LongestEvidencePathCharacters(longMetadata),
                projectedSupportedDestinationCharacters=CatalogPromotionPathBudget.LongestDestinationPathCharacters(library),projectedSupportedEvidenceCharacters=CatalogPromotionPathBudget.LongestEvidencePathCharacters(metadata),
                actualLongestEvidencePathCharacters=Directory.EnumerateFiles(Workspace(),"*",SearchOption.AllDirectories).Max(x=>x.Length),
                actualBrowserApprovalHttp=true,renderedApproval=rendered?renderedApproval:(JsonElement?)null,renderedOutcome=rendered?renderedOutcome:(JsonElement?)null,actualCancelWizard=true,actualNoStartCancellation=true,localPublicationDeclined=true,
                exactSourceReservationReleased=true,immutableTombstone=true,maintenanceReady=true,actualNativePublication=false,actualSignedImport=false,
                historicalReplayIdentical=true,repeatedWizardRefused,startRefused,wrongDigestRefused,duplicateApprovalRefused,
                sourceUnchanged=true,stageUnchanged=true,historicalWorkerUnchanged=true,controllerUnchanged=true,witnessUnchanged=true,
                catalogUnchanged=true,emptyDestinationJournalReceipt=true,reviewSha256=Digest(review),authoritySha256=Digest(authority),
                nativeAdmissionReceiptSha256=Digest(evidence.Receipt),reviewAccessRequestSha256=expectedReviewAccessSha,
                planSha256=review.PlanSha256,evidenceRoot=workspace,archiveEligible=false,executable=false,production=false},ExecutionContract.Json);
        }
        Require(interaction.Approvals==5&&interaction.Operations.Count==4&&review is not null&&authority is not null&&receipt is not null&&
            interaction.Notices.Count==2&&interaction.Notices[1].Contains("Registered verified separate library copy",StringComparison.Ordinal)&&
            wrongDigestRefused&&duplicateApprovalRefused&&notRegisteredBeforeImport&&directOrdinaryCompletionRefused&&browserApproval.ValueKind==JsonValueKind.Object,
            "Actual installed promotion wizard did not stop after all independent consent and receipt checks.");
        var completed=(await Get(route)).Deserialize<PromotionCatalogView>(ExecutionContract.Json)!;
        CatalogPromotionAdminService.MatchView(completed,review,true,expectedReviewAccessSha,Digest(receipt.NativeAdmission!));
        var catalog=await Get("/api/catalog");
        Require(catalog.GetProperty("total").GetInt32()==2,"Actual promotion must register exactly one distinct additional copy.");
        var sourceRow=catalog.GetProperty("items").EnumerateArray().Single(x=>x.GetProperty("copy").GetProperty("id").GetInt64()==copyId);
        Require(sourceRow.GetRawText()==beforeCatalog.GetProperty("items")[0].GetRawText(),"Original catalog source changed.");
        var output=catalog.GetProperty("items").EnumerateArray().Single(x=>x.GetProperty("copy").GetProperty("id").GetInt64()==completed.OutputCopyId);
        WorkerSource published=receipt.SignedPublication.Publication.Published;
        var copy=output.GetProperty("copy");var asset=output.GetProperty("asset");
        Require(copy.GetProperty("assetId").GetInt64()==completed.OutputAssetId&&asset.GetProperty("id").GetInt64()==completed.OutputAssetId&&
            Text(copy,"role")=="library"&&Text(copy,"state")=="verified"&&Text(copy,"rootId")==published.RootId&&Text(copy,"relativePath")==published.RelativePath&&
            Text(copy,"sha256")==published.Sha256&&Text(asset,"sha256")==published.Sha256&&copy.GetProperty("bytes").GetInt64()==published.Observation.Bytes&&
            Text(copy,"fileIdentity")==published.Observation.Identity&&published.Sha256==staged.Sha256&&
            published.Observation.Identity!=staged.Observation.Identity&&published.Observation.Identity!=review.Plan.Original.Observation.Identity,
            "Actual distinct verified ordinary catalog copy differs from signed physical result.");
        // Actual ordinary immutable export, intentionally not retained in
        // full; independently verify the exact audit and derived lineage.
        var exported=await Get("/api/export");
        var lineage=exported.GetProperty("derivedAssets").EnumerateArray().Single(x=>x.GetProperty("outputAssetId").GetInt64()==completed.OutputAssetId);
        Require(Text(lineage,"kind")=="strict-native-candidate-library-copy-v1"&&Text(lineage,"jobId")==review.Plan.PromotionId&&
            lineage.GetProperty("sourceAssetId").GetInt64()==completed.SourceAssetId&&lineage.GetProperty("sourceCopyId").GetInt64()==copyId,
            "Actual independently exported derived lineage differs.");
        using var lineageDoc=JsonDocument.Parse(Text(lineage,"evidence"));var derived=lineageDoc.RootElement;
        string publicationSha=Digest(receipt.SignedPublication);
        var startAudit=exported.GetProperty("history").EnumerateArray().Where(x=>Text(x,"action")=="catalog-candidate-promotion-native-started").ToArray();
        Require(startAudit.Length==1,"Actual ordinary catalog must have exactly one native start admission audit.");
        var adminReads=exported.GetProperty("history").EnumerateArray().Where(x=>Text(x,"action")==CatalogPromotionCompletionContract.AuditAction).ToArray();
        Require(adminReads.Length==1,"Actual trusted completion must have exactly one private administrative readback audit.");
        string adminJson=Text(adminReads[0],"detail");
        var admin=CatalogPromotionProvisionContract.Parse<CatalogPromotionCompletionRequest>(Utf8.GetBytes(adminJson),CatalogPromotionCompletionContract.MaximumRequestBytes);
        Require(admin.PromotionId==review.Plan.PromotionId&&admin.Authority==authority&&admin.ApprovedLocalReceiptSha256==Digest(receipt)&&
            admin.NativeAdmissionReceiptSha256==Digest(receipt.NativeAdmission!)&&admin.SignedPublication==receipt.SignedPublication&&
            admin.Original==review.Plan.Original&&admin.Staged==review.Plan.Staged&&admin.Published==published&&admin.RegistrationOnly&&
            admin.ObservedUtc>=receipt.SignedPublication.Publication.VerifiedUtc,
            "Actual private administrative readback differs from exact retained signed receipt and original/staged/final evidence.");
        using var startDoc=JsonDocument.Parse(Text(startAudit[0],"detail"));var startDetail=startDoc.RootElement;
        Require(Text(startDetail,"promotionId")==review.Plan.PromotionId&&Text(startDetail,"receiptSha256")==Digest(receipt.NativeAdmission!)&&
            Text(startDetail,"reviewAccessRequestSha256")==expectedReviewAccessSha,"Actual immutable native start audit differs from local receipt and generation.");
        Require(Text(derived,"planSha256")==review.PlanSha256&&Text(derived,"signedPublicationSha256")==publicationSha&&
            derived.GetProperty("outputCopyId").GetInt64()==completed.OutputCopyId&&derived.GetProperty("preserveOriginal").GetBoolean()&&
            derived.GetProperty("preserveStaged").GetBoolean()&&!derived.GetProperty("archiveEligible").GetBoolean()&&
            !derived.GetProperty("executable").GetBoolean()&&!exported.GetProperty("processingLeases").EnumerateArray().Any(),
            "Actual immutable derived evidence or active lease differs.");
        var audit=exported.GetProperty("history").EnumerateArray().Where(x=>Text(x,"action")=="catalog-candidate-promotion-completed").ToArray();
        Require(audit.Length==1,"Actual ordinary catalog must have one completed promotion audit.");
        using var auditDoc=JsonDocument.Parse(Text(audit[0],"detail"));var details=auditDoc.RootElement;
        Require(Text(details,"promotionId")==review.Plan.PromotionId&&Text(details,"planSha256")==review.PlanSha256&&
            Text(details,"signedPublicationSha256")==publicationSha&&details.GetProperty("assetId").GetInt64()==completed.OutputAssetId&&
            details.GetProperty("copyId").GetInt64()==completed.OutputCopyId&&details.GetProperty("preserveOriginal").GetBoolean()&&
            details.GetProperty("preserveStaged").GetBoolean()&&!details.GetProperty("archiveEligible").GetBoolean(),"Actual ordinary promotion audit differs.");
        Require(Files(library).Count==1&&Hash(Path.Combine(library,published.RelativePath))==published.Sha256&&
            Same(stageFiles,Files(stage))&&Same(sourceFiles,Files(source))&&Same(workerFiles,Files(workerState))&&
            Same(controllerFiles,Files(controller))&&Same(witnessFiles,Files(witness)),"Promotion changed retained original/stage/history or produced an unexpected file.");
        Require((await Http(HttpMethod.Post,route+"/approve",new{planSha256=review.PlanSha256,expectedRevision=0})).Code==HttpStatusCode.Conflict,
            "Completed promotion was reopened by duplicate approval.");
        // Actual generic archive/copy guards may not create a new draft.
        Require((await Http(HttpMethod.Post,"/api/backups/preview",new{name="invented",copyIds=new[]{completed.OutputCopyId},capacityBytes=50000000000L,reserveBytes=1000000000L})).Code==HttpStatusCode.Conflict,
            "Promoted candidate became archive eligible.");
        if(rendered)
        {
            renderedOutcome=await RenderedBrowser(scratch,"promotion-completed",client.BaseAddress!.Port,new{copyId,
                planSha=review.PlanSha256,destination=review.Plan.LibraryRootId+" / "+review.Plan.Destination,
                outputAssetId=completed.OutputAssetId,outputCopyId=completed.OutputCopyId},ct);
            Require(renderedOutcome.GetProperty("registered").GetBoolean()&&renderedOutcome.GetProperty("mutationCount").GetInt32()==0,
                "Rendered registration disposition differs.");
        }
        return JsonSerializer.SerializeToElement(new{
            passed=true,syntheticOnly=true,actualOrdinaryCatalog=true,actualPromotionWizard=true,actualProtectedProvision=true,
            longDestinationRefusedBeforeApproval=true,longEvidenceParentRefusedBeforeApproval=true,
            projectedLongDestinationCharacters=CatalogPromotionPathBudget.LongestDestinationPathCharacters(longLibrary),projectedLongEvidenceCharacters=CatalogPromotionPathBudget.LongestEvidencePathCharacters(longMetadata),
            projectedSupportedDestinationCharacters=CatalogPromotionPathBudget.LongestDestinationPathCharacters(library),projectedSupportedEvidenceCharacters=CatalogPromotionPathBudget.LongestEvidencePathCharacters(metadata),
            actualLongestEvidencePathCharacters=Directory.EnumerateFiles(Workspace(),"*",SearchOption.AllDirectories).Max(x=>x.Length),
            actualBrowserApprovalHttp=true,renderedApproval=rendered?renderedApproval:(JsonElement?)null,renderedOutcome=rendered?renderedOutcome:(JsonElement?)null,actualNativeAdmission=true,sameReviewGeneration=true,actualNativePublication=true,actualSignedImport=true,actualDerivedAudit=true,actualPrivateAdminCompletion=true,directOrdinaryCompletionRefused,notRegisteredBeforeImport,
            separateApprovals=interaction.Approvals,actualOperations=interaction.Operations,wrongDigestRefused,duplicateApprovalRefused,
            sourceUnchanged=true,stageUnchanged=true,historicalWorkerUnchanged=true,controllerUnchanged=true,witnessUnchanged=true,
            reviewSha256=Digest(review),authoritySha256=Digest(authority),stagingReviewSha256=reviewSha,historySha256=review.HistorySha256,
            signedPublicationSha256=publicationSha,receiptSha256=Digest(receipt),nativeAdmissionReceiptSha256=Digest(receipt.NativeAdmission!),
            reviewAccessRequestSha256=expectedReviewAccessSha,planSha256=review.PlanSha256,adminReadbackSha256=Digest(admin),
            outputAssetId=completed.OutputAssetId,outputCopyId=completed.OutputCopyId,published,
            evidenceRoot=Workspace(),archiveEligible=false,executable=false,production=false},ExecutionContract.Json);
    }
}
