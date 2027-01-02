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
$components = @('manager/Library.Manager.exe', 'companion/Library.Companion.exe')
if ($null -ne $manifest.recoveryWorkspace) {
    if ($manifest.recoveryWorkspace -cne 'installed-staging-recovery-v1' -or
        $manifest.sourceCommit -cnotmatch '^[a-f0-9]{40}$' -or $manifest.sourceTree -cnotmatch '^[a-f0-9]{40}$') {
        throw 'Recovery Workspace capability/provenance differs'
    }
    $components += @('recovery-workspace/manager/Library.Manager.exe',
        'recovery-workspace/companion/Library.Companion.exe',
        'recovery-workspace/api/Library.Api.exe')
}
foreach ($name in $components) {
    $artifact = @($manifest.files | Where-Object { $_.path -ceq $name })
    if ($artifact.Count -ne 1) { throw "Missing or duplicate $name" }
    $path = Join-Path $Bundle $name
    if ((Get-Item -LiteralPath $path).Length -ne $artifact[0].bytes -or (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant() -cne $artifact[0].sha256) {
        throw "Packaged component identity mismatch: $name"
    }
    # Only version/capability entry point is exercised; no local install/discovery.
    if ($name.StartsWith('recovery-workspace/')) {
        $dir = Split-Path -Parent $path
        if ((Get-Item -LiteralPath $path).Length -lt 10000000 -or
            (Get-Item -LiteralPath $path).Length -gt 512MB -or
            @(Get-ChildItem -LiteralPath $dir -Recurse -File -Filter '*.dll').Count -ne 0 -or
            @(Get-ChildItem -LiteralPath $dir -Recurse -File -Include '*.deps.json','*.runtimeconfig.json').Count -ne 0) {
            throw "Recovery Workspace apphost has unbound runtime sidecars: $name"
        }
    }
    $version = & $path --version | ConvertFrom-Json
    if ($LASTEXITCODE -ne 0 -or $version.version -cne $manifest.version -or $version.protocol -ne $manifest.protocol -or
        $version.deploymentProtocol -ne $manifest.deploymentProtocol -or $version.catalogSchema -ne $manifest.catalogSchema -or
        $version.mode -cne $manifest.mode -or $version.production -ne $false -or $version.pairing -ne $false) {
        throw "Packaged component version/capability mismatch: $name"
    }
    Write-Output "PASS $name $($version.version), production/pairing disabled"
}
