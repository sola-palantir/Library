# Hosted Windows: consume the stopped genuine generated installed candidate
# and its exact settled prior scan catalog, then register only an independently
# copied staged result in a separate clone. No new scan, original catalog
# mutation, user source, production or archive authority.
[CmdletBinding()] param(
 [Parameter(Mandatory)][string]$Package,
 [Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedCommit,
 [Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedTree,
 [Parameter(Mandatory)][string]$CompletedWorkspace,
 [Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{64}$')][string]$ApprovedPlanSha256,
 [Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{32}$')][string]$ExpectedQueueInstance,
 [Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{64}$')][string]$ExpectedReceiptSha256,
 [Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{64}$')][string]$ExpectedFixtureCatalogSha256,
 [Parameter(Mandatory)][string]$InstalledCandidateResult,
 [Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{64}$')][string]$ApprovedInstalledResultSha256,
 [Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{64}$')][string]$ApprovedManagerExitSha256,
 [Parameter(Mandatory)][string]$EvidenceRoot
)
$ErrorActionPreference='Stop';Set-StrictMode -Version Latest
function Require([bool]$ok,[string]$detail){if(!$ok){throw $detail}}
function Sha([string]$p){(Get-FileHash -LiteralPath $p -Algorithm SHA256).Hash.ToLowerInvariant()}
Require ($IsWindows -and [Environment]::Is64BitProcess) 'Windows x64 invented proof only'
$Package=[IO.Path]::GetFullPath($Package);$EvidenceRoot=[IO.Path]::GetFullPath($EvidenceRoot)
$CompletedWorkspace=[IO.Path]::GetFullPath($CompletedWorkspace);$InstalledCandidateResult=[IO.Path]::GetFullPath($InstalledCandidateResult)
Require ((Split-Path $CompletedWorkspace -Leaf) -cmatch '^library-candidate-full-title-[a-f0-9]{32}$' -and
 (Split-Path $InstalledCandidateResult -Leaf) -ceq 'installed-candidate-result.json' -and
 (Sha $InstalledCandidateResult) -ceq $ApprovedInstalledResultSha256 -and
 (Sha (Join-Path (Split-Path $InstalledCandidateResult -Parent) 'candidate-manager-exit.json')) -ceq $ApprovedManagerExitSha256) 'Exact independently approved stopped generated installed history required'
Require ((Split-Path $EvidenceRoot -Leaf) -cmatch '^library-promotion-roundtrip-ci-[a-f0-9]{32}$' -and !(Test-Path -LiteralPath $EvidenceRoot)) 'Fresh proof-only qualification root required'
Require (!$Package.Equals($EvidenceRoot,[StringComparison]::OrdinalIgnoreCase) -and !$Package.StartsWith($EvidenceRoot+'\',[StringComparison]::OrdinalIgnoreCase) -and !$EvidenceRoot.StartsWith($Package+'\',[StringComparison]::OrdinalIgnoreCase)) 'Separate exact package and proof roots required'
$manifest=Get-Content -LiteralPath (Join-Path $Package 'manifest.json') -Raw|ConvertFrom-Json
Require ($manifest.source_commit -ceq $ExpectedCommit -and $manifest.git_tree -ceq $ExpectedTree) 'Exact qualification package source differs'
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
New-Item -ItemType Directory -Path $EvidenceRoot|Out-Null
$home=Join-Path (Split-Path $EvidenceRoot -Parent) ('library-catalog-promotion-ci-'+[Guid]::NewGuid().ToString('N'))
Require (!(Test-Path -LiteralPath $home)) 'Fresh generated scratch collision'
New-Item -ItemType Directory -Path $home|Out-Null
$prep=Join-Path $Package 'prep/NativeReceiptQualification.exe'
function RunQualification([string]$instance,[string]$receiptSha,[string]$fixtureSha,[string]$resultSha,[string]$label,[bool]$success){
 $log=& $prep --qualify-catalog-promotion-from-installed $home $CompletedWorkspace $ApprovedPlanSha256 $instance $receiptSha $fixtureSha $InstalledCandidateResult $resultSha $ApprovedManagerExitSha256 2>&1
 $code=$LASTEXITCODE;$log|Set-Content -LiteralPath (Join-Path $EvidenceRoot ($label+'.log')) -Encoding utf8
 Require (($code -eq 0) -eq $success) "Unexpected generated promotion qualification disposition: $label"
 if(!$success){Require (@(Get-ChildItem -LiteralPath $home -Force).Count -eq 0) "Wrong expected historical evidence created qualification state: $label"}
}
$wrongInstance=[Guid]::NewGuid().ToString('N')
$wrongSha='f'*64
if($ExpectedFixtureCatalogSha256 -ceq $wrongSha -or $ApprovedInstalledResultSha256 -ceq $wrongSha){$wrongSha='e'*64}
RunQualification $ExpectedQueueInstance $ExpectedReceiptSha256 $ExpectedFixtureCatalogSha256 $wrongSha 'wrong-result-digest' $false
RunQualification $wrongInstance $ExpectedReceiptSha256 $ExpectedFixtureCatalogSha256 $ApprovedInstalledResultSha256 'wrong-queue-instance' $false
RunQualification $ExpectedQueueInstance $ExpectedReceiptSha256 $wrongSha $ApprovedInstalledResultSha256 'wrong-catalog-fixture-digest' $false
RunQualification $ExpectedQueueInstance $ExpectedReceiptSha256 $ExpectedFixtureCatalogSha256 $ApprovedInstalledResultSha256 'qualification' $true
$receipt=Join-Path $home 'promotion-qualification-evidence.json'
$proof=Get-Content -LiteralPath $receipt -Raw|ConvertFrom-Json
Require ($proof.passed -and $proof.syntheticOnly -and $proof.sourceCommit -ceq $ExpectedCommit -and $proof.tree -ceq $ExpectedTree -and $proof.actualNativeCatalogScan -and $proof.clonedActualPriorCatalog -and $proof.originalCatalogUnchanged -and $proof.originalCatalogSha256 -ceq $ExpectedFixtureCatalogSha256 -and $proof.installedResultSha256 -ceq $ApprovedInstalledResultSha256 -and $proof.cleanManagerExitSha256 -ceq $ApprovedManagerExitSha256 -and $proof.actualWitnessedCandidate -and $proof.actualNativeCopy -and $proof.actualConfiguredHttpEndpoints -and $proof.wrongApprovalRefused -and $proof.collisionRefused -and $proof.forgedReceiptRefused -and $proof.exactReplayIdempotent -and $proof.changedReplayRefused -and $proof.sourceStageAndHistoryUnchanged -and !$proof.archiveEligible -and !$proof.executable -and !$proof.production) 'Exact generated promotion evidence flags differ'
$copy=$proof.nativeCopyEvidence
Require ($copy.independentFinalReadback -and $copy.originalRetained -and $copy.stagedRetained -and !$copy.archiveEligible -and !$copy.executable -and $copy.staged.sha256 -ceq $copy.final.sha256 -and $copy.staged.observation.bytes -eq $copy.final.observation.bytes -and $copy.staged.observation.identity -cne $copy.final.observation.identity) 'Exact native copy evidence differs'
$published=Join-Path (Join-Path $home 'library') $copy.final.relativePath
Require ((Sha $published) -ceq $copy.staged.sha256 -and !(Test-Path -LiteralPath ($published+'.partial'))) 'Published invented bytes differ'
$result=[ordered]@{commit=$ExpectedCommit;tree=$ExpectedTree;packageManifestSha256=(Sha (Join-Path $Package 'manifest.json'));qualificationSha256=(Sha $receipt);qualificationScratch=$home;actualGeneratedPromotion=$true;clonedOriginalCatalog=$true;originalCatalogUnchanged=$true;wrongHistoricalEvidenceRefused=$true;realMediaTouched=$false;archiveEligible=$false;production=$false}
$result|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $EvidenceRoot 'evidence.json') -Encoding utf8
$result|ConvertTo-Json
