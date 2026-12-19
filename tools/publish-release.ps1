<#
.SYNOPSIS
    Validates, publishes and waits for the DwgIO NuGet packages.
#>

function Get-ExpectedPackageIds {
    @('DwgIO', 'DwgIO.Scene.Adapter', 'DwgIO.Scene', 'DwgIO.Cli')
}

function Get-ExpectedPackageFiles {
    param(
        [Parameter(Mandatory)][string]$PackagesPath,
        [Parameter(Mandatory)][string]$Version,
        [string[]]$PackageIds = @(Get-ExpectedPackageIds)
    )

    $files = @()
    $missing = @()
    foreach ($id in $PackageIds) {
        $path = Join-Path $PackagesPath "$id.$Version.nupkg"
        if (Test-Path -LiteralPath $path -PathType Leaf) {
            $files += Get-Item -LiteralPath $path
        } else {
            $missing += $id
        }
    }

    if ($missing.Count -gt 0) {
        throw "Missing NuGet package(s) for version $Version`: $($missing -join ', ')"
    }

    $files
}

function Invoke-NuGetPush {
    param(
        [Parameter(Mandatory)][string]$PackagePath,
        [Parameter(Mandatory)][string]$ApiKey,
        [Parameter(Mandatory)][string]$Source
    )

    & dotnet nuget push $PackagePath --api-key $ApiKey --source $Source --skip-duplicate
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet nuget push failed for $(Split-Path -Leaf $PackagePath) with exit code $LASTEXITCODE"
    }
}

function Test-NuGetPackageAvailable {
    param(
        [Parameter(Mandatory)][string]$PackageId,
        [Parameter(Mandatory)][string]$Version,
        [Parameter(Mandatory)][string]$FeedBaseUrl
    )

    $url = "$($FeedBaseUrl.TrimEnd('/'))/$($PackageId.ToLowerInvariant())/index.json"
    try {
        $response = Invoke-RestMethod -Uri $url -UseBasicParsing -TimeoutSec 30 -ErrorAction Stop
    } catch {
        return $false
    }

    if ($null -eq $response -or $null -eq $response.versions) {
        return $false
    }

    foreach ($availableVersion in @($response.versions)) {
        if ([string]::Equals([string]$availableVersion, $Version, [System.StringComparison]::OrdinalIgnoreCase)) {
            return $true
        }
    }

    $false
}

function Wait-NuGetPackagesAvailable {
    param(
        [Parameter(Mandatory)][string[]]$PackageIds,
        [Parameter(Mandatory)][string]$Version,
        [Parameter(Mandatory)][string]$FeedBaseUrl,
        [int]$TimeoutSeconds = 600,
        [int]$PollSeconds = 10
    )

    if ($PollSeconds -le 0) { throw 'PollSeconds must be positive.' }
    if ($TimeoutSeconds -lt 0) { throw 'TimeoutSeconds must not be negative.' }

    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ($true) {
        $pending = @()
        foreach ($id in $PackageIds) {
            if (-not (Test-NuGetPackageAvailable -PackageId $id -Version $Version -FeedBaseUrl $FeedBaseUrl)) {
                $pending += $id
            }
        }

        if ($pending.Count -eq 0) {
            return
        }

        $remaining = ($deadline - (Get-Date)).TotalSeconds
        if ($remaining -le 0) {
            throw "NuGet package(s) for version $Version were not available after $TimeoutSeconds seconds: $($pending -join ', ')"
        }

        $sleepSeconds = [Math]::Min($PollSeconds, [Math]::Max(1, [int][Math]::Ceiling($remaining)))
        Start-Sleep -Seconds $sleepSeconds
    }
}

function Publish-NuGetRelease {
    param(
        [Parameter(Mandatory)][string]$Version,
        [Parameter(Mandatory)][string]$PackagesPath,
        [Parameter(Mandatory)][string]$ApiKey,
        [string]$Source = 'https://api.nuget.org/v3/index.json',
        [string]$FeedBaseUrl = 'https://api.nuget.org/v3-flatcontainer',
        [int]$AvailabilityTimeoutSeconds = 600,
        [int]$AvailabilityPollSeconds = 10
    )

    $packageIds = @(Get-ExpectedPackageIds)
    $packages = @(Get-ExpectedPackageFiles -PackagesPath $PackagesPath -Version $Version -PackageIds $packageIds)
    foreach ($package in $packages) {
        Invoke-NuGetPush -PackagePath $package.FullName -ApiKey $ApiKey -Source $Source
    }

    Wait-NuGetPackagesAvailable -PackageIds $packageIds -Version $Version -FeedBaseUrl $FeedBaseUrl -TimeoutSeconds $AvailabilityTimeoutSeconds -PollSeconds $AvailabilityPollSeconds
}
