param(
  [Parameter(Mandatory=$true)][string]$TestParent,
  [Parameter(Mandatory=$true)][string]$ToolsRoot,
  [Parameter(Mandatory=$true)][ValidateSet('CPU','GPU')][string]$Profile,
  [switch]$OptionalEditorialClock
)
$ErrorActionPreference='Stop'
if(-not $IsWindows -or -not [Environment]::Is64BitProcess -or [Environment]::Version.Major -lt 10){throw 'Windows x64 PowerShell with .NET >=10 required.'}
foreach($file in @('Library.Execution.dll','Library.Companion.dll','Rf20Harness.dll')){
  [Reflection.Assembly]::LoadFrom((Join-Path $PSScriptRoot $file))|Out-Null
}
if($OptionalEditorialClock){
  if($Profile -ne 'GPU'){throw 'Optional editorial clock qualification is GPU only.'}
  [ReviewedPpsLocalInvocationHarness]::RunOptionalEditorialClock([IO.Path]::GetFullPath($TestParent),[IO.Path]::GetFullPath($ToolsRoot),$PSScriptRoot)
}else{
  [ReviewedPpsLocalInvocationHarness]::Run([IO.Path]::GetFullPath($TestParent),[IO.Path]::GetFullPath($ToolsRoot),$Profile)
}
