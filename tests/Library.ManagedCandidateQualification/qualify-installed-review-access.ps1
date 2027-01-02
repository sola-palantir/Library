# Hosted Windows/Docker Desktop: actual generated-only installed read-only
# access, fixed admin provisioning, DPAPI worker, native scan, revocation.
# No user source or user encoding, production, archive, or automatic renewal.
# -Renew exercises linked access; -Promote publishes; -CancelPromotion cancels before native start.
[CmdletBinding()] param(
 [Parameter(Mandatory)][string]$Package,
 [Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedCommit,
 [Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedTree,
 [Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{64}$')][string]$ApprovedQualificationManifestSha256,
 [Parameter(Mandatory)][string]$SyntheticHome,
 [Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{64}$')][string]$ApprovedReleaseManifestSha256,
 [Parameter(Mandatory)][string]$PinnedToolArchive,
 [Parameter(Mandatory)][ValidateSet("CPU","GPU")][string]$Profile,
 [Parameter(Mandatory)][string]$EvidenceRoot,
 [switch]$Renew,
 [switch]$Promote,
 [switch]$CancelPromotion,
 [switch]$RenderedBrowser
)
$ErrorActionPreference='Stop';Set-StrictMode -Version Latest
function Require([bool]$ok,[string]$detail){if(!$ok){throw $detail}}
function Sha([string]$p){(Get-FileHash -LiteralPath $p -Algorithm SHA256).Hash.ToLowerInvariant()}
Require (([int][bool]$Renew + [int][bool]$Promote + [int][bool]$CancelPromotion) -le 1) 'Choose one explicit qualification disposition'
Require ($IsWindows -and [Environment]::Is64BitProcess) 'Windows x64 invented proof only'
Require (!$RenderedBrowser -or ($Promote -or $CancelPromotion)) 'Rendered browser mode requires an explicit generated promotion or cancellation disposition'
if($RenderedBrowser){Require ((& node.exe --version) -cmatch '^v24\.\d+\.\d+$' -and $LASTEXITCODE -eq 0) 'Node 24 and installed Chrome are required for the exact packaged rendered actor'}
$Package=[IO.Path]::GetFullPath($Package);$PinnedToolArchive=[IO.Path]::GetFullPath($PinnedToolArchive);$EvidenceRoot=[IO.Path]::GetFullPath($EvidenceRoot)
$SyntheticHome=[IO.Path]::GetFullPath($SyntheticHome)
$deployment=Split-Path $SyntheticHome -Parent;$rehearsal=Split-Path $deployment -Parent
Require ((Split-Path $SyntheticHome -Leaf) -ceq 'installation' -and (Split-Path $deployment -Leaf) -ceq 'deployment' -and
 (Split-Path $rehearsal -Leaf) -cmatch '^library-installed-(recovery|candidate)-rehearsal-[a-f0-9]{32}$' -and
 (Test-Path -LiteralPath (Join-Path $deployment 'result.json') -PathType Leaf)) 'Only a fresh previously qualified invented installation is permitted'
Require ((Sha (Join-Path $Package 'manifest.json')) -ceq $ApprovedQualificationManifestSha256) 'Exact independent qualification manifest approval required'
Require ((Split-Path $EvidenceRoot -Leaf) -cmatch '^library-installed-review-access-rehearsal-[a-f0-9]{32}$' -and !(Test-Path -LiteralPath $EvidenceRoot)) 'Fresh proof-only qualification root required'
Require (!$Package.Equals($EvidenceRoot,[StringComparison]::OrdinalIgnoreCase) -and !$Package.StartsWith($EvidenceRoot+'\',[StringComparison]::OrdinalIgnoreCase) -and !$EvidenceRoot.StartsWith($Package+'\',[StringComparison]::OrdinalIgnoreCase)) 'Separate exact package and proof roots required'
$manifest=Get-Content -LiteralPath (Join-Path $Package 'manifest.json') -Raw|ConvertFrom-Json
Require ($manifest.source_commit -ceq $ExpectedCommit -and $manifest.git_tree -ceq $ExpectedTree) 'Exact qualification package source differs'
Require ($manifest.installed_release_version -cmatch '^[0-9]+\.[0-9]+\.[0-9]+-preview\.[0-9]+$' -and
 $manifest.installed_release_manifest_sha256 -ceq $ApprovedReleaseManifestSha256) 'Exact paired installed preview qualification artifact required'
$files=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase);[void]$files.Add('manifest.json')
foreach($entry in $manifest.files){
 $relative=[string]$entry.path
 Require ($relative -cmatch '^[A-Za-z0-9_.+/-]+$' -and !$relative.StartsWith('/') -and !($relative.Split('/') -contains '..') -and !($relative.Split('/') -contains '.')) 'Unsafe manifest entry'
 Require ($files.Add($relative)) 'Duplicate manifest entry'
 $file=Get-Item -LiteralPath (Join-Path $Package $relative)
 Require (!$file.PSIsContainer -and !(($file.Attributes -band [IO.FileAttributes]::ReparsePoint)) -and $file.Length -eq $entry.bytes -and (Sha $file.FullName) -ceq $entry.sha256) 'Qualification artifact differs'
}
foreach($file in Get-ChildItem -LiteralPath $Package -Recurse -Force){
 Require (!(($file.Attributes -band [IO.FileAttributes]::ReparsePoint))) 'Package reparse entry refused'
 if(!$file.PSIsContainer){Require ($files.Contains([IO.Path]::GetRelativePath($Package,$file.FullName).Replace('\','/'))) 'Unlisted package file'}
}
# Exact previously documented public Gyan 9.0.2 archive and both binaries.
Require ((Get-Item -LiteralPath $PinnedToolArchive).Length -eq 114768076 -and (Sha $PinnedToolArchive) -ceq '60f467265b1e312373dbcd92200c2618a74850f98d3d078e94296bb3fa2047ba') 'Pinned tool archive differs'
New-Item -ItemType Directory -Path $EvidenceRoot|Out-Null
$tools=Join-Path $EvidenceRoot 'tools';$bin=Join-Path $tools 'bin';New-Item -ItemType Directory -Path $bin|Out-Null
$archive=[IO.Compression.ZipFile]::OpenRead($PinnedToolArchive)
try{
 foreach($tool in @(@('ffmpeg.exe','3256173f3f8bffd7df12227c68adf68025edb1832273a9530688a7bb1ed8edec'),@('ffprobe.exe','f0d36ecbbdd3bcfac3efa078c96c7271c2e68b3810595552ac3b7f17e9a65c52'))){
  $entries=@($archive.Entries|Where-Object FullName -ceq "ffmpeg-9.0.2-essentials_build/bin/$($tool[0])")
  Require ($entries.Count -eq 1 -and $entries[0].Length -gt 0 -and $entries[0].Length -le 512MB) 'Exact tool ZIP entry required'
  $dest=Join-Path $bin $tool[0];$output=[IO.FileStream]::new($dest,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
  try{$inputStream=$entries[0].Open();try{$inputStream.CopyTo($output)}finally{$inputStream.Dispose()};$output.Flush($true)}finally{$output.Dispose()}
  Require ((Sha $dest) -ceq $tool[1]) 'Pinned tool executable differs'
 }
}finally{$archive.Dispose()}
# Keep generated source and credential paths short and separate from the
# exact installed catalog and qualification evidence. Do not adopt prior runs.
$scratch=Join-Path (Split-Path $EvidenceRoot -Parent) ('library-installed-review-access-ci-'+[Guid]::NewGuid().ToString('N'))
Require (!(Test-Path -LiteralPath $scratch)) 'Fresh invented review access scratch collision'
New-Item -ItemType Directory -Path $scratch|Out-Null
$prep=Join-Path $Package 'prep/NativeReceiptQualification.exe'
$qualifyArgs=@("--qualify-installed-review-access",$SyntheticHome,$ApprovedReleaseManifestSha256,$tools,$scratch,$Profile)
if($Renew){$qualifyArgs+='renew'}
if($Promote){$qualifyArgs+=if($RenderedBrowser){'PROMOTE-RENDERED'}else{'PROMOTE'}}
if($CancelPromotion){$qualifyArgs+=if($RenderedBrowser){'CANCEL-PROMOTION-RENDERED'}else{'CANCEL-PROMOTION'}}
$log=& $prep @qualifyArgs 2>&1
$code=$LASTEXITCODE;$log|Set-Content -LiteralPath (Join-Path $EvidenceRoot 'qualification.log') -Encoding utf8
Require ($code -eq 0) 'Actual generated installed review access qualification refused'
$receipt=Join-Path $scratch 'installed-review-access-evidence.json'
$proof=Get-Content -LiteralPath $receipt -Raw|ConvertFrom-Json
Require ($proof.passed -and $proof.syntheticOnly -and $proof.sourceCommit -ceq $ExpectedCommit -and $proof.tree -ceq $ExpectedTree -and
 $proof.manifestSha256 -ceq $ApprovedReleaseManifestSha256 -and $proof.actualNativeWizard -and $proof.actualOrdinaryDockerAdmin -and
 $proof.actualDpapiWorker -and $proof.actualReadOnlyScan -and $proof.actualOrdinaryCandidate -and $proof.nativeCandidateEvidence.longPathRefusedBeforeProof -and ($proof.nativeCandidateEvidence.projectedLongPathCharacters -gt 259) -and ($proof.nativeCandidateEvidence.projectedSupportedPathCharacters -le 259) -and $proof.nativeCandidateEvidence.cleanContainedStop -and $proof.nativeCandidateEvidence.sourceUnchanged -and !$proof.nativeCandidateEvidence.archiveEligible -and !$proof.nativeCandidateEvidence.executable -and $proof.wrongApprovalRefused -and $proof.wrongBindingRefused -and
 $proof.expiredProvisionRefused -and $proof.replayRefused -and $proof.disconnectReconnect -and $proof.revocationRefusedReconnect -and
 $proof.originalSourceUnchanged -and !$proof.production -and !$proof.archiveEligible -and !$proof.executable) 'Exact generated review access evidence differs'
Require ((($proof.PSObject.Properties.Name -contains 'actualOrdinaryPromotion') -and $proof.actualOrdinaryPromotion) -eq [bool]$Promote) 'Generated promotion disposition differs'
if($Promote){
 $p=$proof.nativePromotionEvidence
 Require ($p.passed -and $p.syntheticOnly -and $p.actualOrdinaryCatalog -and $p.actualPromotionWizard -and $p.actualProtectedProvision -and
  $p.longDestinationRefusedBeforeApproval -and $p.longEvidenceParentRefusedBeforeApproval -and ($p.projectedLongDestinationCharacters -gt 259) -and ($p.projectedLongEvidenceCharacters -gt 259) -and ($p.projectedSupportedDestinationCharacters -le 259) -and ($p.projectedSupportedEvidenceCharacters -le 259) -and ($p.actualLongestEvidencePathCharacters -gt 0) -and ($p.actualLongestEvidencePathCharacters -le $p.projectedSupportedEvidenceCharacters) -and
  $p.actualBrowserApprovalHttp -and $p.actualNativeAdmission -and $p.sameReviewGeneration -and $p.actualNativePublication -and $p.actualSignedImport -and $p.actualDerivedAudit -and $p.actualPrivateAdminCompletion -and $p.directOrdinaryCompletionRefused -and $p.adminReadbackSha256 -cmatch '^[a-f0-9]{64}$' -and $p.notRegisteredBeforeImport -and
  $p.separateApprovals -eq 5 -and $p.wrongDigestRefused -and $p.duplicateApprovalRefused -and $p.sourceUnchanged -and $p.stageUnchanged -and
  $p.historicalWorkerUnchanged -and $p.controllerUnchanged -and $p.witnessUnchanged -and $p.outputAssetId -gt 0 -and $p.outputCopyId -gt 0 -and
  !$p.archiveEligible -and !$p.executable -and !$p.production) 'Actual installed generated promotion evidence differs'
}
Require ((($proof.PSObject.Properties.Name -contains 'actualOrdinaryPromotionCancellation') -and $proof.actualOrdinaryPromotionCancellation) -eq [bool]$CancelPromotion) 'Generated cancellation disposition differs'
if($CancelPromotion){
 $p=$proof.nativePromotionCancellationEvidence
 Require ($p.passed -and $p.syntheticOnly -and $p.actualOrdinaryCatalog -and $p.actualPromotionWizard -and $p.actualProtectedProvision -and
  $p.longDestinationRefusedBeforeApproval -and $p.longEvidenceParentRefusedBeforeApproval -and ($p.projectedLongDestinationCharacters -gt 259) -and ($p.projectedLongEvidenceCharacters -gt 259) -and ($p.projectedSupportedDestinationCharacters -le 259) -and ($p.projectedSupportedEvidenceCharacters -le 259) -and ($p.actualLongestEvidencePathCharacters -gt 0) -and ($p.actualLongestEvidencePathCharacters -le $p.projectedSupportedEvidenceCharacters) -and
  $p.actualBrowserApprovalHttp -and $p.actualCancelWizard -and $p.actualNoStartCancellation -and $p.localPublicationDeclined -and
  $p.exactSourceReservationReleased -and $p.immutableTombstone -and $p.maintenanceReady -and !$p.actualNativePublication -and !$p.actualSignedImport -and
  $p.historicalReplayIdentical -and $p.repeatedWizardRefused -and $p.startRefused -and $p.wrongDigestRefused -and $p.duplicateApprovalRefused -and
  $p.sourceUnchanged -and $p.stageUnchanged -and $p.historicalWorkerUnchanged -and $p.controllerUnchanged -and $p.witnessUnchanged -and
  $p.catalogUnchanged -and $p.emptyDestinationJournalReceipt -and $p.nativeAdmissionReceiptSha256 -cmatch '^[a-f0-9]{64}$' -and
  $p.reviewAccessRequestSha256 -ceq $proof.requestSha256 -and !$p.archiveEligible -and !$p.executable -and !$p.production) 'Actual installed generated no-start cancellation evidence differs'
}
if($Promote -or $CancelPromotion){
 $restored=$proof.promotionRestoreEvidence
 Require ($restored.passed -and $restored.syntheticOnly -and $restored.actualManagedBackup -and $restored.actualOfflineRestore -and
  $restored.actualOfflinePromotionVerifier -and $restored.restoredPendingReview -and $restored.restoredNotStarted -and
  $restored.snapshotSha256 -cmatch '^[a-f0-9]{64}$' -and $restored.snapshotBytes -gt 0 -and
  $restored.restoreReviewSha256 -cmatch '^[a-f0-9]{64}$' -and !$restored.archiveEligible -and !$restored.production) 'Actual generated post-promotion maintenance/restore verification differs'
}
$result=[ordered]@{commit=$ExpectedCommit;tree=$ExpectedTree;qualificationSha256=(Sha $receipt);qualificationScratch=$scratch;actualGeneratedInstalledReview=$true;
 actualNativeScan=$true;actualOrdinaryCandidate=$true;actualOrdinaryPromotion=[bool]$Promote;actualOrdinaryPromotionCancellation=[bool]$CancelPromotion;actualPromotionRestore=[bool]($Promote -or $CancelPromotion);profile=$Profile;retainedRevokedProfile=$true;realMediaTouched=$false;production=$false;archiveEligible=$false}
if($RenderedBrowser){
 $p=if($Promote){$proof.nativePromotionEvidence}else{$proof.nativePromotionCancellationEvidence}
 $terminalMode=if($Promote){'promotion-completed'}else{'promotion-cancelled'}
 $checks=@(@('selection',$proof.renderedSelectionEvidence,2),@('start',$proof.nativeCandidateEvidence.renderedStart,1),
  @('candidate-terminal',$proof.nativeCandidateEvidence.renderedTerminal,0),@('promotion-approve',$p.renderedApproval,1),@($terminalMode,$p.renderedOutcome,0))
 foreach($check in $checks){
  $record=$check[1];Require ($record.passed -and $record.mode -ceq $check[0] -and $record.mutationCount -eq $check[2] -and
   $record.screenshotSha256 -cmatch '^[a-f0-9]{64}$' -and (Sha (Join-Path $scratch ($check[0]+'.png'))) -ceq $record.screenshotSha256) 'Exact actual rendered screenshot or mutation evidence differs'
 }
 Require ((Sha (Join-Path $scratch 'rendered-source-selection.json')) -ceq $proof.exactSourceSelectionSha256 -and
  (Sha (Join-Path $scratch 'rendered-staging-review.json')) -ceq $proof.nativeCandidateEvidence.stagingReviewSha256) 'Exact rendered selection/staging downloads differ'
 Require ($proof.nativeCandidateEvidence.renderedStart.accepted -and $p.renderedApproval.approved -and
  (($Promote -and $p.renderedOutcome.registered) -or ($CancelPromotion -and $p.renderedOutcome.cancelled))) 'Actual rendered action or terminal state differs'
 $result['actualRenderedBrowser']=$true
}
if($Renew){
 Require ($proof.PSObject.Properties.Name -contains 'renewalEvidence') 'Explicit renewal evidence missing'
 $renewed=$proof.renewalEvidence
 Require ($renewed.passed -and $renewed.syntheticOnly -and $renewed.actualRenewalWizard -and $renewed.newGeneration -eq 1 -and
  $renewed.previousAccessId -cne $renewed.newAccessId -and $renewed.previousRequestSha256 -ceq $proof.requestSha256 -and
  $renewed.renewedRequestSha256 -cne $renewed.previousRequestSha256 -and $renewed.oldCredentialUnchanged -and $renewed.newCredentialUnchanged -and
  $renewed.oldWorkerBearerRefused -and $renewed.oldPlainSelectionCurrentBeforeRescan -and $renewed.sameCatalogProcess -and
   $renewed.oldAuthorityPreviouslyVerified -and $renewed.oldAuthorityUnexpired -and $renewed.oldSignedAuthorityRefused -and $renewed.oldAuthoritySha256 -ceq $proof.nativeCandidateEvidence.catalogAuthoritySha256 -and
  $renewed.actualRenewedConnect -and $renewed.actualRenewedScan -and $renewed.oldSelectionSha256 -ceq $proof.exactSourceSelectionSha256 -and
  $renewed.newSelectionSha256 -cne $renewed.oldSelectionSha256 -and $renewed.freshAuthoritySha256 -cne $renewed.oldAuthoritySha256 -and
  $renewed.oldChallengeSha256 -cmatch '^[a-f0-9]{64}$' -and $renewed.freshChallengeSha256 -cmatch '^[a-f0-9]{64}$' -and
  $renewed.freshSignedProofSha256 -cmatch '^[a-f0-9]{64}$' -and $renewed.actualFreshAuthoritySignatureVerified -and
  ($renewed.renewedProjectedPathCharacters -gt 0) -and ($renewed.renewedProjectedPathCharacters -le 259) -and $renewed.noSecondEncode -and $renewed.renewedRevoked -and $renewed.originalCandidateUnchanged -and !$renewed.production -and
  !$renewed.archiveEligible -and !$renewed.executable) 'Exact actual generated renewal/generation isolation evidence differs'
 Require ((Sha (Join-Path $scratch 'renewed-candidate-signed-challenge.json')) -ceq $renewed.freshChallengeSha256 -and
  (Sha (Join-Path $scratch 'renewed-candidate-signed-proof.json')) -ceq $renewed.freshSignedProofSha256) 'Exact retained renewed challenge and signed proof differ'
 $result['actualGeneratedRenewal']=$true
 $result['oldAuthorityRefusedSameFolder']=$true
 $result['renewedFreshSignatureVerified']=$true
 $result['renewedNoSecondEncode']=$true
 $result['retainedRevokedRenewal']=$true
 $result['freshSignedProofSha256']=$renewed.freshSignedProofSha256
}
$result|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $EvidenceRoot 'evidence.json') -Encoding utf8NoBOM
$result|ConvertTo-Json
