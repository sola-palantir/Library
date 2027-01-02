# Hosted Windows, invented source proof + local plan only. No native candidate
# execution, no user source, no production or archive authority.
[CmdletBinding()] param(
 [Parameter(Mandatory)][string]$Package,
 [Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedCommit,
 [Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedTree,
 [Parameter(Mandatory)][string]$PinnedToolArchive,
 [Parameter(Mandatory)][string]$EvidenceRoot
)
$ErrorActionPreference='Stop';Set-StrictMode -Version Latest
function Require([bool]$ok,[string]$detail){if(!$ok){throw $detail}}
function Sha([string]$p){(Get-FileHash -LiteralPath $p -Algorithm SHA256).Hash.ToLowerInvariant()}
Require ($IsWindows -and [Environment]::Is64BitProcess) 'Windows x64 invented proof only'
$Package=[IO.Path]::GetFullPath($Package);$PinnedToolArchive=[IO.Path]::GetFullPath($PinnedToolArchive);$EvidenceRoot=[IO.Path]::GetFullPath($EvidenceRoot)
Require ((Split-Path $EvidenceRoot -Leaf) -cmatch '^library-catalog-proof-ci-[a-f0-9]{32}$' -and !(Test-Path -LiteralPath $EvidenceRoot)) 'Fresh proof-only qualification root required'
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
$parent=Join-Path $EvidenceRoot ('library-candidate-full-title-'+[Guid]::NewGuid().ToString('N'))
$sourceParent=Join-Path $EvidenceRoot ('library-candidate-full-title-synthetic-source-'+[Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $parent,$sourceParent|Out-Null
$manager=Join-Path $Package 'manager/Library.Manager.exe';$companion=Join-Path $Package 'companion/Library.Companion.exe';$prep=Join-Path $Package 'prep/NativeReceiptQualification.exe'
$log=& $prep --prepare-managed-catalog $parent $sourceParent $tools $manager $companion CPU 2>&1
$code=$LASTEXITCODE;$log|Set-Content -LiteralPath (Join-Path $EvidenceRoot 'prep.log') -Encoding utf8
Require ($code -eq 0) 'Actual invented catalog proof/plan preparation failed'
$planPath=Join-Path $parent 'managed-candidate-plan.json';$plan=Get-Content -LiteralPath $planPath -Raw|ConvertFrom-Json
$selection=Join-Path $parent 'invocation/catalog-selection.json';$proof=Join-Path $parent 'invocation/source-proof.json'
Require ($plan.installationCommit -ceq $ExpectedCommit -and $plan.installationTree -ceq $ExpectedTree -and $plan.scope -ceq 'admin-reviewed-strict-full-title-v1' -and $plan.catalogSelectionSha256 -ceq (Sha $selection) -and $plan.generatedEvidenceSha256 -ceq (Sha $proof)) 'Exact catalog-bound native plan differs'
$sourceProof=Get-Content -LiteralPath $proof -Raw|ConvertFrom-Json
Require ($sourceProof.core.source.relativePath -ceq 'invented.mkv' -and $sourceProof.core.frames.count -eq 48 -and $sourceProof.containerPps.variantCount -eq 2 -and !$sourceProof.executable -and !$sourceProof.archiveEligible) 'Exact invented strict source proof differs'
Require (!(Test-Path -LiteralPath (Join-Path $parent 'catalog')) -and !(Test-Path -LiteralPath (Join-Path $parent 'controller-state')) -and @(Get-ChildItem -LiteralPath (Join-Path $parent 'invocation/receipt-worker-state') -Force).Count -eq 0 -and @(Get-ChildItem -LiteralPath (Join-Path $parent 'invocation/receipt-worker-stage') -Force).Count -eq 0) 'Proof-only run must not create a job or candidate'
$result=[ordered]@{commit=$ExpectedCommit;tree=$ExpectedTree;packageManifestSha256=(Sha (Join-Path $Package 'manifest.json'));planSha256=(Sha $planPath);selectionSha256=(Sha $selection);proofSha256=(Sha $proof);nativeSourceSha256=$sourceProof.core.source.sha256;frames=$sourceProof.core.frames.count;ppsVariants=$sourceProof.containerPps.variantCount;actualNativeProof=$true;wrongSelectionDigestRefused=$true;actualCandidateExecuted=$false;realMediaTouched=$false;archiveEligible=$false;production=$false}
$result|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $EvidenceRoot 'evidence.json') -Encoding utf8
$result|ConvertTo-Json
