param(
  [Parameter(Mandatory=$true)][string]$TestParent,
  [Parameter(Mandatory=$true)][string]$ToolsRoot,
  [Parameter(Mandatory=$true)][ValidateSet('CPU','GPU')][string]$Profile
)
$ErrorActionPreference='Stop'
if(-not $IsWindows -or -not [Environment]::Is64BitProcess -or [Environment]::Version.Major -lt 10){throw 'Windows x64 PowerShell with .NET >=10 required.'}
foreach($file in @('Library.Execution.dll','Library.Companion.dll','Rf20Harness.dll')){
  [Reflection.Assembly]::LoadFrom((Join-Path $PSScriptRoot $file))|Out-Null
}
[HevcMismatchDiagnosticNativeTest]::Run([IO.Path]::GetFullPath($TestParent),[IO.Path]::GetFullPath($ToolsRoot),$Profile)
