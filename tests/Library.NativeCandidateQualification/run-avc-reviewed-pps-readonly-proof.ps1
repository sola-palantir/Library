param(
  [Parameter(Mandatory=$true)][string]$InvocationJson,
  [string]$ApprovedInvocationSha256,
  [switch]$ShowDigest
)
$ErrorActionPreference='Stop'
if(-not $IsWindows -or -not [Environment]::Is64BitProcess -or [Environment]::Version.Major -lt 10){throw 'Windows x64 PowerShell with .NET >=10 required.'}
foreach($file in @('Library.Execution.dll','Library.Companion.dll','Rf20Harness.dll')){
  [Reflection.Assembly]::LoadFrom((Join-Path $PSScriptRoot $file))|Out-Null
}
$path = [IO.Path]::GetFullPath($InvocationJson)
if($ShowDigest){
  if($ApprovedInvocationSha256){throw 'Choose digest-only preview or exact approved proof.'}
  [AvcSourceReadOnlyHarness]::ReviewedPpsReviewDigest($path)
}else{
  if(-not $ApprovedInvocationSha256){throw 'Exact locally reviewed invocation SHA-256 required.'}
  [AvcSourceReadOnlyHarness]::RunReviewedPps($path,$ApprovedInvocationSha256)
}
