Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

. (Join-Path $PSScriptRoot 'verify-release-tag.ps1')

function Invoke-Git {
    param(
        [Parameter(Mandatory)][string]$Repository,
        [Parameter(Mandatory)][string[]]$Arguments
    )

    & git -C $Repository @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "git $($Arguments -join ' ') failed with exit code $LASTEXITCODE."
    }
}

function Add-TestCommit {
    param(
        [Parameter(Mandatory)][string]$Repository,
        [Parameter(Mandatory)][string]$Name
    )

    Set-Content -LiteralPath (Join-Path $Repository $Name) -Value $Name
    Invoke-Git $Repository @('add', $Name)
    Invoke-Git $Repository @('commit', '--quiet', '-m', "Add $Name")
    ((& git -C $Repository rev-parse HEAD) | Out-String).Trim()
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

$root = Join-Path ([System.IO.Path]::GetTempPath()) ("dwgio-release-tag-test-" + [System.Guid]::NewGuid().ToString('N'))

try {
    $source = Join-Path $root 'source'
    New-Item -ItemType Directory -Path $source | Out-Null
    Invoke-Git $source @('init', '--quiet')
    Invoke-Git $source @('config', 'user.name', 'Release Test')
    Invoke-Git $source @('config', 'user.email', 'release-test@example.com')
    $taggedCommit = Add-TestCommit -Repository $source -Name 'first.txt'
    Invoke-Git $source @('tag', '-a', 'v1.2.3', '-m', 'Release v1.2.3')
    $laterCommit = Add-TestCommit -Repository $source -Name 'second.txt'

    $work = Join-Path $root 'work'
    Invoke-Git $root @('clone', '--quiet', $source, $work)
    # Fetch the tag from the remote so the check also covers a checkout without local tags.
    Invoke-Git $work @('tag', '-d', 'v1.2.3')

    # Wrong-commit dispatch: the checkout is ahead of the tagged commit.
    $head = ((& git -C $work rev-parse HEAD) | Out-String).Trim()
    if ($head -cne $laterCommit) {
        throw "Expected the checkout at $laterCommit, got $head."
    }
    Assert-MessageContains { Assert-ReleaseTagMatchesHead -Tag 'v1.2.3' -Repository $work } 'points to'
    Write-Host 'PASS: tag pointing to another commit is rejected'

    # Retry of the tagged commit: the checkout matches the existing tag.
    Invoke-Git $work @('checkout', '--quiet', '--detach', $taggedCommit)
    Assert-ReleaseTagMatchesHead -Tag 'v1.2.3' -Repository $work
    Write-Host 'PASS: tag pointing to the checked-out commit is accepted'

    Assert-MessageContains { Assert-ReleaseTagMatchesHead -Tag 'v1.2.4' -Repository $work } 'does not exist'
    Write-Host 'PASS: missing tag is rejected'
} finally {
    if (Test-Path -LiteralPath $root) {
        Remove-Item -LiteralPath $root -Recurse -Force
    }
}

exit 0
