#requires -Version 7.0
$ErrorActionPreference = 'Stop'
$repository = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
. (Join-Path $PSScriptRoot 'TestPaths.ps1')
. (Join-Path $PSScriptRoot '..\..\tools\internal\fork-policy.ps1')

function Assert-True {
    param([bool]$Condition, [string]$Message)
    if (-not $Condition) { throw $Message }
}

function Invoke-FixtureGit {
    param([string]$Directory, [string[]]$Arguments)
    $out = @(git -C $Directory @Arguments 2>&1)
    if ($LASTEXITCODE -ne 0) { throw "git $($Arguments -join ' ') failed: $($out -join ' ')" }
    return $out
}

function Write-FixtureFile {
    param([string]$Root, [string]$RelativePath, [string]$Content)
    $path = Join-Path $Root $RelativePath
    $parent = Split-Path $path -Parent
    if ($parent) { New-Item -ItemType Directory -Force $parent | Out-Null }
    [IO.File]::WriteAllText($path, $Content, [Text.UTF8Encoding]::new($false))
}

# Validate the real repository's upstream register.
$realPolicy = Read-ForkPolicy -Root $repository
Assert-True ($realPolicy.upstream.revision -cmatch '^[0-9a-f]{40}$') 'Real ownership.json baseline revision must be a 40-char SHA.'
Assert-True (@($realPolicy.adaptedPaths).Count -gt 0) 'Real ownership.json must define adaptedPaths.'
Assert-True (@($realPolicy.excludedPaths).Count -gt 0) 'Real ownership.json must define excludedPaths.'

