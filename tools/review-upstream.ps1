#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$UpstreamRoot,
    [string]$TargetRef = 'HEAD',
    [string]$RepositoryRoot = (Join-Path $PSScriptRoot '..'),
    [switch]$AsJson,
    [switch]$IncludeReleaseCommits
)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
$OutputEncoding = [Console]::OutputEncoding

$root = [IO.Path]::GetFullPath($RepositoryRoot)
$upstream = [IO.Path]::GetFullPath($UpstreamRoot)
. (Join-Path $PSScriptRoot 'internal/fork-policy.ps1')

function Invoke-UpstreamGit {
    param([string[]]$Arguments)
    $lines = @(git --no-replace-objects -C $upstream -c core.quotepath=false @Arguments)
    if ($LASTEXITCODE -ne 0) { throw "git $($Arguments -join ' ') failed in $upstream" }
    return $lines
}

if (-not (Test-Path -LiteralPath $upstream -PathType Container)) {
    throw "Upstream clone directory not found: $upstream"
}

$policy = Read-ForkPolicy -Root $root
$baseSha = $policy.upstream.revision
$resolvedBase = [string](Invoke-UpstreamGit @('rev-parse', '--verify', "$baseSha^{commit}"))
$targetSha = [string](Invoke-UpstreamGit @('rev-parse', '--verify', "$TargetRef^{commit}"))

$ancestorDiag = @(git --no-replace-objects -C $upstream merge-base --is-ancestor $resolvedBase $targetSha 2>&1)
if ($LASTEXITCODE -eq 1) {
    throw "Baseline $resolvedBase ($($policy.upstream.tag)) is not an ancestor of target $TargetRef ($targetSha)."
}
if ($LASTEXITCODE -ne 0) {
    throw "git merge-base --is-ancestor failed: $($ancestorDiag -join ' ')"
}

$skippedBySha = @{}
foreach ($item in $policy.skippedCommits) {
    $skippedBySha[$item.sha] = $item
}
$adaptedByPath = @{}
foreach ($item in $policy.adaptedPaths) {
    $adaptedByPath[$item.path] = $item
}

$logLines = @(Invoke-UpstreamGit @('log', '--reverse', '--format=%H%x1f%ad%x1f%s', '--date=short', "$resolvedBase..$targetSha"))
$commits = [Collections.Generic.List[object]]::new()

foreach ($line in $logLines) {
    if ([string]::IsNullOrWhiteSpace($line)) { continue }
    $parts = $line -split [char]0x1f, 3
    if ($parts.Count -lt 3) { continue }
    $sha = $parts[0]
    $date = $parts[1]
    $subject = $parts[2]
    if (-not $IncludeReleaseCommits -and $subject -cmatch '^chore\(main\): release\b') {
        continue
    }

    $rawFiles = @(Invoke-UpstreamGit @('diff-tree', '--no-commit-id', '--name-only', '-r', '-m', '--root', $sha))
    $files = [Collections.Generic.List[object]]::new()
    $excludedCount = 0
    $adaptedCount = 0
    foreach ($file in ($rawFiles | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Sort-Object -Unique)) {
        $isExcluded = Test-UpstreamExcludedPath -Path $file -Patterns @($policy.excludedPaths)
        $isAdapted = (-not $isExcluded) -and $adaptedByPath.ContainsKey($file)
        if ($isExcluded) { $excludedCount++ }
        elseif ($isAdapted) { $adaptedCount++ }
        $files.Add([ordered]@{
            path     = $file
            excluded = $isExcluded
            adapted  = $isAdapted
        })
    }

    $skippedEntry = if ($skippedBySha.ContainsKey($sha)) { $skippedBySha[$sha] } else { $null }
    $allExcluded = $files.Count -gt 0 -and $excludedCount -eq $files.Count
    $status = if ($null -ne $skippedEntry) {
        'skipped'
    }
    elseif ($allExcluded) {
        'excluded'
    }
    elseif ($excludedCount -gt 0) {
        'mixed'
    }
    elseif ($adaptedCount -gt 0) {
        'adapted'
    }
    else {
        'review'
    }

    $commits.Add([ordered]@{
        sha           = $sha
        shortSha      = $sha.Substring(0, 7)
        date          = $date
        subject       = $subject
        status        = $status
        skipReason    = if ($null -ne $skippedEntry) { $skippedEntry.reason } else { $null }
        excludedFiles = $excludedCount
        adaptedFiles  = $adaptedCount
        totalFiles    = $files.Count
        files         = @($files)
    })
}

$report = [ordered]@{
    baseline = [ordered]@{
        tag      = $policy.upstream.tag
        revision = $resolvedBase
    }
    target = [ordered]@{
        ref      = $TargetRef
        revision = $targetSha
    }
    totalCommits   = $commits.Count
    skippedCount   = @($commits | Where-Object { $_.status -eq 'skipped' }).Count
    excludedCount  = @($commits | Where-Object { $_.status -eq 'excluded' }).Count
    mixedCount     = @($commits | Where-Object { $_.status -eq 'mixed' }).Count
    adaptedCount   = @($commits | Where-Object { $_.status -eq 'adapted' }).Count
    reviewCount    = @($commits | Where-Object { $_.status -eq 'review' }).Count
    commits        = @($commits)
}

if ($AsJson) {
    ConvertTo-Json -InputObject $report -Depth 10
    return
}

Write-Output "Upstream review: $($report.baseline.tag) ($($resolvedBase.Substring(0, 7))) -> $TargetRef ($($targetSha.Substring(0, 7)))"
Write-Output "Commits: $($report.totalCommits) total (review=$($report.reviewCount), adapted=$($report.adaptedCount), mixed=$($report.mixedCount), excluded=$($report.excludedCount), skipped=$($report.skippedCount))"
if ($commits.Count -eq 0) {
    Write-Output 'No new upstream commits after baseline.'
    return
}

foreach ($commit in $commits) {
    $tag = switch ($commit.status) {
        'skipped'  { '[SKIPPED]' }
        'excluded' { '[EXCLUDED]' }
        'mixed'    { '[MIXED]' }
        'adapted'  { '[ADAPTED]' }
        default    { '[REVIEW]' }
    }
    Write-Output ''
    Write-Output "$tag $($commit.shortSha) $($commit.date) $($commit.subject)"
    if ($commit.skipReason) {
        Write-Output "  reason: $($commit.skipReason)"
    }
    foreach ($file in $commit.files) {
        $mark = if ($file.excluded) { 'x' } elseif ($file.adapted) { 'A' } else { ' ' }
        Write-Output "  [$mark] $($file.path)"
    }
}
