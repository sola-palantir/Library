param(
  [Parameter(Mandatory=$true)][string]$InvocationJson,
  [string]$ApprovedInvocationSha256,
  [string]$ApprovedReviewSha256,
  [string]$ApprovedHistoricalCommandSha256,
  [string]$ApprovedSourceProofSha256,
  [string]$ApprovedHistoricalInvocationSha256,
  [string]$ApprovedCandidateSha256,
  [string]$ApprovedRecoveryEvidenceSha256,
  [switch]$Reconcile,
  [switch]$ShowDigest
)
$ErrorActionPreference='Stop'
if(-not $IsWindows -or -not [Environment]::Is64BitProcess -or [Environment]::Version.Major -lt 10){throw 'Windows x64 PowerShell with .NET >=10 required.'}
foreach($file in @('Library.Execution.dll','Library.Companion.dll','Rf20Harness.dll')){
  [Reflection.Assembly]::LoadFrom((Join-Path $PSScriptRoot $file))|Out-Null
}
if(-not [IO.Path]::IsPathFullyQualified($InvocationJson)){throw 'Absolute canonical invocation JSON path required.'}
$approvals=@($ApprovedInvocationSha256,$ApprovedReviewSha256,$ApprovedHistoricalInvocationSha256,$ApprovedHistoricalCommandSha256,$ApprovedSourceProofSha256,$ApprovedCandidateSha256,$ApprovedRecoveryEvidenceSha256)
if($ShowDigest){
  if($approvals|Where-Object { -not [string]::IsNullOrEmpty($_) }){throw 'Choose digest-only preview or exact approved abandoned staged completion or explicitly approved reconciliation.'}
  [AbandonedReviewedPpsCompletionHarness]::ShowDigest($InvocationJson,[bool]$Reconcile)
}else{
  if(@($approvals|Where-Object { $_ -cmatch '^[0-9a-f]{64}$' }).Count -ne 7){throw 'All seven independently supplied exact lowercase SHA-256 approvals required.'}
  [AbandonedReviewedPpsCompletionHarness]::Run($InvocationJson,$ApprovedInvocationSha256,$ApprovedReviewSha256,$ApprovedHistoricalInvocationSha256,$ApprovedHistoricalCommandSha256,$ApprovedSourceProofSha256,$ApprovedCandidateSha256,$ApprovedRecoveryEvidenceSha256,[bool]$Reconcile)
}
