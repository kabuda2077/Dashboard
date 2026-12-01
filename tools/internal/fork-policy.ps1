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
    Assert-UpstreamArray $policy.adaptedPaths 'adaptedPaths'
    $adaptedSet = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($entry in $policy.adaptedPaths) {
        Assert-UpstreamText $entry.path 'adaptedPaths.path'
        Assert-UpstreamText $entry.reason "adaptedPaths($($entry.path)).reason"
        Assert-UpstreamPattern $entry.path
        if ($entry.path -match '[*?]') {
            throw "adaptedPaths.path must be an exact path without wildcards: $($entry.path)"
        }
        if ($entry.path.StartsWith('src/desktop/', [StringComparison]::OrdinalIgnoreCase)) {
            throw "adaptedPaths.path must not target desktop-owned directory src/desktop/: $($entry.path)"
        }
        if (Test-UpstreamExcludedPath -Path $entry.path -Patterns @($policy.excludedPaths)) {
            throw "adaptedPaths.path must not match excludedPaths: $($entry.path)"
        }
        if (-not $adaptedSet.Add($entry.path)) {
            throw "Duplicate adaptedPaths entry: $($entry.path)"
        }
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
