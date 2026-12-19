Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

. (Join-Path $PSScriptRoot 'publish-release.ps1')

$testVersion = '1.2.3'
$testCommit = 'a' * 40
$otherCommit = 'b' * 40
$feed = 'https://api.nuget.org/v3-flatcontainer'
$releaseArgs = @{
    RepositoryCommit = $testCommit
    ApiKey = 'test'
    FeedBaseUrl = $feed
    AvailabilityTimeoutSeconds = 0
}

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

$script:published = @{}
$script:requests = @()
$script:pushed = @()

function Set-TestPublishedPackage {
    param([string]$PackageId, [string]$Commit)
    $id = $PackageId.ToLowerInvariant()
    $script:published["$feed/$id/$testVersion/$id.nuspec"] = [pscustomobject]@{
        StatusCode = 200
        Content = @"
<package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
  <metadata>
    <id>$PackageId</id><version>$testVersion</version>
    <repository type="git" commit="$Commit" />
  </metadata>
</package>
"@
    }
}

function Invoke-WebRequest {
    [CmdletBinding()]
    param($Uri, [switch]$SkipHttpErrorCheck, $TimeoutSec)
    $script:requests += $Uri
    if ($script:published.ContainsKey($Uri)) {
        return $script:published[$Uri]
    }
    [pscustomobject]@{ StatusCode = 404 }
}

function Invoke-NuGetPush {
    param($PackagePath, $ApiKey, $Source)
    $script:pushed += (Split-Path -Leaf $PackagePath)
}

$tempDirs = @()

try {
    # Missing expected package: fail before any push.
    $dir = New-TestPackages -PackageIds @('DwgIO', 'DwgIO.Scene.Adapter', 'DwgIO.Scene')
    $tempDirs += $dir
    Assert-MessageContains { Publish-NuGetRelease -Version $testVersion -PackagesPath $dir @releaseArgs } 'DwgIO.Cli'
    if ($script:pushed.Count -ne 0 -or $script:requests.Count -ne 0) {
        throw 'Missing local packages must stop publication before contacting NuGet.'
    }
    Write-Host 'PASS: missing expected package stops before pushing'

    # Availability comes from the exact package ID and version on the public feed.
    Set-TestPublishedPackage 'DwgIO.Cli' $testCommit
    if (-not (Test-NuGetPackageAvailable -PackageId 'DwgIO.Cli' -Version $testVersion -RepositoryCommit $testCommit -FeedBaseUrl $feed)) {
        throw 'Expected the exact package and version with the matching commit to be available.'
    }
    if (Test-NuGetPackageAvailable -PackageId 'DwgIO.Cli' -Version '1.2.4' -RepositoryCommit $testCommit -FeedBaseUrl $feed) {
        throw 'Expected a version absent from the flat container feed to be unavailable.'
    }
    Write-Host 'PASS: availability check requires the exact package ID and version'

    # Push accepted but the public feed does not expose every package version yet.
    $dir = New-TestPackages
    $tempDirs += $dir
    $script:published.Clear()
    $ids = @(Get-ExpectedPackageIds)
    foreach ($id in $ids[0..2]) { Set-TestPublishedPackage $id $testCommit }
    Assert-MessageContains { Publish-NuGetRelease -Version $testVersion -PackagesPath $dir @releaseArgs } 'were not available after 0 seconds: DwgIO.Cli'
    if ($script:pushed.Count -ne 4) {
        throw "Expected all four packages to be pushed before the availability check, but pushed $($script:pushed.Count)."
    }
    Write-Host 'PASS: accepted push without downloadable package blocks the release'

    # NuGet normalizes the release version for package filenames and the feed check.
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

    foreach ($rawVersion in '1.2.3+build.7', '1.2.3.0') {
        Set-TestPublishedPackage 'DwgIO.Cli' $otherCommit
        $script:pushed = @()
        Assert-MessageContains { Publish-NuGetRelease -Version $rawVersion -PackagesPath $dir @releaseArgs } "DwgIO.Cli 1.2.3 already belongs to commit $otherCommit"
        if ($script:pushed.Count -ne 0) {
            throw "A conflict with the normalized version of $rawVersion must stop before the first push."
        }

        Set-TestPublishedPackage 'DwgIO.Cli' $testCommit
        $script:requests = @()
        Publish-NuGetRelease -Version $rawVersion -PackagesPath $dir @releaseArgs
        if ($script:pushed.Count -ne 4 -or $script:requests.Count -ne 8) {
            throw "A same-commit retry for $rawVersion must verify all four manifests before and after pushing."
        }
    }
    Write-Host 'PASS: normalized version collisions stop before pushing, and same-commit retries succeed'

    $script:pushed = @()
    Set-TestPublishedPackage 'DwgIO.Cli' ''
    Assert-MessageContains { Publish-NuGetRelease -Version $testVersion -PackagesPath $dir @releaseArgs } 'DwgIO.Cli 1.2.3 has no repository commit'
    if ($script:pushed.Count -ne 0) {
        throw 'A manifest without a commit must stop before the first push.'
    }
    Write-Host 'PASS: a manifest without a commit blocks publishing'

    $cliManifest = "$feed/dwgio.cli/$testVersion/dwgio.cli.nuspec"
    $script:published[$cliManifest] = [pscustomobject]@{ StatusCode = 503 }
    Assert-MessageContains { Publish-NuGetRelease -Version $testVersion -PackagesPath $dir @releaseArgs } 'returned HTTP 503'
    if ($script:pushed.Count -ne 0) {
        throw 'An unavailable feed must stop before the first push.'
    }
    Write-Host 'PASS: a feed error is not treated as an unused version'

    # A different commit can appear between the preflight and a push that skips a duplicate.
    $script:published.Remove($cliManifest)
    function Invoke-NuGetPush {
        param($PackagePath, $ApiKey, $Source)
        $script:pushed += (Split-Path -Leaf $PackagePath)
        Set-TestPublishedPackage 'DwgIO.Cli' $otherCommit
    }
    Assert-MessageContains { Publish-NuGetRelease -Version '1.2.3+build.7' -PackagesPath $dir @releaseArgs } "DwgIO.Cli 1.2.3 already belongs to commit $otherCommit"
    if ($script:pushed.Count -ne 4) {
        throw 'Expected the collision to be detected after the simulated pushes.'
    }
    Write-Host 'PASS: a collision that appears during publication blocks the GitHub release'
} finally {
    foreach ($dir in $tempDirs) {
        if (Test-Path -LiteralPath $dir) { Remove-Item -LiteralPath $dir -Recurse -Force }
    }
}
