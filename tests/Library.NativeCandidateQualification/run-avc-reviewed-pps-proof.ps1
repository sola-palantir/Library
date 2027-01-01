param(
  [Parameter(Mandatory=$true)][string]$TestParent,
  [Parameter(Mandatory=$true)][string]$ToolsRoot,
  [switch]$InitialVariant,
  [switch]$OptionalEditorialClock
)
$ErrorActionPreference='Stop'
if(-not $IsWindows -or -not [Environment]::Is64BitProcess -or [Environment]::Version.Major -lt 10){throw 'Windows x64 PowerShell with .NET >=10 required.'}
foreach($file in @('Library.Execution.dll','Library.Companion.dll','Rf20Harness.dll')){
  [Reflection.Assembly]::LoadFrom((Join-Path $PSScriptRoot $file))|Out-Null
}
if ($InitialVariant -and $OptionalEditorialClock) { throw 'Choose one invented fixture mode.' }
if ($OptionalEditorialClock) {
  [AvcReviewedPpsProofHarness]::RunOptionalEditorialClock([IO.Path]::GetFullPath($TestParent),[IO.Path]::GetFullPath($ToolsRoot),$PSScriptRoot)
} elseif ($InitialVariant) {
  [AvcReviewedPpsProofHarness]::RunInitialVariant([IO.Path]::GetFullPath($TestParent),[IO.Path]::GetFullPath($ToolsRoot))
} else {
  [AvcReviewedPpsProofHarness]::Run([IO.Path]::GetFullPath($TestParent),[IO.Path]::GetFullPath($ToolsRoot))
}