$entry = Join-Path $repository 'tools/review-upstream.ps1'
$fixture = New-TemporaryTestDirectory 'upstream-review'
try {
    $upstream = Join-Path $fixture 'upstream'
    $local = Join-Path $fixture 'local'
    New-Item -ItemType Directory -Force $upstream, $local | Out-Null

    Invoke-FixtureGit $upstream @('init', '-b', 'main') | Out-Null
    Invoke-FixtureGit $upstream @('config', 'user.name', 'Upstream Fixture') | Out-Null
    Invoke-FixtureGit $upstream @('config', 'user.email', 'upstream@fixture.invalid') | Out-Null

    Write-FixtureFile $upstream 'src/shared.ts' "export const base = 1`n"
    Invoke-FixtureGit $upstream @('add', '.') | Out-Null
    Invoke-FixtureGit $upstream @('commit', '-m', 'chore: base commit') | Out-Null
    $baseSha = [string](Invoke-FixtureGit $upstream @('rev-parse', 'HEAD'))

    # Commit 1: touches only a normal shared file -> review
    Write-FixtureFile $upstream 'src/shared.ts' "export const base = 2`n"
    Invoke-FixtureGit $upstream @('add', '.') | Out-Null
    Invoke-FixtureGit $upstream @('commit', '-m', 'fix: update shared logic') | Out-Null
    $reviewSha = [string](Invoke-FixtureGit $upstream @('rev-parse', 'HEAD'))

    # Commit 2: touches only excluded paths -> excluded
    Write-FixtureFile $upstream 'src/api/dae.ts' "export const dae = true`n"
    Invoke-FixtureGit $upstream @('add', '.') | Out-Null
    Invoke-FixtureGit $upstream @('commit', '-m', 'feat: add dae api') | Out-Null
    $excludedSha = [string](Invoke-FixtureGit $upstream @('rev-parse', 'HEAD'))

    # Commit 3: touches both excluded and normal files -> mixed
    Write-FixtureFile $upstream 'src/shared.ts' "export const base = 3`n"
    Write-FixtureFile $upstream 'public/icon.svg' "<svg/>`n"
    Invoke-FixtureGit $upstream @('add', '.') | Out-Null
    Invoke-FixtureGit $upstream @('commit', '-m', 'feat: update icon and shared helper') | Out-Null
    $mixedSha = [string](Invoke-FixtureGit $upstream @('rev-parse', 'HEAD'))

    # Commit 4: touches an adapted path -> adapted
    Write-FixtureFile $upstream 'src/App.vue' "<template><div/></template>`n"
    Invoke-FixtureGit $upstream @('add', '.') | Out-Null
    Invoke-FixtureGit $upstream @('commit', '-m', 'feat: update app shell') | Out-Null
    $adaptedSha = [string](Invoke-FixtureGit $upstream @('rev-parse', 'HEAD'))

    # Commit 5: recorded in skippedCommits -> skipped
    Write-FixtureFile $upstream 'src/ios.ts' "export const ios = true`n"
    Invoke-FixtureGit $upstream @('add', '.') | Out-Null
    Invoke-FixtureGit $upstream @('commit', '-m', 'fix: sync iOS bar') | Out-Null
    $skippedSha = [string](Invoke-FixtureGit $upstream @('rev-parse', 'HEAD'))

    # Commit 6: release commit -> hidden by default, shown with -IncludeReleaseCommits
    Write-FixtureFile $upstream 'package.json' "{`"version`":`"3.31.0`"}`n"
    Invoke-FixtureGit $upstream @('add', '.') | Out-Null
    Invoke-FixtureGit $upstream @('commit', '-m', 'chore(main): release 3.31.0') | Out-Null
    $releaseSha = [string](Invoke-FixtureGit $upstream @('rev-parse', 'HEAD'))

    $policyObj = [ordered]@{
        schemaVersion  = 3
        upstream       = [ordered]@{
            repository  = 'https://example.invalid/upstream.git'
            tag         = 'v3.30.0'
            revision    = $baseSha
            localPrefix = 'dashboard-src/'
        }
        adaptedPaths   = @(
            [ordered]@{
                path   = 'src/App.vue'
                reason = '挂载桌面壳'
            }
        )
        excludedPaths  = @('public/*', '*dae*')
        skippedCommits = @(
            [ordered]@{
                sha     = $skippedSha
                subject = 'fix: sync iOS bar'
                reason  = 'iOS 专属逻辑'
            }
        )
    }
    Write-FixtureFile $local 'docs/upstream/ownership.json' (ConvertTo-Json -InputObject $policyObj -Depth 10)

    # Default JSON listing (excludes chore(main): release)
    $jsonText = (& $entry -UpstreamRoot $upstream -TargetRef $releaseSha -RepositoryRoot $local -AsJson) -join "`n"
    $report = $jsonText | ConvertFrom-Json
    Assert-True ($report.baseline.revision -ceq $baseSha) 'Baseline revision mismatch.'
    Assert-True ($report.target.revision -ceq $releaseSha) 'Target revision mismatch.'
    Assert-True ($report.totalCommits -eq 5) "Expected 5 commits without release commits, got $($report.totalCommits)."
    Assert-True ($report.reviewCount -eq 1 -and $report.adaptedCount -eq 1 -and $report.excludedCount -eq 1 -and $report.mixedCount -eq 1 -and $report.skippedCount -eq 1) 'Unexpected commit status counts.'

    $bySha = @{}
    foreach ($c in $report.commits) { $bySha[$c.sha] = $c }
    Assert-True ($bySha[$reviewSha].status -ceq 'review') 'Expected review status.'
    Assert-True ($bySha[$adaptedSha].status -ceq 'adapted' -and $bySha[$adaptedSha].adaptedFiles -eq 1) 'Expected adapted status.'
    Assert-True ($bySha[$excludedSha].status -ceq 'excluded' -and $bySha[$excludedSha].excludedFiles -eq 1) 'Expected excluded status.'
    Assert-True ($bySha[$mixedSha].status -ceq 'mixed' -and $bySha[$mixedSha].excludedFiles -eq 1 -and $bySha[$mixedSha].totalFiles -eq 2) 'Expected mixed status.'
    Assert-True ($bySha[$skippedSha].status -ceq 'skipped' -and $bySha[$skippedSha].skipReason -ceq 'iOS 专属逻辑') 'Expected skipped status with reason.'

    # IncludeReleaseCommits switch includes the release commit
    $withRelease = ((& $entry -UpstreamRoot $upstream -TargetRef $releaseSha -RepositoryRoot $local -AsJson -IncludeReleaseCommits) -join "`n") | ConvertFrom-Json
    Assert-True ($withRelease.totalCommits -eq 6) 'Expected release commit to be included when switch is set.'

    # Text output renders labels and file exclusion/adapted markers
    $textOutput = (& $entry -UpstreamRoot $upstream -TargetRef $releaseSha -RepositoryRoot $local) -join "`n"
    Assert-True ($textOutput.Contains('[REVIEW]') -and $textOutput.Contains('[ADAPTED]') -and $textOutput.Contains('[EXCLUDED]') -and $textOutput.Contains('[MIXED]') -and $textOutput.Contains('[SKIPPED]')) 'Text output missing status tags.'
    Assert-True ($textOutput.Contains('[x] src/api/dae.ts') -and $textOutput.Contains('[A] src/App.vue') -and $textOutput.Contains('[ ] src/shared.ts')) 'Text output missing file status markers.'

    # Zero new commits when target equals baseline
    $emptyReport = ((& $entry -UpstreamRoot $upstream -TargetRef $baseSha -RepositoryRoot $local -AsJson) -join "`n") | ConvertFrom-Json
    Assert-True ($emptyReport.totalCommits -eq 0) 'Expected zero commits when target equals baseline.'

    # Reject non-ancestor target
    Invoke-FixtureGit $upstream @('checkout', '--orphan', 'unrelated') | Out-Null
    Invoke-FixtureGit $upstream @('rm', '-rf', '.') | Out-Null
    Write-FixtureFile $upstream 'README.md' "unrelated`n"
    Invoke-FixtureGit $upstream @('add', '.') | Out-Null
    Invoke-FixtureGit $upstream @('commit', '-m', 'unrelated root') | Out-Null
    $unrelatedSha = [string](Invoke-FixtureGit $upstream @('rev-parse', 'HEAD'))

    $failed = $false
    try {
        & $entry -UpstreamRoot $upstream -TargetRef $unrelatedSha -RepositoryRoot $local | Out-Null
    }
    catch {
        $failed = $_.Exception.Message -like '*is not an ancestor*'
    }
    Assert-True $failed 'Non-ancestor target must be rejected.'

    # Reject invalid policy schema (duplicate skippedCommits sha and duplicate adaptedPaths)
    $badPolicy = [ordered]@{
        schemaVersion  = 3
        upstream       = $policyObj.upstream
        adaptedPaths   = @([ordered]@{ path = 'src/App.vue'; reason = 'r1' })
        excludedPaths  = @('public/*')
        skippedCommits = @(
            [ordered]@{ sha = $skippedSha; subject = 'a'; reason = 'r1' },
            [ordered]@{ sha = $skippedSha; subject = 'b'; reason = 'r2' }
        )
    }
    Write-FixtureFile $local 'docs/upstream/ownership.json' (ConvertTo-Json -InputObject $badPolicy -Depth 10)
    $dupFailed = $false
    try {
        Read-ForkPolicy -Root $local | Out-Null
    }
    catch {
        $dupFailed = $_.Exception.Message -like '*Duplicate skippedCommits*'
    }
    Assert-True $dupFailed 'Duplicate skippedCommits SHA must be rejected.'

    $badAdaptedPolicy = [ordered]@{
        schemaVersion  = 3
        upstream       = $policyObj.upstream
        adaptedPaths   = @(
            [ordered]@{ path = 'src/App.vue'; reason = 'r1' },
            [ordered]@{ path = 'src/App.vue'; reason = 'r2' }
        )
        excludedPaths  = @('public/*')
        skippedCommits = @()
    }
    Write-FixtureFile $local 'docs/upstream/ownership.json' (ConvertTo-Json -InputObject $badAdaptedPolicy -Depth 10)
    $dupAdaptedFailed = $false
    try {
        Read-ForkPolicy -Root $local | Out-Null
    }
    catch {
        $dupAdaptedFailed = $_.Exception.Message -like '*Duplicate adaptedPaths*'
    }
    Assert-True $dupAdaptedFailed 'Duplicate adaptedPaths entry must be rejected.'
}
finally {
    Get-ChildItem -LiteralPath $fixture -Recurse -Force -File -ErrorAction SilentlyContinue | ForEach-Object {
        if ($_.IsReadOnly) { $_.IsReadOnly = $false }
    }
    Remove-TemporaryTestDirectory $fixture
}

Write-Host 'Upstream review register and listing tests passed.' -ForegroundColor Green
