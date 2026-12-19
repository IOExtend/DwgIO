Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

. (Join-Path $PSScriptRoot 'publish-release.ps1')

$testVersion = '1.2.3'

function New-TestPackages {
    param(
        [string[]]$PackageIds = @(Get-ExpectedPackageIds),
        [string]$Version = $testVersion
    )
    $dir = Join-Path ([System.IO.Path]::GetTempPath()) ("dwgio-release-test-" + [System.Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $dir | Out-Null
    foreach ($id in $PackageIds) {
        Set-Content -LiteralPath (Join-Path $dir "$id.$Version.nupkg") -Value 'test'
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
    Assert-MessageContains { Publish-NuGetRelease -Version $testVersion -PackagesPath $dir -ApiKey 'test' -AvailabilityTimeoutSeconds 0 } 'DwgIO.Cli'
    if ($script:pushCount -ne 0) {
        throw "Expected no push when an expected package is missing, but $script:pushCount push attempt(s) ran."
    }
    Write-Host 'PASS: missing expected package stops before pushing'

    # Availability comes from the exact package ID and version on the public feed.
    $script:requestedUrl = $null
    function Invoke-RestMethod {
        [CmdletBinding()]
        param($Uri, [switch]$UseBasicParsing, $TimeoutSec)
        $script:requestedUrl = $Uri
        [pscustomobject]@{ versions = @('1.2.2', $testVersion) }
    }
    if (-not (Test-NuGetPackageAvailable -PackageId 'DwgIO.Cli' -Version $testVersion -FeedBaseUrl 'https://api.nuget.org/v3-flatcontainer')) {
        throw 'Expected the exact version from the flat container feed to be available.'
    }
    if ($script:requestedUrl -ne 'https://api.nuget.org/v3-flatcontainer/dwgio.cli/index.json') {
        throw "Unexpected feed URL: $script:requestedUrl"
    }
    if (Test-NuGetPackageAvailable -PackageId 'DwgIO.Cli' -Version '1.2.4' -FeedBaseUrl 'https://api.nuget.org/v3-flatcontainer') {
        throw 'Expected a version absent from the flat container feed to be unavailable.'
    }
    Write-Host 'PASS: availability check requires the exact package ID and version'

    # Push accepted but the public feed does not expose every package version yet.
    $dir = New-TestPackages
    $tempDirs += $dir
    $script:pushed = @()
    function Invoke-NuGetPush { param($PackagePath, $ApiKey, $Source) $script:pushed += (Split-Path -Leaf $PackagePath) }
    function Test-NuGetPackageAvailable { param($PackageId, $Version, $FeedBaseUrl) $PackageId -ne 'DwgIO.Cli' }
    Assert-MessageContains { Publish-NuGetRelease -Version $testVersion -PackagesPath $dir -ApiKey 'test' -AvailabilityTimeoutSeconds 0 } 'DwgIO.Cli'
    if ($script:pushed.Count -ne 4) {
        throw "Expected all four packages to be pushed before the availability check, but pushed $($script:pushed.Count)."
    }
    Write-Host 'PASS: accepted push without downloadable package blocks the release'

    # NuGet normalizes the release version for package filenames and the feed check.
    $rawVersion = '1.2.3+build.7'
    $normalizedChecks = @(
        @('1.2.3+build.7', '1.2.3'),
        @('1.2.3.0', '1.2.3'),
        @('1.2', '1.2.0'),
        @('1.2.3-beta.1+meta', '1.2.3-beta.1')
    )
    foreach ($case in $normalizedChecks) {
        $actual = Get-NuGetNormalizedVersion -Version $case[0]
        if ($actual -cne $case[1]) {
            throw "Expected NuGet version $($case[0]) to normalize to $($case[1]), got '$actual'."
        }
    }

    $dir = New-TestPackages -Version '1.2.3'
    $tempDirs += $dir
    $script:pushed = @()
    $script:checkedVersions = @()
    function Invoke-NuGetPush { param($PackagePath, $ApiKey, $Source) $script:pushed += (Split-Path -Leaf $PackagePath) }
    function Test-NuGetPackageAvailable { param($PackageId, $Version, $FeedBaseUrl) $script:checkedVersions += $Version; $true }
    Publish-NuGetRelease -Version $rawVersion -PackagesPath $dir -ApiKey 'test' -AvailabilityTimeoutSeconds 0
    if ($script:pushed.Count -ne 4) {
        throw "Expected all four normalized packages to be pushed, but pushed $($script:pushed.Count)."
    }
    if ($script:checkedVersions.Count -ne 4) {
        throw "Expected the feed check to poll all four package IDs, but polled $($script:checkedVersions.Count)."
    }
    foreach ($checkedVersion in $script:checkedVersions) {
        if ($checkedVersion -cne '1.2.3') {
            throw "Expected the feed check to use normalized version 1.2.3, got '$checkedVersion'."
        }
    }
    Write-Host 'PASS: build metadata is normalized for package files and feed lookups'
} finally {
    foreach ($dir in $tempDirs) {
        if (Test-Path -LiteralPath $dir) { Remove-Item -LiteralPath $dir -Recurse -Force }
    }
}
