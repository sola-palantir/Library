# Actual isolated product API/Manager/Companion refusal. No genuine media or
# valid DTS-HD MA evidence; a successful recovery would be a test failure.
[CmdletBinding()] param(
 [Parameter(Mandatory)][string]$Package,
 [Parameter(Mandatory)][string]$TestParent,
 [Parameter(Mandatory)][string]$ApprovedManifestSha256,
 [ValidateRange(1024,65535)][int]$Port=5097
)
$ErrorActionPreference='Stop'
function Require([bool]$condition,[string]$message){if(!$condition){throw $message}}
function Sha([string]$path){(Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant()}
$Package=[IO.Path]::GetFullPath($Package);$TestParent=[IO.Path]::GetFullPath($TestParent)
Require ([IO.Directory]::Exists($TestParent) -and [IO.Directory]::GetFileSystemEntries($TestParent).Length -eq 0) 'Fresh invented scratch required'
Require ((Split-Path -Leaf $TestParent) -cmatch '^library-managed-recovery-refusal-[0-9a-f]{32}$') 'Named invented scratch required'
$manifestPath=Join-Path $Package 'manifest.json';Require ((Sha $manifestPath) -ceq $ApprovedManifestSha256) 'Manifest digest differs'
$manifest=Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
$expected=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
[void]$expected.Add('manifest.json')
foreach($entry in $manifest.files){
 $rel=[string]$entry.path
 Require ($rel -cmatch '^[A-Za-z0-9_.+/-]+$' -and !$rel.StartsWith('/') -and !($rel.Split('/') -contains '..') -and !($rel.Split('/') -contains '.')) 'Unsafe package path'
 Require ($expected.Add($rel)) 'Duplicate package file'
 $path=Join-Path $Package $rel
 $item=Get-Item -LiteralPath $path
 Require (!$item.PSIsContainer -and !(($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) -and $item.Length -eq $entry.bytes -and (Sha $path) -ceq $entry.sha256) 'Manifest file differs'
}
foreach($item in Get-ChildItem -LiteralPath $Package -Recurse -Force){
 Require (!(($item.Attributes -band [IO.FileAttributes]::ReparsePoint))) 'Package reparse point refused'
 if(!$item.PSIsContainer){Require ($expected.Contains([IO.Path]::GetRelativePath($Package,$item.FullName).Replace('\','/'))) 'Unexpected package file'}
}
# The preparer is qualification-only and deliberately creates invalid typed
# proof, which must never yield a completed result. The approved package
# itself is permission to run this bounded invented refusal only.
$preparedRaw=& (Join-Path $Package 'prep/NativeReceiptQualification.exe') --prepare-managed-recovery-refusal $TestParent (Join-Path $Package 'manager/Library.Manager.exe') (Join-Path $Package 'companion/Library.Companion.exe')
Require ($LASTEXITCODE -eq 0) 'Invented-only refusal preparation failed'
$prepared=$preparedRaw | ConvertFrom-Json
Require ($prepared.inventedRefusalOnly -eq $true -and (Sha $prepared.planPath) -ceq $prepared.planSha256) 'Invented plan digest differs'
$parent=[string]$prepared.parent;$plan=Get-Content -LiteralPath $prepared.planPath -Raw | ConvertFrom-Json
$base="http://127.0.0.1:$Port";$process=$null
$settings=@{ASPNETCORE_ENVIRONMENT='CandidateRecovery';Library__CandidateQueueFixture='true';Library__CandidateRecoveryScope='true';Library__ExecutionBackend='windows-worker';Library__DataPath=(Join-Path $parent 'catalog');Library__CandidateManagedPlanPath=$prepared.planPath;Library__CandidateManagedPlanSha256=$prepared.planSha256}
$old=@{}
try{
 foreach($name in $settings.Keys){$old[$name]=[Environment]::GetEnvironmentVariable($name,'Process');[Environment]::SetEnvironmentVariable($name,[string]$settings[$name],'Process')}
 $process=Start-Process -FilePath (Join-Path $Package 'api/Library.Api.exe') -ArgumentList @('--urls',$base) -WorkingDirectory (Join-Path $Package 'api') -RedirectStandardOutput (Join-Path $TestParent 'api-stdout.log') -RedirectStandardError (Join-Path $TestParent 'api-stderr.log') -WindowStyle Hidden -PassThru
 $view=$null
 for($i=0;$i -lt 120;$i++){
  if($process.HasExited){throw 'Actual API exited before recovery admission'}
  try{$response=Invoke-WebRequest -Uri "$base/api/native-candidates" -TimeoutSec 2 -SkipHttpErrorCheck;if($response.StatusCode -eq 200){$view=$response.Content | ConvertFrom-Json;break}}catch{}
  Start-Sleep -Milliseconds 250
 }
 Require ($null -ne $view -and $view.mode -ceq 'managed-recovery' -and $view.recovery.status -ceq 'queued' -and $view.recovery.launchAllowed) 'Actual managed recovery admission unavailable'
 $route="$base/api/native-candidates/$($view.recovery.jobId)/recover"
 $body=@{expectedRevision=$view.recovery.revision;commandSha256=$view.recovery.commandSha256;recoveryPlanSha256=$view.recovery.recoveryPlanSha256}
 $response=Invoke-WebRequest -Uri $route -Method Post -ContentType 'application/json' -Body ($body|ConvertTo-Json -Compress) -SkipHttpErrorCheck
 Require ($response.StatusCode -eq 403) 'Missing control token not refused'
 $headers=@{'X-Qualification-Control'=$view.controlToken}
 $wrong=$body.Clone();$wrong.recoveryPlanSha256='e'*64
 $response=Invoke-WebRequest -Uri $route -Method Post -ContentType 'application/json' -Headers $headers -Body ($wrong|ConvertTo-Json -Compress) -SkipHttpErrorCheck
 Require ($response.StatusCode -eq 409) 'Wrong recovery plan digest not refused'
 $response=Invoke-WebRequest -Uri $route -Method Post -ContentType 'application/json' -Headers $headers -Body ($body|ConvertTo-Json -Compress) -SkipHttpErrorCheck
 Require ($response.StatusCode -eq 202) 'Exact recovery attempt did not launch'
 for($i=0;$i -lt 240;$i++){
  $view=Invoke-RestMethod -Uri "$base/api/native-candidates" -TimeoutSec 5
  if($view.recovery.status -ceq 'review-required'){break}
  Require ($view.recovery.status -ne 'recovery-completed') 'Malformed invented proof unexpectedly completed'
  Start-Sleep -Milliseconds 250
 }
 Require ($view.recovery.status -ceq 'review-required' -and !$view.recovery.launchAllowed -and $null -eq $view.recovery.completedCandidate -and $null -eq $view.recovery.resultSha256) 'Native refusal was not retained safely'
 $response=Invoke-WebRequest -Uri $route -Method Post -ContentType 'application/json' -Headers $headers -Body ($body|ConvertTo-Json -Compress) -SkipHttpErrorCheck
 Require ($response.StatusCode -eq 409) 'Replay unexpectedly accepted'
 for($i=0;$i -lt 120;$i++){
  $event=@(Get-ChildItem -LiteralPath (Join-Path $parent 'recovery-controller-state') -Filter '*.json'|ForEach-Object{Get-Content -LiteralPath $_.FullName -Raw|ConvertFrom-Json}|Where-Object kind -eq 'manager-exited')
  if($event.Count -eq 1){break}; Start-Sleep -Milliseconds 250
 }
 Require ($event.Count -eq 1 -and $event[0].payload.exitCode -ne 0 -and $event[0].payload.workerRefused) 'Actual pinned native worker refusal/exit not observed'
 $journal=@(Get-ChildItem -LiteralPath (Join-Path $parent 'recovery-controller-state') -Filter '*.json'|Sort-Object Name|ForEach-Object{Get-Content -LiteralPath $_.FullName -Raw|ConvertFrom-Json})
 $kinds=@($journal|ForEach-Object{$_.kind})
 Require ($kinds -contains 'admitted' -and $kinds -contains 'claimed' -and $kinds -contains 'manager-launched' -and $kinds -contains 'manager-exited' -and $kinds -contains 'review-required' -and !($kinds -contains 'accepted-staged-recovery')) 'Durable refusal history differs'
 Require ((Sha $prepared.original) -ceq $prepared.sourceSha256 -and (Sha $prepared.partialPath) -ceq $prepared.partialSha256 -and [IO.Directory]::GetFileSystemEntries($prepared.state).Length -eq 0 -and [IO.Directory]::GetFileSystemEntries($prepared.stage).Length -eq 1) 'Invented source/partial/state changed'
 # No history is fabricated and no true successful native proof is claimed.
 $result=@{passed=$true;inventedRefusalOnly=$true;commit=$manifest.source_commit;tree=$manifest.git_tree;planSha256=$prepared.planSha256;status=$view.recovery.status;journalKinds=$kinds;sourceUnchanged=$true;stagingUnchanged=$true;completion=$false}
 [IO.File]::WriteAllText((Join-Path $TestParent 'managed-recovery-refusal-result.json'),($result|ConvertTo-Json -Depth 8),[Text.UTF8Encoding]::new($false))
 $result|ConvertTo-Json -Depth 8
}finally{
 if($null -ne $process -and !$process.HasExited){Stop-Process -Id $process.Id -ErrorAction SilentlyContinue;$process.WaitForExit(10000)|Out-Null}
 foreach($name in $old.Keys){[Environment]::SetEnvironmentVariable($name,$old[$name],'Process')}
}
