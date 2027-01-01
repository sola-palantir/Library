param(
    [Parameter(Mandatory=$true)][string]$InvocationJson,
    [Parameter(Mandatory=$true)][string]$EvidenceDirectory,
    [Parameter(Mandatory=$true)][string]$ApprovedManifestSha256,
    [Parameter(Mandatory=$true)][string]$ApprovedInvocationSha256,
    [Parameter(Mandatory=$true)][string]$ApprovedReviewSha256,
    [Parameter(Mandatory=$true)][string]$ApprovedHistoricalInvocationSha256,
    [Parameter(Mandatory=$true)][string]$ApprovedHistoricalCommandSha256,
    [Parameter(Mandatory=$true)][string]$ApprovedSourceProofSha256,
    [Parameter(Mandatory=$true)][string]$ApprovedCandidateSha256,
    [Parameter(Mandatory=$true)][string]$ApprovedRecoveryEvidenceSha256,
    [switch]$Reconcile
)
$ErrorActionPreference='Stop'
if(-not $IsWindows -or -not [Environment]::Is64BitProcess -or [Environment]::Version.Major -lt 10){throw 'Windows x64 PowerShell 7 with .NET >=10 required.'}
$approvals=@($ApprovedManifestSha256,$ApprovedInvocationSha256,$ApprovedReviewSha256,$ApprovedHistoricalInvocationSha256,$ApprovedHistoricalCommandSha256,$ApprovedSourceProofSha256,$ApprovedCandidateSha256,$ApprovedRecoveryEvidenceSha256)
if(@($approvals|Where-Object { $_ -cmatch '^[0-9a-f]{64}$' }).Count -ne 8){throw 'All eight exact lowercase SHA-256 approvals required.'}
# Verify complete package ZIP and manifest independently before invoking.
# Recheck exact manifest and fixed script/DLL members before loading.
$manifestPath=Join-Path $PSScriptRoot 'manifest.json'
$manifestFile=Get-Item -LiteralPath $manifestPath
if($manifestFile.Length -le 0 -or $manifestFile.Length -gt 524288 -or ($manifestFile.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0 -or
    (Get-FileHash -LiteralPath $manifestPath -Algorithm SHA256).Hash.ToLowerInvariant() -cne $ApprovedManifestSha256){throw 'Exact approved manifest differs.'}
$manifest=Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json -Depth 16
foreach($file in @('Library.Execution.dll','Library.Companion.dll','Rf20Harness.dll','run-reviewed-pps-abandoned-completion.ps1','run-reviewed-pps-abandoned-completion-supervised.ps1')){
    $entry=@($manifest.files | Where-Object { $_.path -ceq $file })
    $path=Join-Path $PSScriptRoot $file
    $info=Get-Item -LiteralPath $path
    if($entry.Count -ne 1 -or $info.PSIsContainer -or ($info.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0 -or $info.Length -ne $entry[0].bytes -or
        (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant() -cne $entry[0].sha256){throw 'Exact fixed package member differs.'}
}
foreach($file in @('Library.Execution.dll','Library.Companion.dll','Rf20Harness.dll')){
    [Reflection.Assembly]::LoadFrom((Join-Path $PSScriptRoot $file))|Out-Null
}
$result=[AbandonedRecoverySupervisor]::RunCompletion($PSScriptRoot,$InvocationJson,$EvidenceDirectory,$ApprovedManifestSha256,$ApprovedInvocationSha256,$ApprovedReviewSha256,$ApprovedHistoricalInvocationSha256,$ApprovedHistoricalCommandSha256,$ApprovedSourceProofSha256,$ApprovedCandidateSha256,$ApprovedRecoveryEvidenceSha256,[bool]$Reconcile)
$result
if(-not (($result | ConvertFrom-Json).completed)){exit 3}
