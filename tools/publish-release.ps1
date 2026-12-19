<#
.SYNOPSIS
    Validates and publishes the DwgIO NuGet packages.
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

function Publish-NuGetRelease {
    param(
        [Parameter(Mandatory)][string]$Version,
        [Parameter(Mandatory)][string]$PackagesPath,
        [Parameter(Mandatory)][string]$ApiKey,
        [string]$Source = 'https://api.nuget.org/v3/index.json'
    )

    $packageIds = @(Get-ExpectedPackageIds)
    $packages = @(Get-ExpectedPackageFiles -PackagesPath $PackagesPath -Version $Version -PackageIds $packageIds)
    foreach ($package in $packages) {
        Invoke-NuGetPush -PackagePath $package.FullName -ApiKey $ApiKey -Source $Source
    }
}
