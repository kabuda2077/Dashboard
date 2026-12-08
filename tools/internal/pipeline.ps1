#requires -Version 7.0
$ErrorActionPreference = 'Stop'
$script:RepositoryRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$script:PipelineDirectory = $PSScriptRoot
. (Join-Path $PSScriptRoot 'frontend-tools.ps1')
. (Join-Path $PSScriptRoot 'source-fingerprint.ps1')

function Invoke-Checked {
    param([string]$Name, [scriptblock]$Action)
    Write-Host "==> $Name" -ForegroundColor Cyan
    # Native stderr remains diagnostic output. Exit codes decide native success;
    # PowerShell invocation errors still terminate, including missing commands.
    $ErrorActionPreference = 'Stop'
    $PSNativeCommandUseErrorActionPreference = $false
    $global:LASTEXITCODE = 0
    $elapsed = [Diagnostics.Stopwatch]::StartNew()
    & $Action | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "$Name failed (exit $LASTEXITCODE)." }
    Write-Host ('Completed {0} in {1:N2}s.' -f $Name, $elapsed.Elapsed.TotalSeconds)
}

function Test-DesktopSources {
    & (Join-Path $script:RepositoryRoot 'tests\scripts\DesktopSources.Tests.ps1')
}

function Prepare-Frontend {
    Initialize-FrontendTools
    $ci = $env:CI; $previousPath = $env:PATH
    Push-Location (Join-Path $script:RepositoryRoot 'dashboard-src')
    try {
        $env:CI = 'true'
        $env:PATH = (Split-Path $script:FrontendNode -Parent) + [IO.Path]::PathSeparator + $previousPath
        Invoke-Checked 'Frontend dependencies' { & $script:FrontendPnpm install --frozen-lockfile }
    }
    finally { $env:CI = $ci; $env:PATH = $previousPath; Pop-Location }
}

function Test-FrontendFormat {
    Push-Location (Join-Path $script:RepositoryRoot 'dashboard-src')
    try { Invoke-Checked 'Frontend format' { Invoke-FrontendNode node_modules/prettier/bin/prettier.cjs --check src/desktop/ vite.config.ts } }
    finally { Pop-Location }
}

function Test-FrontendLint {
    Push-Location (Join-Path $script:RepositoryRoot 'dashboard-src')
    try { Invoke-Checked 'Frontend lint' { Invoke-FrontendNode node_modules/eslint/bin/eslint.js . --no-fix } }
    finally { Pop-Location }
}

function Test-FrontendTypes {
    Push-Location (Join-Path $script:RepositoryRoot 'dashboard-src')
    try { Invoke-Checked 'Frontend types' { Invoke-FrontendNode node_modules/vue-tsc/bin/vue-tsc.js --build } }
    finally { Pop-Location }
}

function Build-Frontend {
    Push-Location (Join-Path $script:RepositoryRoot 'dashboard-src')
    try {
        Invoke-Checked 'Desktop UI build' { Invoke-FrontendNode node_modules/vite/bin/vite.js build }
    }
    finally { Pop-Location }
    $target = Join-Path $script:RepositoryRoot 'resources\dashboard'
    & (Join-Path $script:PipelineDirectory 'assert-dashboard-assets.ps1') -Path $target
}

function Test-HostFormat {
    Push-Location $script:RepositoryRoot
    try {
        Invoke-Checked '.NET format' {
            dotnet format Dashboard.csproj --verify-no-changes
            if ($LASTEXITCODE -ne 0) { return }
            dotnet format tests/Dashboard.Tests/Dashboard.Tests.csproj --verify-no-changes
        }
    }
    finally { Pop-Location }
}

function Test-Host {
    param([string]$Configuration, [bool]$IncludeWebViewIntegration)
    Push-Location $script:RepositoryRoot
    try {
        Invoke-Checked '.NET restore' { dotnet restore tests/Dashboard.Tests/Dashboard.Tests.csproj -p:Configuration=$Configuration --nologo }
        $reports = Join-Path $script:RepositoryRoot '.tmp\reports\dotnet'
        $testArgs = @('test', 'tests/Dashboard.Tests/Dashboard.Tests.csproj', '-c', $Configuration, '--no-restore', '--nologo', '--logger', 'trx;LogFileName=tests.trx', '--results-directory', $reports)
        if (-not $IncludeWebViewIntegration) {
            $testArgs += @('--filter', 'Category!=WebViewIntegration')
        }
        Invoke-Checked '.NET tests' { & dotnet @testArgs }
    }
    finally { Pop-Location }
}

function Invoke-Verification {
    param([string]$Configuration = 'Release', [bool]$IncludeWebViewIntegration = $false)
    Test-DesktopSources
    Prepare-Frontend
    Test-FrontendFormat
    Test-FrontendLint
    Test-FrontendTypes
    Build-Frontend
    Test-HostFormat
    Test-Host -Configuration $Configuration -IncludeWebViewIntegration $IncludeWebViewIntegration
    Write-Host "Automated verification passed ($Configuration)." -ForegroundColor Green
}

