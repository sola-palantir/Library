param(
  [Parameter(Mandatory=$true)][string]$InvocationJson,
  [string]$ApprovedInvocationSha256,
  [string]$ApprovedCommandSha256,
  [switch]$ShowDigest
)
$ErrorActionPreference='Stop'
if(-not $IsWindows -or -not [Environment]::Is64BitProcess -or [Environment]::Version.Major -lt 10){throw 'Windows x64 PowerShell with .NET >=10 required.'}
foreach($file in @('Library.Execution.dll','Library.Companion.dll','Rf20Harness.dll')){
  [Reflection.Assembly]::LoadFrom((Join-Path $PSScriptRoot $file))|Out-Null
}
if(-not [IO.Path]::IsPathFullyQualified($InvocationJson)){throw 'Absolute canonical invocation JSON path required.'}
if($ShowDigest){
  if($ApprovedInvocationSha256 -or $ApprovedCommandSha256){throw 'Choose digest-only preview or exact approved candidate invocation.'}
  [ReviewedPpsLocalInvocation]::ShowDigest($InvocationJson)
}else{
  if(-not $ApprovedInvocationSha256 -or -not $ApprovedCommandSha256){throw 'Both independently supplied exact local SHA-256 approvals required.'}
  [ReviewedPpsLocalInvocation]::Run($InvocationJson,$ApprovedInvocationSha256,$ApprovedCommandSha256)
}
