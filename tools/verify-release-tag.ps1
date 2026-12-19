<#
.SYNOPSIS
    Verifies that a release tag exists and points to the checked-out commit.
#>

function Assert-ReleaseTagMatchesHead {
    param(
        [Parameter(Mandatory)][string]$Tag,
        [string]$Repository = '.',
        [string]$Remote = 'origin'
    )

    & git -C $Repository fetch --quiet --no-tags --force --depth=1 $Remote "+refs/tags/${Tag}:refs/tags/${Tag}"
    if ($LASTEXITCODE -ne 0) {
        throw "The release tag $Tag does not exist on $Remote."
    }

    $tagCommit = ((& git -C $Repository rev-parse --verify --quiet "refs/tags/${Tag}^{commit}") | Out-String).Trim()
    if ($LASTEXITCODE -ne 0 -or -not $tagCommit) {
        throw "The release tag $Tag does not resolve to a commit."
    }

    $headCommit = ((& git -C $Repository rev-parse --verify HEAD) | Out-String).Trim()
    if ($LASTEXITCODE -ne 0 -or -not $headCommit) {
        throw 'Could not resolve the checked-out commit.'
    }

    if ($headCommit -cne $tagCommit) {
        throw "The release tag $Tag points to $tagCommit, but the checked-out commit is $headCommit."
    }
}
