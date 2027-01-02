# Actual Windows/Docker Desktop upgrade and installed Recovery Workspace rehearsal.
# Invented-only. Never point at a live installation, media roots or production
# catalog. Baseline and candidate manifests must be independently approved.
[CmdletBinding()] param(
 [Parameter(Mandatory)][string]$BaselineBundle,
 [Parameter(Mandatory)][string]$ApprovedBaselineManifestSha256,
 [Parameter(Mandatory)][string]$CandidateBundle,
 [Parameter(Mandatory)][string]$ApprovedCandidateManifestSha256,
 [Parameter(Mandatory)][string]$QualificationPackage,
 [Parameter(Mandatory)][string]$ApprovedQualificationManifestSha256,
 [Parameter(Mandatory)][string]$EvidenceRoot,
 [ValidateRange(1024,65535)][int]$CatalogPort=5108,
 [ValidateRange(1024,65535)][int]$RestorePort=5109,
 [ValidateRange(1024,65535)][int]$RecoveryPort=5110
)
$ErrorActionPreference='Stop'
function Require([bool]$condition,[string]$message){if(!$condition){throw $message}}
function Sha([string]$path){(Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant()}
Require ($IsWindows -and [Environment]::Is64BitProcess) 'Windows x64 rehearsal only'
Require (@($CatalogPort,$RestorePort,$RecoveryPort|Select-Object -Unique).Count -eq 3) 'Distinct isolated loopback ports required'
$BaselineBundle=[IO.Path]::GetFullPath($BaselineBundle);$CandidateBundle=[IO.Path]::GetFullPath($CandidateBundle);$QualificationPackage=[IO.Path]::GetFullPath($QualificationPackage);$EvidenceRoot=[IO.Path]::GetFullPath($EvidenceRoot)
Require (!(Test-Path -LiteralPath $EvidenceRoot)) 'Use a new rehearsal evidence parent; never adopt existing installation'
Require ((Split-Path -Leaf $EvidenceRoot) -cmatch '^library-installed-recovery-rehearsal-[0-9a-f]{32}$') 'Dedicated named rehearsal evidence parent required'
function Disjoint([string]$a,[string]$b){
 $cmp=[StringComparison]::OrdinalIgnoreCase
 !$a.Equals($b,$cmp) -and !$a.StartsWith($b.TrimEnd('\')+'\',$cmp) -and !$b.StartsWith($a.TrimEnd('\')+'\',$cmp)
}
foreach($bundle in @($BaselineBundle,$CandidateBundle,$QualificationPackage)){
 Require ((Test-Path -LiteralPath $bundle -PathType Container) -and (Disjoint $bundle $EvidenceRoot)) 'Trusted bundle must be external to invented rehearsal'
 for($directory=Get-Item -LiteralPath $bundle;$null -ne $directory;$directory=$directory.Parent){Require (!(($directory.Attributes -band [IO.FileAttributes]::ReparsePoint))) 'Unexpected reparse parent'}
}
function Verify-Manifest([string]$root,[string]$file,[string]$approved){
 Require ($approved -cmatch '^[a-f0-9]{64}$') 'Exact trusted manifest SHA-256 required'
 $path=Join-Path $root $file
 Require ((Sha $path) -ceq $approved) 'Approved manifest SHA-256 differs'
 $manifest=Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
 $names=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase);[void]$names.Add($file)
 foreach($entry in $manifest.files){
  $relative=[string]$entry.path
  Require ($relative -cmatch '^[A-Za-z0-9_.+/-]+$' -and !$relative.StartsWith('/') -and !($relative.Split('/') -contains '..') -and !($relative.Split('/') -contains '.')) 'Unsafe inventory path'
  Require ($names.Add($relative)) 'Duplicate manifest path'
  $artifact=Get-Item -LiteralPath (Join-Path $root $relative)
  Require (!$artifact.PSIsContainer -and !(($artifact.Attributes -band [IO.FileAttributes]::ReparsePoint)) -and $artifact.Length -eq $entry.bytes -and (Sha $artifact.FullName) -ceq $entry.sha256) 'Manifest artifact differs'
 }
 foreach($item in Get-ChildItem -LiteralPath $root -Recurse -Force){
  Require (!(($item.Attributes -band [IO.FileAttributes]::ReparsePoint))) 'Unexpected reparse package entry'
  if(!$item.PSIsContainer){Require ($names.Contains([IO.Path]::GetRelativePath($root,$item.FullName).Replace('\','/'))) 'Unlisted package file'}
 }
 return $manifest
}
$old=Verify-Manifest $BaselineBundle 'release.json' $ApprovedBaselineManifestSha256
$new=Verify-Manifest $CandidateBundle 'release.json' $ApprovedCandidateManifestSha256
$q=Verify-Manifest $QualificationPackage 'manifest.json' $ApprovedQualificationManifestSha256
Require ($new.recoveryWorkspace -ceq 'installed-staging-recovery-v1' -and $new.sourceCommit -ceq $q.source_commit -and $new.sourceTree -ceq $q.git_tree -and $new.version -ne $old.version) 'Recovery and normal release provenance must match exact newer candidate'
foreach($port in @($CatalogPort,$RestorePort,$RecoveryPort)){
 $listener=[Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,$port)
 try{$listener.Start()}finally{$listener.Stop()}
}
New-Item -ItemType Directory -Path $EvidenceRoot | Out-Null
$deployment=Join-Path $EvidenceRoot 'deployment';$testHome=Join-Path $deployment 'installation'
$manager=Join-Path $CandidateBundle 'manager/Library.Manager.exe'
$catalogUrl="http://127.0.0.1:$CatalogPort";$recoveryUrl="http://127.0.0.1:$RecoveryPort"
$checks=[Collections.Generic.List[string]]::new();$process=$null;$stdout=$null;$stderr=$null
function Check([bool]$condition,[string]$label){Require $condition $label;$checks.Add($label)}
function State([string]$path){
 $latest=Get-ChildItem -LiteralPath (Join-Path $path 'events') -Filter '*.json' | Sort-Object Name | Select-Object -Last 1
 (Get-Content -LiteralPath $latest.FullName -Raw | ConvertFrom-Json).state
}
function Invoke-Manager([string[]]$arguments,[bool]$shouldFail=$false,[string]$exe=$manager){
 $output=& $exe @arguments 2>&1
 $exit=$LASTEXITCODE
 $output|Out-File -LiteralPath (Join-Path $EvidenceRoot 'manager.log') -Append -Encoding utf8
 Require (($exit -ne 0) -eq $shouldFail) 'Unexpected isolated Manager exit'
}
function Inventory([string]$path){
 @(Get-ChildItem -LiteralPath $path -Recurse -File | Sort-Object FullName | ForEach-Object{[IO.Path]::GetRelativePath($path,$_.FullName)+' '+(Sha $_.FullName)}) -join "`n"
}
try{
 # Existing exact real Docker install/backup/upgrade/restore qualification;
 # uses only the new evidence child and stops only its owned test containers.
 & (Join-Path $PSScriptRoot 'qualify-deployment.ps1') -BundleA $BaselineBundle -BundleB $CandidateBundle -EvidenceRoot $deployment -Port $CatalogPort -RestorePort $RestorePort | Out-File -LiteralPath (Join-Path $EvidenceRoot 'deployment-output.log') -Encoding utf8
 Require (Test-Path -LiteralPath (Join-Path $deployment 'result.json')) 'Exact isolated upgrade/restore qualification did not complete'
 $state=State $testHome
 Check ($state.phase -ceq 'Ready' -and $state.candidate.version -ceq $new.version -and $state.previous.version -ceq $old.version -and $state.candidate.manifestSha256 -ceq $ApprovedCandidateManifestSha256 -and $state.candidate.volume -ne $state.previous.volume) 'Ready exact new retained release; old volume preserved'
 Invoke-Manager @('start',$testHome)
 $ready=Invoke-RestMethod "$catalogUrl/api/deployment/readiness"
 $execution=Invoke-RestMethod "$catalogUrl/api/execution"
 Check ($ready.ready -and !$ready.production -and !$ready.pairing -and !$execution.candidateQueueEnabled -and (Invoke-RestMethod "$catalogUrl/api/settings").preferences.seedRetentionDays -eq 23) 'Normal catalog and settings retained; candidate execution disabled'
 $normalQueue=Invoke-WebRequest "$catalogUrl/api/native-candidates" -SkipHttpErrorCheck
 Check ($normalQueue.StatusCode -eq 404) 'Normal native queue remains unavailable'
 $journalBefore=Inventory (Join-Path $testHome 'events');$workerBefore=Inventory (Join-Path $testHome 'worker-state');$configurationBefore=Inventory (Join-Path $testHome 'configuration')
 $release=Join-Path $testHome ([string]$state.candidate.directory)
 $workspace=Join-Path $release 'recovery-workspace'
 $recoveryManager=Join-Path $workspace 'manager/Library.Manager.exe'
 # Existing exact-head qualification preparer is used only for deliberately
 # invalid invented proof, not shipped in or callable from operator release.
 $test=Join-Path $EvidenceRoot ('library-managed-recovery-refusal-'+[Guid]::NewGuid().ToString('N'))
 New-Item -ItemType Directory -Path $test|Out-Null
 $prep=& (Join-Path $QualificationPackage 'prep/NativeReceiptQualification.exe') --prepare-managed-recovery-refusal $test (Join-Path $workspace 'manager/Library.Manager.exe') (Join-Path $workspace 'companion/Library.Companion.exe')
 Require ($LASTEXITCODE -eq 0) 'Generated refusal plan preparation failed'
 $prepared=$prep|ConvertFrom-Json
 Check ($prepared.inventedRefusalOnly -eq $true -and (Sha $prepared.planPath) -ceq $prepared.planSha256) 'Exact generated refusal plan points at installed apphosts'
 Invoke-Manager @('recovery-open',$testHome,$prepared.planPath,('e'*64),"$RecoveryPort") $true $recoveryManager
 Invoke-Manager @('recovery-open',$testHome,$prepared.planPath,$prepared.planSha256,"$CatalogPort") $true $recoveryManager
 Check (!(Test-Path -LiteralPath (Join-Path $prepared.parent 'recovery-controller-state'))) 'Wrong digest and normal catalog port refused before claim'
 $start=[Diagnostics.ProcessStartInfo]::new()
 $start.FileName=$recoveryManager;$start.UseShellExecute=$false;$start.CreateNoWindow=$true;$start.RedirectStandardInput=$true;$start.RedirectStandardOutput=$true;$start.RedirectStandardError=$true
 foreach($arg in @('recovery-open',$testHome,[string]$prepared.planPath,[string]$prepared.planSha256,[string]$RecoveryPort)){[void]$start.ArgumentList.Add($arg)}
 $process=[Diagnostics.Process]::Start($start);$stdout=$process.StandardOutput.ReadToEndAsync();$stderr=$process.StandardError.ReadToEndAsync()
 $view=$null
 for($i=0;$i -lt 240;$i++){
  Require (!$process.HasExited) 'Installed Manager exited before recovery workspace admission'
  try{$response=Invoke-WebRequest "$recoveryUrl/api/native-candidates" -TimeoutSec 2 -SkipHttpErrorCheck;if($response.StatusCode -eq 200){$view=$response.Content|ConvertFrom-Json;break}}catch{}
  Start-Sleep -Milliseconds 250
 }
 Check ($null -ne $view -and $view.mode -ceq 'managed-recovery' -and $view.recovery.status -ceq 'queued' -and $view.recovery.launchAllowed) 'Installed Manager launches real isolated Recovery Workspace'
 $execution=Invoke-RestMethod "$recoveryUrl/api/execution"
 Check ($execution.workspaceMode -ceq 'recovery' -and $execution.candidateQueueEnabled) 'Dedicated Recovery workspace mode'
 foreach($path in @('/api/catalog','/api/settings','/api/jobs','/api/deployment/readiness','/api/updates','/api/integrations/qbittorrent')){
  $response=Invoke-WebRequest "$recoveryUrl$path" -SkipHttpErrorCheck
  Check ($response.StatusCode -eq 404) "Recovery host refuses ordinary catalog route $path"
 }
 foreach($path in @('/api/deployment/quiesce','/api/jobs','/api/integrations/qbittorrent')){
  $response=Invoke-WebRequest "$recoveryUrl$path" -Method Post -ContentType 'application/json' -Body '{}' -SkipHttpErrorCheck
  Check ($response.StatusCode -eq 404) "Recovery host refuses ordinary mutation route $path"
 }
 Check (!(Test-Path -LiteralPath (Join-Path $prepared.parent 'catalog'))) 'Dedicated Recovery host never creates ordinary catalog state'
 # The foreground Manager owns the existing maintenance lock; no real
 # update, backup or stop can proceed concurrently with native recovery.
 Invoke-Manager @('backup',$testHome) $true
 Check ((Invoke-RestMethod "$catalogUrl/api/deployment/readiness").ready -and (Invoke-RestMethod "$catalogUrl/api/settings").preferences.seedRetentionDays -eq 23) 'Catalog remains healthy while foreground recovery lease blocks backup'
 $route="$recoveryUrl/api/native-candidates/$($view.recovery.jobId)/recover"
 $body=@{expectedRevision=$view.recovery.revision;commandSha256=$view.recovery.commandSha256;recoveryPlanSha256=$view.recovery.recoveryPlanSha256}
 $response=Invoke-WebRequest $route -Method Post -ContentType 'application/json' -Body ($body|ConvertTo-Json -Compress) -SkipHttpErrorCheck
 Check ($response.StatusCode -eq 403) 'Missing recovery token refused'
 $headers=@{'X-Qualification-Control'=$view.controlToken};$wrong=$body.Clone();$wrong.recoveryPlanSha256='a'*64
 $response=Invoke-WebRequest $route -Method Post -ContentType 'application/json' -Headers $headers -Body ($wrong|ConvertTo-Json -Compress) -SkipHttpErrorCheck
 Check ($response.StatusCode -eq 409) 'Wrong recovery digest refused'
 $response=Invoke-WebRequest $route -Method Post -ContentType 'application/json' -Headers $headers -Body ($body|ConvertTo-Json -Compress) -SkipHttpErrorCheck
 Check ($response.StatusCode -eq 202) 'Exact reviewed invented refusal launch accepted'
 for($i=0;$i -lt 240;$i++){
  $view=Invoke-RestMethod "$recoveryUrl/api/native-candidates" -TimeoutSec 5
  if($view.recovery.status -ceq 'review-required'){break}
  Require ($view.recovery.status -cne 'recovery-completed') 'Invalid invented proof unexpectedly completed'
  Start-Sleep -Milliseconds 250
 }
 Check ($view.recovery.status -ceq 'review-required' -and !$view.recovery.launchAllowed -and $null -eq $view.recovery.completedCandidate -and $null -eq $view.recovery.resultSha256) 'Native refusal retained, no accepted staging result'
 $response=Invoke-WebRequest $route -Method Post -ContentType 'application/json' -Headers $headers -Body ($body|ConvertTo-Json -Compress) -SkipHttpErrorCheck
 Check ($response.StatusCode -eq 409) 'One-attempt replay refusal'
 $controller=Join-Path $prepared.parent 'recovery-controller-state';$exitEvent=$null
 for($i=0;$i -lt 120;$i++){
  $events=@(Get-ChildItem -LiteralPath $controller -Filter '*.json'|Sort-Object Name|ForEach-Object{Get-Content -LiteralPath $_.FullName -Raw|ConvertFrom-Json})
  $exitEvent=@($events|Where-Object kind -eq 'manager-exited')
  if($exitEvent.Count -eq 1){break};Start-Sleep -Milliseconds 250
 }
 Check ($exitEvent.Count -eq 1 -and $exitEvent[0].payload.exitCode -ne 0 -and $exitEvent[0].payload.workerRefused -and !($events.kind -contains 'accepted-staged-recovery')) 'Actual pinned Manager/Companion refusal and nonzero exit observed'
 Check ((Sha $prepared.original) -ceq $prepared.sourceSha256 -and (Sha $prepared.partialPath) -ceq $prepared.partialSha256 -and [IO.Directory]::GetFileSystemEntries($prepared.state).Length -eq 0 -and [IO.Directory]::GetFileSystemEntries($prepared.stage).Length -eq 1) 'Invented source/partial/native state unchanged'
 # Foreground Manager private stop closes only its owned job/process tree.
 $process.StandardInput.WriteLine('stop');$process.StandardInput.Flush();$process.StandardInput.Close()
 Check ($process.WaitForExit(65000) -and $process.ExitCode -eq 0) 'Installed recovery workspace stopped cleanly'
 $stdout.GetAwaiter().GetResult()|Set-Content -LiteralPath (Join-Path $EvidenceRoot 'recovery-manager-stdout.log') -Encoding utf8
 $stderr.GetAwaiter().GetResult()|Set-Content -LiteralPath (Join-Path $EvidenceRoot 'recovery-manager-stderr.log') -Encoding utf8
 $children=@(Get-CimInstance Win32_Process|Where-Object{$_.ExecutablePath -and $_.ExecutablePath.StartsWith($workspace.TrimEnd('\')+'\',[StringComparison]::OrdinalIgnoreCase)})
 Check ($children.Count -eq 0) 'No installed recovery API/Manager/Companion process remains'
 $listenerClosed=$false
 try{[void](Invoke-WebRequest "$recoveryUrl/api/health" -TimeoutSec 2 -SkipHttpErrorCheck)}catch{$listenerClosed=$true}
 Check $listenerClosed 'Separate recovery listener stopped'

 Check ((Inventory (Join-Path $testHome 'events')) -ceq $journalBefore -and (Inventory (Join-Path $testHome 'worker-state')) -ceq $workerBefore -and (Inventory (Join-Path $testHome 'configuration')) -ceq $configurationBefore -and (State $testHome).candidate.volume -ceq $state.candidate.volume) 'Normal update journal/configuration/worker state and catalog volume unchanged by recovery'
 Check ((Invoke-RestMethod "$catalogUrl/api/settings").preferences.seedRetentionDays -eq 23 -and (Invoke-RestMethod "$catalogUrl/api/deployment/readiness").ready) 'Normal catalog remains available after recovery shutdown'
 Invoke-Manager @('status',$testHome)
 $checks.Add('Ordinary Manager lease available again after clean shutdown')
 Invoke-Manager @('recovery-open',$testHome,$prepared.planPath,$prepared.planSha256,"$RecoveryPort") $true $recoveryManager
 Check ((Inventory (Join-Path $testHome 'events')) -ceq $journalBefore) 'Existing recovery controller attempt cannot be relaunched'
 @{passed=$checks;inventedRefusalOnly=$true;baselineVersion=$old.version;candidateVersion=$new.version;commit=$new.sourceCommit;tree=$new.sourceTree;manifestSha256=$ApprovedCandidateManifestSha256;recoveryPlanSha256=$prepared.planSha256;normalCatalogUntouchedByRecovery=$true;archiveEligible=$false;realMediaTouched=$false;production=$false;deploymentEvidence=(Join-Path $deployment 'result.json')}|ConvertTo-Json -Depth 8|Set-Content -LiteralPath (Join-Path $EvidenceRoot 'installed-recovery-result.json') -Encoding utf8
}finally{
 if($null -ne $process){
  if(!$process.HasExited){try{$process.StandardInput.Close()}catch{};if(!$process.WaitForExit(50000)){$process.Kill($true);[void]$process.WaitForExit(10000)}}
  # The native Manager emits only fixed bounded phase/Win32/exit categories;
  # child output remains sunk. Preserve diagnostics even when admission fails.
  if($process.HasExited){
   if($null -ne $stdout -and $stdout.IsCompletedSuccessfully){$log=$stdout.Result;if($log.Length -le 16384){$log|Set-Content -LiteralPath (Join-Path $EvidenceRoot 'recovery-manager-stdout.log') -Encoding utf8}}
   if($null -ne $stderr -and $stderr.IsCompletedSuccessfully){$log=$stderr.Result;if($log.Length -le 16384){$log|Set-Content -LiteralPath (Join-Path $EvidenceRoot 'recovery-manager-stderr.log') -Encoding utf8}}
   @{exitCode=$process.ExitCode}|ConvertTo-Json -Compress|Set-Content -LiteralPath (Join-Path $EvidenceRoot 'recovery-manager-exit.json') -Encoding utf8
  }
  $process.Dispose()
 }
 # Only the synthetic test home recorded by this runner; never use a global
 # Docker restart or stop unrelated containers. Retain volumes and evidence.
 if(Test-Path -LiteralPath (Join-Path $testHome 'installation.json')){
  $id=(Get-Content -LiteralPath (Join-Path $testHome 'installation.json') -Raw|ConvertFrom-Json).id
  Require ($id -cmatch '^[a-f0-9]{32}$') 'Unexpected test installation identifier'
  $containers=& docker container ls --all --filter "label=com.library.install=$id" --format '{{.Names}}'
  foreach($container in $containers){if($container){& docker stop --time 30 $container|Out-Null}}
 }
}
Get-Content -LiteralPath (Join-Path $EvidenceRoot 'installed-recovery-result.json') -Raw
