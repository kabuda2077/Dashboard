#requires -Version 7.0

function Assert-UpstreamText {
    param($Value, [string]$Field)
    if ($Value -isnot [string] -or [string]::IsNullOrWhiteSpace($Value)) {
        throw "$Field must be a nonblank string."
    }
}

function Assert-UpstreamArray {
    param($Value, [string]$Field, [switch]$Strings)
    if ($Value -isnot [array]) { throw "$Field must be an array." }
    if ($Strings) {
        foreach ($entry in $Value) { Assert-UpstreamText $entry "$Field entry" }
    }
}

function Assert-UpstreamPattern {
    param($Pattern)
    Assert-UpstreamText $Pattern 'excludedPaths entry'
    if ($Pattern.StartsWith('/') -or $Pattern -match '\\|:|(^|/)\.\.(/|$)|[\r\n]') {
        throw "Use repository-relative slash patterns in excludedPaths: $Pattern"
    }
}

function Read-ForkPolicy {
    param(
        [string]$Root,
        [string]$Path = (Join-Path $Root 'docs/upstream/ownership.json')
    )
    $policy = [IO.File]::ReadAllText($Path) | ConvertFrom-Json
    if ($policy.schemaVersion -ne 3) { throw 'Unsupported ownership policy version.' }
    foreach ($field in @('repository', 'tag', 'revision', 'localPrefix')) {
        Assert-UpstreamText $policy.upstream.$field "upstream.$field"
    }
    if ($policy.upstream.revision -cnotmatch '^[0-9a-f]{40}$' -or $policy.upstream.localPrefix -cne 'dashboard-src/') {
        throw 'Upstream requires repository, tag, exact reviewed SHA and localPrefix dashboard-src/.'
    }
    Assert-UpstreamArray $policy.excludedPaths 'excludedPaths' -Strings
    $patterns = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($pattern in $policy.excludedPaths) {
        Assert-UpstreamPattern $pattern
        if (-not $patterns.Add($pattern)) { throw "Duplicate excludedPaths pattern: $pattern" }
    }
    Assert-UpstreamArray $policy.skippedCommits 'skippedCommits'
    $seenShas = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($entry in $policy.skippedCommits) {
        Assert-UpstreamText $entry.sha 'skippedCommits.sha'
        if ($entry.sha -cnotmatch '^[0-9a-f]{40}$') {
            throw "skippedCommits.sha must be a 40-character lowercase SHA: $($entry.sha)"
        }
        if (-not $seenShas.Add($entry.sha)) {
            throw "Duplicate skippedCommits entry: $($entry.sha)"
        }
        Assert-UpstreamText $entry.subject "skippedCommits($($entry.sha)).subject"
        Assert-UpstreamText $entry.reason "skippedCommits($($entry.sha)).reason"
    }
    return $policy
}

function Test-UpstreamExcludedPath {
    param([string]$Path, [object[]]$Patterns)
    foreach ($pattern in $Patterns) {
        if ([Management.Automation.WildcardPattern]::new($pattern, 'IgnoreCase').IsMatch($Path)) {
            return $true
        }
    }
    return $false
}
