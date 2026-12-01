#requires -Version 7.0
param([string]$SourceRoot = (Join-Path $PSScriptRoot '..\..\dashboard-src'))
$ErrorActionPreference = 'Stop'
$package = [IO.File]::ReadAllText((Join-Path $SourceRoot 'package.json')) | ConvertFrom-Json
# Product scope / packaging boundaries, not implementation names or CSS fragments.
$dependencies = @($package.dependencies.PSObject.Properties.Name) + @($package.devDependencies.PSObject.Properties.Name)
foreach ($name in @('@bufbuild/protobuf', '@connectrpc/connect', '@xterm/xterm', 'three')) {
    if ($name -in $dependencies) { throw "Unapproved desktop dependency: $name. A product decision is required." }
}
foreach ($file in @('index.html', 'src/main.ts', 'src/desktop/hostBridge.ts', 'src/desktop/CorePage.vue')) {
    if (-not (Test-Path -LiteralPath (Join-Path $SourceRoot $file) -PathType Leaf)) { throw "Missing desktop entry: $file" }
}
. (Join-Path $PSScriptRoot '..\..\tools\internal\fork-policy.ps1')
$repository = [IO.Path]::GetFullPath((Join-Path $SourceRoot '..'))
$policy = Read-ForkPolicy -Root $repository

$adaptedSet = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
foreach ($entry in $policy.adaptedPaths) {
    $full = Join-Path $SourceRoot ($entry.path.Replace('/', [IO.Path]::DirectorySeparatorChar))
    if (-not (Test-Path -LiteralPath $full -PathType Leaf)) {
        throw "Registered adaptedPaths entry does not exist under dashboard-src: $($entry.path)"
    }
    [void]$adaptedSet.Add($entry.path)
}

$srcDir = [IO.Path]::GetFullPath((Join-Path $SourceRoot 'src'))
$desktopDir = [IO.Path]::GetFullPath((Join-Path $srcDir 'desktop')) + [IO.Path]::DirectorySeparatorChar
$sourceRootResolved = [IO.Path]::GetFullPath($SourceRoot)
$desktopImportPatterns = @(
    'from\s+[''"](?:@/desktop|(?:\.\.?/)+desktop)(?:/[^''"]*)?[''"]',
    '\bimport\s*\(\s*[''"](?:@/desktop|(?:\.\.?/)+desktop)(?:/[^''"]*)?[''"]\s*\)',
    '(?m)^\s*import\s+[''"](?:@/desktop|(?:\.\.?/)+desktop)(?:/[^''"]*)?[''"]'
)

$sourceFiles = Get-ChildItem -LiteralPath $srcDir -Recurse -File | Where-Object {
    $_.Extension -in '.ts', '.mts', '.tsx', '.vue' -and
    -not $_.FullName.StartsWith($desktopDir, [StringComparison]::OrdinalIgnoreCase)
}

foreach ($file in $sourceFiles) {
    $content = [IO.File]::ReadAllText($file.FullName)
    $importsDesktop = $false
    foreach ($pattern in $desktopImportPatterns) {
        if ($content -match $pattern) {
            $importsDesktop = $true
            break
        }
    }
    if (-not $importsDesktop) { continue }

    $relPath = [IO.Path]::GetRelativePath($sourceRootResolved, $file.FullName).Replace('\', '/')
    if (-not $adaptedSet.Contains($relPath)) {
        throw "Unregistered upstream file imports desktop modules: $relPath. Keep shared upstream components decoupled or register it in docs/upstream/ownership.json (adaptedPaths)."
    }
}

Write-Host "Upstream register validated ($($policy.upstream.tag), $(@($policy.adaptedPaths).Count) adapted paths, $(@($policy.excludedPaths).Count) excluded patterns, $(@($policy.skippedCommits).Count) skipped commits)."
Write-Host 'Desktop packaging source boundaries passed.'
