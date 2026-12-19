Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

. (Join-Path $PSScriptRoot 'publish-release.ps1')

$testVersion = '1.2.3'

function New-TestPackages {
    param([string[]]$PackageIds = @(Get-ExpectedPackageIds))
    $dir = Join-Path ([System.IO.Path]::GetTempPath()) ("dwgio-release-test-" + [System.Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $dir | Out-Null
    foreach ($id in $PackageIds) {
        Set-Content -LiteralPath (Join-Path $dir "$id.$testVersion.nupkg") -Value 'test'
    }
    $dir
}

function Assert-MessageContains {
    param([scriptblock]$Action, [string]$Expected)
    try {
        & $Action
    } catch {
        if ($_.Exception.Message -notlike "*$Expected*") {
            throw "Expected error containing '$Expected', got '$($_.Exception.Message)'"
        }
        return
    }
    throw "Expected an error containing '$Expected', but no error was thrown."
}

$tempDirs = @()

try {
    # Missing expected package: fail before any push.
    $dir = New-TestPackages -PackageIds @('DwgIO', 'DwgIO.Scene.Adapter', 'DwgIO.Scene')
    $tempDirs += $dir
    $script:pushCount = 0
    function Invoke-NuGetPush { param($PackagePath, $ApiKey, $Source) $script:pushCount++ }
    Assert-MessageContains { Publish-NuGetRelease -Version $testVersion -PackagesPath $dir -ApiKey 'test' } 'DwgIO.Cli'
    if ($script:pushCount -ne 0) {
        throw "Expected no push when an expected package is missing, but $script:pushCount push attempt(s) ran."
    }
    Write-Host 'PASS: missing expected package stops before pushing'
} finally {
    foreach ($dir in $tempDirs) {
        if (Test-Path -LiteralPath $dir) { Remove-Item -LiteralPath $dir -Recurse -Force }
    }
}
