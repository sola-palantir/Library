param(
  [Parameter(Mandatory=$true)][string]$InvocationJson,
  [string]$ApprovedInvocationSha256,
  [string]$ApprovedReviewSha256,
  [string]$ApprovedSourceProofSha256,
  [string]$ApprovedDiagnosticSha256,
  [switch]$ShowDigest
)
$ErrorActionPreference='Stop'
if(-not $IsWindows -or -not [Environment]::Is64BitProcess -or [Environment]::Version.Major -lt 10){throw 'Windows x64 PowerShell with .NET >=10 required.'}
foreach($file in @('Library.Execution.dll','Library.Companion.dll','Rf20Harness.dll')){
  [Reflection.Assembly]::LoadFrom((Join-Path $PSScriptRoot $file))|Out-Null
}
if(-not [IO.Path]::IsPathFullyQualified($InvocationJson)){throw 'Absolute canonical invocation JSON path required.'}
if($ShowDigest){
  if($ApprovedInvocationSha256 -or $ApprovedReviewSha256 -or $ApprovedSourceProofSha256 -or $ApprovedDiagnosticSha256){throw 'Choose digest-only preview or exact approved diagnostic.'}
  [DtsDurationDiagnosticHarness]::ShowDigest($InvocationJson)
}else{
  if(-not $ApprovedInvocationSha256 -or -not $ApprovedReviewSha256 -or -not $ApprovedSourceProofSha256 -or -not $ApprovedDiagnosticSha256){throw 'All four exact SHA-256 approvals required.'}
  [DtsDurationDiagnosticHarness]::Run($InvocationJson,$ApprovedInvocationSha256,$ApprovedReviewSha256,$ApprovedSourceProofSha256,$ApprovedDiagnosticSha256)
}