function Publish-Dashboard {
    param([string]$Configuration = 'Release')
    $output = Join-Path $script:RepositoryRoot "artifacts\publish\Dashboard-$Configuration-win-x64"
    if (Test-Path $output) { Remove-Item -LiteralPath $output -Recurse -Force }
    Push-Location $script:RepositoryRoot
    try { Invoke-Checked '.NET publish' { dotnet publish Dashboard.csproj -c $Configuration -r win-x64 --no-restore --nologo -o $output --self-contained false /p:DebugType=None /p:DebugSymbols=false } }
    finally { Pop-Location }
    if (-not (Test-Path (Join-Path $output 'Dashboard.exe'))) { throw 'Published Dashboard.exe is missing.' }
    $rootLoader = Join-Path $output 'WebView2Loader.dll'
    $resourcesLoader = Join-Path $output 'resources\WebView2Loader.dll'
    if (Test-Path $rootLoader) {
        New-Item -ItemType Directory -Force (Split-Path $resourcesLoader) | Out-Null
        Move-Item -LiteralPath $rootLoader -Destination $resourcesLoader -Force
    }
    if ((Test-Path $resourcesLoader) -and (Test-Path (Join-Path $output 'runtimes'))) { Remove-Item (Join-Path $output 'runtimes') -Recurse -Force }
    if (-not (Test-Path $resourcesLoader)) { throw 'Published resources\WebView2Loader.dll is missing.' }
    return $output
}

function Assert-PublishDirectory {
    param([string]$Path)
    if (-not (Test-Path (Join-Path $Path 'Dashboard.exe'))) { throw 'Published Dashboard.exe is missing.' }
    & (Join-Path $script:PipelineDirectory 'assert-dashboard-assets.ps1') -Path (Join-Path $Path 'resources\dashboard')
    $root = [IO.Path]::GetFullPath($Path).TrimEnd('\', '/')
    $forbidden = Get-ChildItem $root -Recurse -File -Force | Where-Object {
        $relative = $_.FullName.Substring($root.Length + 1)
        $_.Name -eq 'settings.json' -or
        $_.Name -match '^(?:mihomo|sing-box)(?:[-.].*)?\.exe$' -or
        $_.Name -match '^config(?:[-.].*)?\.json$' -or
        $_.Extension -in '.log', '.pdb', '.yaml', '.yml' -or
        $relative -match '(?:^|[\\/])(?:webview|EBWebView|logs|icons|backups|profiles?|cores?|configs?)[\\/]'
    }
    if ($forbidden) { throw "Runtime/user data leaked into publish output: $($forbidden[0].Name)" }
}

function Assert-ReleaseArchive {
    param([string]$ArchivePath, [string]$PublishDirectory)
    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
    $root = [IO.Path]::GetFullPath($PublishDirectory).TrimEnd('\', '/')
    $expected = [Collections.Generic.Dictionary[string, string]]::new([StringComparer]::Ordinal)
    foreach ($file in Get-ChildItem $root -Recurse -File -Force) {
        $expected.Add($file.FullName.Substring($root.Length + 1).Replace('\', '/'), $file.FullName)
    }
    $archive = [IO.Compression.ZipFile]::OpenRead($ArchivePath)
    $hash = [Security.Cryptography.SHA256]::Create()
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    try {
        if ($archive.Entries.Count -ne $expected.Count) { throw 'ZIP entry count does not match the publish directory.' }
        foreach ($entry in $archive.Entries) {
            if (-not $seen.Add($entry.FullName) -or -not $expected.ContainsKey($entry.FullName)) {
                throw "Unexpected or duplicate ZIP entry: $($entry.FullName)"
            }
            $stream = $entry.Open()
            try { $actual = [BitConverter]::ToString($hash.ComputeHash($stream)).Replace('-', '') }
            finally { $stream.Dispose() }
            if ($actual -ne (Get-FileHash -LiteralPath $expected[$entry.FullName] -Algorithm SHA256).Hash) {
                throw "ZIP content does not match the publish file: $($entry.FullName)"
            }
        }
    }
    finally { $hash.Dispose(); $archive.Dispose() }
    Write-Host "Verified ZIP names and SHA256 content for $($expected.Count) files."
}

function Write-ReleaseArchive {
    param([string]$PublishDirectory, [string]$OutputZip, $SourceSnapshot)
    if ([IO.Path]::GetFileName($OutputZip) -ne $OutputZip -or $OutputZip -notmatch '\.zip$') { throw 'OutputZip must be a ZIP filename, not a path.' }
    if ($SourceSnapshot) { Assert-ReleaseSourceSnapshot -Root $script:RepositoryRoot -Snapshot $SourceSnapshot }
    Assert-PublishDirectory -Path $PublishDirectory
    $directory = Join-Path $script:RepositoryRoot 'artifacts\releases'
    New-Item -ItemType Directory -Force $directory | Out-Null
    $output = Join-Path $directory $OutputZip
    $temporary = $output + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
    try {
        $root = [IO.Path]::GetFullPath($PublishDirectory).TrimEnd('\', '/')
        $files = @(Get-ChildItem $root -Recurse -File -Force)
        $writer = [IO.Compression.ZipFile]::Open($temporary, [IO.Compression.ZipArchiveMode]::Create)
        try {
            foreach ($file in $files) {
                $relative = $file.FullName.Substring($root.Length + 1).Replace('\', '/')
                [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($writer, $file.FullName, $relative, [IO.Compression.CompressionLevel]::Optimal) | Out-Null
            }
        }
        finally { $writer.Dispose() }
        Assert-ReleaseArchive -ArchivePath $temporary -PublishDirectory $PublishDirectory
        if ($SourceSnapshot) { Assert-ReleaseSourceSnapshot -Root $script:RepositoryRoot -Snapshot $SourceSnapshot }
        if (Test-Path $output) { [IO.File]::Replace($temporary, $output, [NullString]::Value) }
        else { [IO.File]::Move($temporary, $output) }
    }
    finally { if (Test-Path $temporary) { Remove-Item -LiteralPath $temporary } }
    return $output
}
