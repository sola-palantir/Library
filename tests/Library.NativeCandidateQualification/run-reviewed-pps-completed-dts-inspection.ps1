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
  if($ApprovedInvocationSha256 -or $ApprovedCommandSha256){throw 'Choose digest-only preview or exact approved completed DTS inspection.'}
  [ReviewedPpsLocalInvocation]::ShowCompletedDtsInspectionDigest($InvocationJson)
}else{
  if($ApprovedInvocationSha256 -cnotmatch '^[a-f0-9]{64}$' -or $ApprovedCommandSha256 -cnotmatch '^[a-f0-9]{64}$'){throw 'Both independently supplied exact lowercase SHA-256 approvals required.'}
  [ReviewedPpsLocalInvocation]::InspectCompletedDts($InvocationJson,$ApprovedInvocationSha256,$ApprovedCommandSha256)
}
