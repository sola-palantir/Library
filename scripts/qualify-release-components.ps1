param(
    [Parameter(Mandatory=$true)][string]$Bundle,
    [Parameter(Mandatory=$true)][string]$ManifestSha256
)
$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw 'Run the packaged component gate on Windows.' }
$Bundle = (Resolve-Path -LiteralPath $Bundle).Path
$manifestPath = Join-Path $Bundle 'release.json'
if ((Get-FileHash -LiteralPath $manifestPath -Algorithm SHA256).Hash.ToLowerInvariant() -cne $ManifestSha256) { throw 'Untrusted release manifest' }
$manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
foreach ($name in @('manager/Library.Manager.exe', 'companion/Library.Companion.exe')) {
    $artifact = @($manifest.files | Where-Object { $_.path -ceq $name })
    if ($artifact.Count -ne 1) { throw "Missing or duplicate $name" }
    $path = Join-Path $Bundle $name
    if ((Get-Item -LiteralPath $path).Length -ne $artifact[0].bytes -or (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant() -cne $artifact[0].sha256) {
        throw "Packaged component identity mismatch: $name"
    }
    # Only version/capability entry point is exercised; no local install/discovery.
    $version = & $path --version | ConvertFrom-Json
    if ($LASTEXITCODE -ne 0 -or $version.version -cne $manifest.version -or $version.protocol -ne $manifest.protocol -or
        $version.deploymentProtocol -ne $manifest.deploymentProtocol -or $version.catalogSchema -ne $manifest.catalogSchema -or
        $version.mode -cne $manifest.mode -or $version.production -ne $false -or $version.pairing -ne $false) {
        throw "Packaged component version/capability mismatch: $name"
    }
    Write-Output "PASS $name $($version.version), production/pairing disabled"
}
