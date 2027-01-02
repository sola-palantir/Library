# Generated-only rehearsal of the actual installed strict full-title workspace.
# This runner never installs, upgrades, discovers media, prepares an approval,
# alters a catalog/worker setting, invokes Docker, or touches an ordinary home.
# Supply an already prepared independently approved catalog-bound generated
# plan from the exact synthetic installation and matching release. Keep the
# generated prep process --prepare-managed-installed-catalog ... CPU|GPU
# <retained installation port> running until this script completes; it serves
# the actual retained generated catalog scan via the ordinary verification
# route. No mock verification response or production catalog is allowed.
[CmdletBinding()] param(
 [Parameter(Mandatory)][string]$SyntheticHome,
 [Parameter(Mandatory)][string]$PlanPath,
 [Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{64}$')][string]$ApprovedPlanSha256,
 [Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{64}$')][string]$ApprovedReleaseManifestSha256,
 [Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{64}$')][string]$ApprovedCurrencyAuthoritySha256,
 [Parameter(Mandatory)][string]$EvidenceRoot,
 [ValidateRange(1024,65535)][int]$CandidatePort=5111
)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
function Require([bool]$condition,[string]$reason){if(!$condition){throw $reason}}
function Sha([string]$path){(Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant()}
function Inventory([string]$path){
 @(Get-ChildItem -LiteralPath $path -Recurse -File | Sort-Object FullName | ForEach-Object{
  [IO.Path]::GetRelativePath($path,$_.FullName)+' '+(Sha $_.FullName)
 }) -join "`n"
}
function Disjoint([string]$a,[string]$b){
 $cmp=[StringComparison]::OrdinalIgnoreCase
 !$a.Equals($b,$cmp) -and !$a.StartsWith($b.TrimEnd('\')+'\',$cmp) -and !$b.StartsWith($a.TrimEnd('\')+'\',$cmp)
}
function NoReparseParent([string]$path){
 $item=Get-Item -LiteralPath $path
 while($null -ne $item){
  Require (!(($item.Attributes -band [IO.FileAttributes]::ReparsePoint))) 'Unexpected reparse path'
  if($item -is [IO.DirectoryInfo]){$item=$item.Parent}else{$item=$item.Directory}
 }
}
Require ($IsWindows -and [Environment]::Is64BitProcess) 'Windows x64 generated rehearsal only'
$SyntheticHome=[IO.Path]::GetFullPath($SyntheticHome)
$PlanPath=[IO.Path]::GetFullPath($PlanPath)
$EvidenceRoot=[IO.Path]::GetFullPath($EvidenceRoot)
$deployment=Split-Path $SyntheticHome -Parent
$rehearsal=Split-Path $deployment -Parent
Require ((Split-Path $SyntheticHome -Leaf) -ceq 'installation' -and (Split-Path $deployment -Leaf) -ceq 'deployment' -and
 (Split-Path $rehearsal -Leaf) -cmatch '^library-installed-(recovery|candidate)-rehearsal-[a-f0-9]{32}$' -and
 (Test-Path -LiteralPath (Join-Path $deployment 'result.json') -PathType Leaf)) 'Only a previously qualified named invented deployment is permitted'
Require (!(Test-Path -LiteralPath $EvidenceRoot) -and (Disjoint $EvidenceRoot $SyntheticHome)) 'Fresh separate evidence path required'
NoReparseParent $SyntheticHome;NoReparseParent $PlanPath
$parent=Split-Path $PlanPath -Parent
Require ((Split-Path $parent -Leaf) -cmatch '^library-candidate-full-title-[a-f0-9]{32}$' -and
 (Split-Path $PlanPath -Leaf) -ceq 'managed-candidate-plan.json' -and (Sha $PlanPath) -ceq $ApprovedPlanSha256 -and
 (Disjoint $parent $SyntheticHome) -and (Disjoint $parent $EvidenceRoot)) 'Exact generated full-title approved plan required'
$plan=Get-Content -LiteralPath $PlanPath -Raw|ConvertFrom-Json -Depth 64
Require ($plan.scope -ceq 'admin-reviewed-strict-full-title-v1' -and
 [DateTimeOffset]$plan.approvedUntilUtc -gt [DateTimeOffset]::UtcNow -and
 $null -ne $plan.PSObject.Properties['catalogSelectionSha256'] -and $plan.catalogSelectionSha256 -cmatch '^[a-f0-9]{64}$') 'Strict active catalog-bound plan required'
$fixture=Join-Path $parent 'invocation'
Require ($plan.invocationPath -ceq (Join-Path $fixture 'receipt-invocation.json') -and
 (Sha $plan.invocationPath) -ceq $plan.invocationBytesSha256 -and
 (Sha (Join-Path $fixture 'source-proof.json')) -ceq $plan.generatedEvidenceSha256 -and
 (Sha (Join-Path $fixture 'catalog-selection.json')) -ceq $plan.catalogSelectionSha256) 'Exact approved plan/proof/catalog selection bytes required'
$invocation=Get-Content -LiteralPath $plan.invocationPath -Raw|ConvertFrom-Json -Depth 64
$sourceRoot=@($invocation.configuration.roots|Where-Object{$_.id -ceq 'source' -and $_.role -ceq 'source'})
Require ($sourceRoot.Count -eq 1 -and (Split-Path $sourceRoot[0].path -Leaf) -ceq 'source' -and
 (Split-Path (Split-Path $sourceRoot[0].path -Parent) -Leaf) -cmatch '^avc-reviewed-pps-synthetic-[a-f0-9]{32}$' -and
 (Split-Path (Split-Path (Split-Path $sourceRoot[0].path -Parent) -Parent) -Leaf) -cmatch '^library-candidate-full-title-synthetic-source-[a-f0-9]{32}$') 'Only the independent generated source fixture is permitted'
$sourceRoot=[string]$sourceRoot[0].path;NoReparseParent $sourceRoot
Require ((Disjoint $sourceRoot $SyntheticHome) -and (Disjoint $sourceRoot $EvidenceRoot)) 'Generated source must be external to installation/evidence'
$source=Join-Path $sourceRoot 'invented.mkv';$sourceSha=Sha $source
$proof=Get-Content -LiteralPath (Join-Path $fixture 'source-proof.json') -Raw|ConvertFrom-Json -Depth 64
Require ($plan.command.sourceReview.review.source.relativePath -ceq 'invented.mkv' -and
 $sourceSha -ceq $plan.command.sourceReview.review.source.sha256 -and (Get-Item -LiteralPath $source).Length -le 64MB -and
 $proof.core.frames.count -eq 48 -and $proof.containerPps.variantCount -eq 2 -and
 (@($proof.core.selectedStreams|ForEach-Object{$_.codec}) -join ',') -ceq 'h264,pcm_s16le,subrip') 'Exact bounded generated AVC/PCM/SRT proof required'
$stage=Join-Path $fixture 'receipt-worker-stage';$worker=Join-Path $fixture 'receipt-worker-state'
Require (@(Get-ChildItem -LiteralPath $stage -Force).Count -eq 0 -and
 @(Get-ChildItem -LiteralPath $worker -Force).Count -eq 0 -and
 @(Get-ChildItem -LiteralPath $parent -Force).Count -eq 2) 'Fresh isolated worker/controller attempt required'
$sourceBefore=Inventory $sourceRoot
$journalBefore=Inventory (Join-Path $SyntheticHome 'events')
$workerBefore=Inventory (Join-Path $SyntheticHome 'worker-state')
$configBefore=Inventory (Join-Path $SyntheticHome 'configuration')
$stateFile=Get-ChildItem -LiteralPath (Join-Path $SyntheticHome 'events') -Filter '*.json'|Sort-Object Name|Select-Object -Last 1
$state=(Get-Content -LiteralPath $stateFile.FullName -Raw|ConvertFrom-Json).state
$installation=Get-Content -LiteralPath (Join-Path $SyntheticHome 'installation.json') -Raw|ConvertFrom-Json
Require ($state.phase -ceq 'Ready' -and $state.candidate.manifestSha256 -ceq $ApprovedReleaseManifestSha256 -and
 $state.candidate.directory -cmatch '^releases/[a-f0-9]{32}$' -and $installation.port -ne $CandidatePort) 'Exact known Ready synthetic installation required'
$release=Join-Path $SyntheticHome $state.candidate.directory
$manifestPath=Join-Path $release 'release.json'
NoReparseParent $manifestPath
Require ((Sha $manifestPath) -ceq $ApprovedReleaseManifestSha256) 'Approved installed manifest bytes differ'
$manifest=Get-Content -LiteralPath $manifestPath -Raw|ConvertFrom-Json -Depth 64
$manager=Join-Path $release 'recovery-workspace/manager/Library.Manager.exe'
$companion=Join-Path $release 'recovery-workspace/companion/Library.Companion.exe'
Require ($manifest.recoveryWorkspace -ceq 'installed-staging-recovery-v1' -and $manifest.sourceCommit -ceq $plan.installationCommit -and
 $manifest.sourceTree -ceq $plan.installationTree -and $plan.managerExecutable -ceq $manager -and
 $plan.companionExecutable -ceq $companion -and (Sha $manager) -ceq $plan.managerSha256 -and
 (Sha $companion) -ceq $plan.companionSha256) 'Exact installed native workspace identity required'
$authorityPath=Join-Path $SyntheticHome 'configuration/candidate-currency-authority.json'
Require ((Sha $authorityPath) -ceq $ApprovedCurrencyAuthoritySha256) 'Exact separately provisioned generated catalog authority digest required'
$authority=Get-Content -LiteralPath $authorityPath -Raw|ConvertFrom-Json -Depth 16
Require ($authority.scope -ceq 'generated-installed-catalog-currency-v1' -and $authority.installationId -ceq $installation.id -and
 $authority.manifestSha256 -ceq $ApprovedReleaseManifestSha256 -and $authority.planSha256 -ceq $ApprovedPlanSha256 -and
 $authority.selectionSha256 -ceq $plan.catalogSelectionSha256 -and [DateTimeOffset]$authority.expiresUtc -gt [DateTimeOffset]::UtcNow) 'Exact generated catalog responder policy required'
$base="http://127.0.0.1:$CandidatePort";$catalog="http://127.0.0.1:$($installation.port)"
Require ((Invoke-RestMethod "$catalog/api/deployment/readiness" -NoProxy).ready -and
 (Invoke-WebRequest "$catalog/api/native-candidates" -NoProxy -SkipHttpErrorCheck).StatusCode -eq 404) 'Ordinary synthetic catalog must remain catalog-only'
$settings=Invoke-RestMethod "$catalog/api/settings" -NoProxy
New-Item -ItemType Directory -Path $EvidenceRoot|Out-Null
$checks=[Collections.Generic.List[string]]::new()
function Check([bool]$condition,[string]$label){Require $condition $label;$checks.Add($label)}
foreach($refusalArgs in @(@('candidate-open',$SyntheticHome,$PlanPath,('e'*64),"$CandidatePort",$ApprovedCurrencyAuthoritySha256),
 @('candidate-open',$SyntheticHome,$PlanPath,$ApprovedPlanSha256,"$($installation.port)",$ApprovedCurrencyAuthoritySha256),
 @('candidate-open',$SyntheticHome,$PlanPath,$ApprovedPlanSha256,"$CandidatePort",('e'*64)))){
 & $manager @refusalArgs|Out-Null
 Check ($LASTEXITCODE -ne 0 -and !(Test-Path -LiteralPath (Join-Path $parent 'controller-state'))) 'Wrong plan/authority digest or live catalog port refused before admission'
}
# The exact retained API executable and apparently correct local environment
# must still refuse direct redirection without the actual retained Manager
# pipe peer, bounded startup frame and inherited exclusive lease.
$directRuntime=Join-Path $EvidenceRoot 'direct-refusal-runtime'
New-Item -ItemType Directory -Path $directRuntime|Out-Null
$direct=[Diagnostics.ProcessStartInfo]::new((Join-Path $release 'recovery-workspace/api/Library.Api.exe'))
$direct.UseShellExecute=$false;$direct.CreateNoWindow=$true
$direct.RedirectStandardInput=$true;$direct.RedirectStandardOutput=$true;$direct.RedirectStandardError=$true
$direct.Environment.Clear()
$directEnvironment=@{
 SystemRoot=$env:SystemRoot;WINDIR=$env:WINDIR;PATH=(Join-Path $env:SystemRoot 'System32');USERPROFILE=$env:USERPROFILE
 TEMP=$directRuntime;TMP=$directRuntime;DOTNET_BUNDLE_EXTRACT_BASE_DIR=$directRuntime
 ASPNETCORE_ENVIRONMENT='CandidateFullTitle';Library__CandidateQueueFixture='true';Library__CandidateFullTitleScope='true'
 Library__ExecutionBackend='windows-worker';Library__DataPath=(Join-Path $parent 'catalog')
 Library__CandidateManagedPlanPath=$PlanPath;Library__CandidateManagedPlanSha256=$ApprovedPlanSha256
 Library__CandidateCatalogPort=[string]$installation.port
}
foreach($pair in $directEnvironment.GetEnumerator()){$direct.Environment[$pair.Key]=[string]$pair.Value}
foreach($arg in @('--supervised-candidate','--urls',$base)){[void]$direct.ArgumentList.Add($arg)}
$untrusted=[Diagnostics.Process]::Start($direct)
try{
 $directOut=$untrusted.StandardOutput.ReadToEndAsync();$directErr=$untrusted.StandardError.ReadToEndAsync()
 $untrusted.StandardInput.Close()
 Check ($untrusted.WaitForExit(30000) -and $untrusted.ExitCode -ne 0 -and
  !(Test-Path -LiteralPath (Join-Path $parent 'controller-state')) -and
  !(Test-Path -LiteralPath (Join-Path $parent 'admin-witness'))) 'Actual direct retained API env-only launch refused before admission'
 [void]$directOut.GetAwaiter().GetResult();[void]$directErr.GetAwaiter().GetResult()
}finally{if(!$untrusted.HasExited){$untrusted.Kill($true);[void]$untrusted.WaitForExit(10000)};$untrusted.Dispose()}
$process=$null;$stdout=$null;$stderr=$null;$terminal=$false;$result=$null
try{
 $start=[Diagnostics.ProcessStartInfo]::new($manager);$start.UseShellExecute=$false;$start.CreateNoWindow=$true
 $start.RedirectStandardInput=$true;$start.RedirectStandardOutput=$true;$start.RedirectStandardError=$true
 foreach($arg in @('candidate-open',$SyntheticHome,$PlanPath,$ApprovedPlanSha256,"$CandidatePort",$ApprovedCurrencyAuthoritySha256)){[void]$start.ArgumentList.Add($arg)}
 $process=[Diagnostics.Process]::Start($start);$stdout=$process.StandardOutput.ReadToEndAsync();$stderr=$process.StandardError.ReadToEndAsync()
 $view=$null
 for($i=0;$i -lt 240;$i++){
  Require (!$process.HasExited) 'Installed Manager exited before strict candidate admission'
  try{$res=Invoke-WebRequest "$base/api/native-candidates" -NoProxy -TimeoutSec 2 -SkipHttpErrorCheck;if($res.StatusCode -eq 200){$view=$res.Content|ConvertFrom-Json -Depth 64;break}}catch{}
  Start-Sleep -Milliseconds 250
 }
 Check ($null -ne $view -and $view.mode -ceq 'managed-native' -and $view.scope -ceq $plan.scope -and
  $view.approvedPlanSha256 -ceq $ApprovedPlanSha256 -and $view.catalogSelectionSha256 -ceq $plan.catalogSelectionSha256 -and @($view.jobs).Count -eq 1 -and
  $view.jobs[0].jobId -ceq $plan.command.jobId -and $view.jobs[0].snapshot.state.status -ceq 'queued') 'Actual installed exact strict full-title queue admitted'
 Check ((Invoke-RestMethod "$base/api/execution" -NoProxy).workspaceMode -ceq 'candidate') 'Dedicated candidate frontend scope'
 foreach($path in @('/api/catalog','/api/settings','/api/jobs','/api/deployment/readiness','/api/updates','/api/integrations/qbittorrent')){
  Check ((Invoke-WebRequest "$base$path" -NoProxy -SkipHttpErrorCheck).StatusCode -eq 404) "Dedicated candidate host refuses ordinary route $path"
 }
 $job=$view.jobs[0];$route="$base/api/native-candidates/$($job.jobId)/start"
 $body=@{expectedRevision=$job.snapshot.state.revision;commandSha256=$plan.commandSha256}
 $headers=@{'X-Qualification-Control'=$view.controlToken}
 Check ((Invoke-WebRequest "$base/api/native-candidates/$($job.jobId)/recover" -NoProxy -Method Post -ContentType 'application/json' -Body '{}' -Headers $headers -SkipHttpErrorCheck).StatusCode -eq 404) 'Recovery action unavailable from strict candidate host'
 Check ((Invoke-WebRequest $route -NoProxy -Method Post -ContentType 'application/json' -Body ($body|ConvertTo-Json -Compress) -SkipHttpErrorCheck).StatusCode -eq 403) 'Missing token refused'
 $bad=$body.Clone();$bad.commandSha256='e'*64
 Check ((Invoke-WebRequest $route -NoProxy -Method Post -ContentType 'application/json' -Headers $headers -Body ($bad|ConvertTo-Json -Compress) -SkipHttpErrorCheck).StatusCode -eq 409) 'Wrong command digest refused'
 Check ((Invoke-WebRequest $route -NoProxy -Method Post -ContentType 'application/json' -Headers $headers -Body ($body|ConvertTo-Json -Compress) -SkipHttpErrorCheck).StatusCode -eq 202) 'Exact reviewed strict candidate launch accepted once'
 Check ((Invoke-WebRequest $route -NoProxy -Method Post -ContentType 'application/json' -Headers $headers -Body ($body|ConvertTo-Json -Compress) -SkipHttpErrorCheck).StatusCode -eq 409) 'Duplicate launch refused'
 $deadline=[DateTimeOffset]::UtcNow.AddMinutes(10)
 do{
  Require (!$process.HasExited) 'Installed Manager exited during native candidate qualification'
  $view=Invoke-RestMethod "$base/api/native-candidates" -NoProxy -TimeoutSec 5
  $snapshot=$view.jobs[0].snapshot
  if($snapshot.state.status -ceq 'candidate-completed'){break}
  Require ($snapshot.state.status -notin @('review-required','cancelled')) 'Native candidate failed closed'
  Start-Sleep -Milliseconds 250
 }while([DateTimeOffset]::UtcNow -lt $deadline)
 $completed=$snapshot.completedCandidate
 Check ($snapshot.state.status -ceq 'candidate-completed' -and $null -ne $completed -and !$completed.archiveEligible -and !$completed.executable -and
  $null -eq $snapshot.quarantinedResult -and $snapshot.progress.phase -ceq 'candidate-ready' -and
  $snapshot.progress.completedMilestones -eq 11 -and $snapshot.receiptVerification.phase -ceq 'receipt-hash-after' -and
  $completed.signedReceiptSha256 -cmatch '^[a-f0-9]{64}$') 'Exact authenticated candidate-only terminal proof observed'
 $candidate=$completed.candidate
 Check ($candidate.rootId -ceq 'stage' -and $candidate.relativePath -cmatch '^reviewed-pps-(rf20|nvenc-cq24)-[a-f0-9]{32}\.mkv$' -and
  (Sha (Join-Path $stage $candidate.relativePath)) -ceq $candidate.sha256 -and
  (Get-Item -LiteralPath (Join-Path $stage $candidate.relativePath)).Length -eq $candidate.observation.bytes) 'Exact staged candidate bytes verified'
 Check ((Inventory $sourceRoot) -ceq $sourceBefore -and (Sha $PlanPath) -ceq $ApprovedPlanSha256 -and
  (Sha $plan.invocationPath) -ceq $plan.invocationBytesSha256 -and
  (Sha (Join-Path $fixture 'source-proof.json')) -ceq $plan.generatedEvidenceSha256) 'Original generated source and approved inputs unchanged'
 $terminal=$true
 $process.StandardInput.WriteLine('stop');$process.StandardInput.Flush();$process.StandardInput.Close()
 Check ($process.WaitForExit(65000) -and $process.ExitCode -eq 0) 'Owned contained workspace stopped cleanly'
 $closed=$false
 try{[void](Invoke-WebRequest "$base/api/health" -NoProxy -TimeoutSec 2 -SkipHttpErrorCheck)}catch{$closed=$true}
 Check $closed 'Separate candidate loopback listener closed'
 Check (@(Get-ChildItem -LiteralPath $stage -Force).Count -eq 1 -and !(Test-Path -LiteralPath (Join-Path $stage ($candidate.relativePath+'.partial')))) 'Only exact final staged candidate retained'
 Check ((Inventory (Join-Path $SyntheticHome 'events')) -ceq $journalBefore -and
  (Inventory (Join-Path $SyntheticHome 'worker-state')) -ceq $workerBefore -and
  (Inventory (Join-Path $SyntheticHome 'configuration')) -ceq $configBefore -and
  !(Test-Path -LiteralPath (Join-Path $parent 'catalog')) -and
  (Invoke-RestMethod "$catalog/api/settings" -NoProxy|ConvertTo-Json -Depth 8 -Compress) -ceq ($settings|ConvertTo-Json -Depth 8 -Compress)) 'Ordinary synthetic installation/catalog state unchanged'
 $result=@{passed=$true;inventedOnly=$true;archiveEligible=$false;profile=$plan.command.profile;planSha256=$ApprovedPlanSha256;
  manifestSha256=$ApprovedReleaseManifestSha256;catalogAuthoritySha256=$ApprovedCurrencyAuthoritySha256;sourceSha256=$sourceSha;candidateSha256=$candidate.sha256;terminalReceiptSha256=$completed.signedReceiptSha256;checks=$checks}
 $result|ConvertTo-Json -Depth 8|Set-Content -LiteralPath (Join-Path $EvidenceRoot 'installed-candidate-result.json') -Encoding utf8NoBOM
}finally{
 if($null -ne $process){
  if(!$process.HasExited){try{$process.StandardInput.Close()}catch{};if(!$process.WaitForExit(65000)){$process.Kill($true);[void]$process.WaitForExit(10000)}}
  if($process.HasExited){
   # Manager reports fixed sanitized operations/codes. Retain even early failure.
   $outText=$stdout.GetAwaiter().GetResult();$errText=$stderr.GetAwaiter().GetResult()
   $outText.Substring(0,[Math]::Min(16384,$outText.Length))|Set-Content -LiteralPath (Join-Path $EvidenceRoot 'candidate-manager-stdout.log') -Encoding utf8
   $errText.Substring(0,[Math]::Min(16384,$errText.Length))|Set-Content -LiteralPath (Join-Path $EvidenceRoot 'candidate-manager-stderr.log') -Encoding utf8
   @{exitCode=$process.ExitCode;terminal=$terminal}|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $EvidenceRoot 'candidate-manager-exit.json') -Encoding utf8NoBOM
  }
  $process.Dispose()
 }
}
$result|ConvertTo-Json -Depth 8
