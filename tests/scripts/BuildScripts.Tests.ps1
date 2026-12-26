#requires -Version 7.0
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'TestPaths.ps1')
. (Join-Path $PSScriptRoot '..\..\tools\internal\pipeline.ps1')
Initialize-FrontendTools
$script:calls = [Collections.Generic.List[string]]::new()
function Test-DesktopSources { $script:calls.Add('sources') }
function Prepare-Frontend { $script:calls.Add('install') }
function Test-FrontendFormat { $script:calls.Add('format') }
function Test-FrontendLint { $script:calls.Add('lint') }
function Test-FrontendTypes { $script:calls.Add('types') }
function Build-Frontend { $script:calls.Add('ui') }
function Test-HostFormat { $script:calls.Add('host-format') }
function Test-Host { param($Configuration, $IncludeWebViewIntegration) $script:calls.Add("host:$Configuration") }
function Assert-True { param([bool]$Value, [string]$Message) if (-not $Value) { throw $Message } }

Invoke-Verification -Configuration Release 6>$null
Assert-True (($script:calls -join ',') -eq 'sources,install,format,lint,types,ui,host-format,host:Release') 'Verification order or step count changed.'
$script:calls.Clear()
function Test-FrontendTypes { $script:calls.Add('types'); throw 'expected type failure' }
$failed = $false
try { Invoke-Verification -Configuration Release } catch { $failed = $_.Exception.Message -like '*expected type failure*' }
Assert-True $failed 'An earlier failure must stop the pipeline.'
Assert-True (($script:calls -join ',') -eq 'sources,install,format,lint,types') 'Build/test work ran after an earlier failure.'
$failed = $false
try { Invoke-Checked 'expected native failure' { $global:LASTEXITCODE = 23 } } catch { $failed = $_.Exception.Message -like '*exit 23*' }
$global:LASTEXITCODE = 0
Assert-True $failed 'Native non-zero exit was not propagated.'
$failed = $false
try { Invoke-Checked 'expected missing executable' { & 'dashboard-no-such-command-for-test' } 2>$null } catch { $failed = $true }
Assert-True $failed 'A missing executable must not be treated as a successful step.'

$temp = New-TemporaryTestDirectory 'build-scripts'
$script:RepositoryRoot = $temp
$publish = Join-Path $temp 'publish'
New-Item -ItemType Directory -Force (Join-Path $publish 'resources\dashboard\assets') | Out-Null
try {
    # Tracked desktop icons must keep their required size variants and tray theme colors.
    $repoResources = Join-Path $PSScriptRoot '../../resources'
    foreach ($kind in @('app', 'tray', 'tray-light')) {
        $bytes = [IO.File]::ReadAllBytes((Join-Path $repoResources "$kind.ico"))
        Assert-True ([BitConverter]::ToUInt16($bytes, 4) -eq 7) 'Desktop icons lost required size variants.'
        $entry = 6 + 5 * 16
        $stream = [IO.MemoryStream]::new($bytes, [BitConverter]::ToInt32($bytes, $entry + 12), [BitConverter]::ToInt32($bytes, $entry + 8))
        $bitmap = [Drawing.Bitmap]::new($stream)
        try {
            Assert-True ($bitmap.Width -eq 128 -and $bitmap.Height -eq 128) 'Icon frame cannot be decoded at its declared size.'
            if ($kind -ne 'app') {
                $expected = if ($kind -eq 'tray') { [Drawing.Color]::White } else { [Drawing.Color]::FromArgb(29, 29, 31) }
                $opaquePixels = 0
                $transparentPixels = 0
                for ($y = 0; $y -lt $bitmap.Height; $y++) {
                    for ($x = 0; $x -lt $bitmap.Width; $x++) {
                        $pixel = $bitmap.GetPixel($x, $y)
                        if ($pixel.A -eq 0) { $transparentPixels++ }
                        elseif ($pixel.A -eq 255) {
                            Assert-True ($pixel.ToArgb() -eq $expected.ToArgb()) 'Tray icon foreground has the wrong theme color.'
                            $opaquePixels++
                        }
                    }
                }
                Assert-True ($opaquePixels -gt 0 -and $transparentPixels -gt 0) 'Tray icons must have a visible shape and transparent background.'
            }
        }
        finally { $bitmap.Dispose(); $stream.Dispose() }
    }
    [IO.File]::WriteAllText((Join-Path $publish 'Dashboard.exe'), 'fixture, not an executable')
    [IO.File]::WriteAllText((Join-Path $publish 'resources\dashboard\index.html'), '<script src="./assets/app.js"></script>')
    [IO.File]::WriteAllText((Join-Path $publish 'resources\dashboard\assets\app.js'), 'fixture')
    $notices = Join-Path $publish 'resources\dashboard\THIRD_PARTY_NOTICES.md'
    [IO.File]::WriteAllText($notices, 'Copyright 2024 Zephyruso')
    $failed = $false
    try { Write-ReleaseArchive $publish 'test.zip' | Out-Null } catch { $failed = $_.Exception.Message -like '*Incomplete zashboard MIT notice*' }
    Assert-True $failed 'A copyright line without the full zashboard permission notice was accepted.'
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot '../../dashboard-src/LICENSE') -Destination $notices -Force
    $zip = Write-ReleaseArchive $publish 'test.zip'
    Assert-True (Test-Path $zip) 'Verified fixture archive was not produced.'
    [IO.File]::WriteAllText((Join-Path $publish 'resources\dashboard\assets\app.js'), 'updated fixture')
    $originalHash = (Get-FileHash $zip).Hash
    $zip = Write-ReleaseArchive $publish 'test.zip'
    Assert-True ((Get-FileHash $zip).Hash -ne $originalHash) 'An existing release could not be replaced with verified new content.'
    $before = (Get-FileHash $zip).Hash
    $tampered = Join-Path $temp 'tampered.zip'
    Copy-Item $zip $tampered
    $archive = [IO.Compression.ZipFile]::Open($tampered, [IO.Compression.ZipArchiveMode]::Update)
    try {
        $archive.GetEntry('resources/dashboard/assets/app.js').Delete()
        $writer = [IO.StreamWriter]::new($archive.CreateEntry('resources/dashboard/assets/app.js').Open())
        try { $writer.Write('changed bytes, same entry name and count') } finally { $writer.Dispose() }
    } finally { $archive.Dispose() }
    $failed = $false
    try { Assert-ReleaseArchive -ArchivePath $tampered -PublishDirectory $publish } catch { $failed = $_.Exception.Message -like '*ZIP content does not match*' }
    Assert-True $failed 'A ZIP with correct names but changed content was accepted.'
    [IO.File]::WriteAllText((Join-Path $publish 'settings.json'), 'must not be packaged')
    $failed = $false
    try { Write-ReleaseArchive $publish 'test.zip' | Out-Null } catch { $failed = $_.Exception.Message -like '*leaked*' }
    Assert-True $failed 'User settings were allowed into the release.'
    Assert-True ((Get-FileHash $zip).Hash -eq $before) 'A failed candidate overwrote an existing archive.'
    Remove-Item (Join-Path $publish 'settings.json')
    foreach ($relative in @('profiles\config.yaml', 'profile\nested\user.json', 'cores\renamed.exe', 'config\user.json', 'mihomo.exe', 'sing-box.exe', 'mihomo-windows-amd64.exe', 'config.json', 'config.test.json', 'custom.yml', 'resources\webview\user.db', 'resources\logs\dashboard.log', 'resources\icons\cached.png', 'backups\state.json', '.hidden\settings.json')) {
        $file = Join-Path $publish $relative
        New-Item -ItemType Directory -Force (Split-Path $file) | Out-Null
        [IO.File]::WriteAllText($file, 'must not be packaged')
        $failed = $false
        try { Write-ReleaseArchive $publish 'test.zip' | Out-Null } catch { $failed = $_.Exception.Message -like '*leaked*' }
        Assert-True $failed "Forbidden release file was accepted: $relative"
        Assert-True ((Get-FileHash $zip).Hash -eq $before) 'Rejected candidate replaced an existing archive.'
        Remove-Item -LiteralPath $file
    }
    Remove-Item (Join-Path $publish 'resources\dashboard\assets\app.js')
    $failed = $false
    try { Assert-PublishDirectory $publish } catch { $failed = $true }
    Assert-True $failed 'Missing entry dependency was not detected.'
    $failed = $false
    try { Write-ReleaseArchive $publish '../escape.zip' | Out-Null } catch { $failed = $true }
    Assert-True $failed 'An archive path escaped the release directory.'
}
finally { Remove-TemporaryTestDirectory $temp }
# Verify PowerShell 7's native output handling with actual process redirection.
# Warnings must remain visible; a failing exit must still stop the pipeline.
$stderrFixture = Join-Path $PSScriptRoot 'native-stderr.cjs'
$engine = (Get-Process -Id $PID).Path
$probe = New-TemporaryTestDirectory 'native-stderr'
try {
    $wrapper = Join-Path $probe 'probe.ps1'
    $pipelinePath = Join-Path $PSScriptRoot '..\..\tools\internal\pipeline.ps1'
    $code = ". '" + $pipelinePath.Replace("'", "''") + "'`n" +
        "`$PSNativeCommandUseErrorActionPreference = `$true`n" +
        "Invoke-Checked 'native stderr regression' { & '" + $script:FrontendNode.Replace("'", "''") + "' '" + $stderrFixture.Replace("'", "''") + "' }`n"
    [IO.File]::WriteAllText($wrapper, $code)
    $child = Start-Process -FilePath $engine -ArgumentList @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $wrapper) -NoNewWindow -RedirectStandardOutput (Join-Path $probe 'stdout.log') -RedirectStandardError (Join-Path $probe 'stderr.log') -PassThru
    $null = $child.Handle
    $child.WaitForExit()
    Assert-True ($child.ExitCode -eq 0) 'Successful multi-line native stderr was rejected under output redirection.'
    $stderr = [IO.File]::ReadAllText((Join-Path $probe 'stderr.log'))
    Assert-True ($stderr -match 'warning-one' -and $stderr -match 'warning-two') 'Native warnings disappeared.'
    $code = $code.Replace("' }", "' 19 }")
    [IO.File]::WriteAllText($wrapper, $code)
    $child = Start-Process -FilePath $engine -ArgumentList @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $wrapper) -NoNewWindow -RedirectStandardOutput (Join-Path $probe 'failed.stdout.log') -RedirectStandardError (Join-Path $probe 'failed.stderr.log') -PassThru
    $null = $child.Handle
    $child.WaitForExit()
    Assert-True ($child.ExitCode -ne 0) 'A native failure with multi-line stderr was ignored.'
    Assert-True ([IO.File]::ReadAllText((Join-Path $probe 'failed.stderr.log')) -match 'exit 19') 'Native exit code was not propagated.'
}
finally {
    try {
        $reports = Get-TestReportDirectory 'build-scripts'
        Get-ChildItem -LiteralPath $probe -Filter '*.log' -File | Copy-Item -Destination $reports -Force
    }
    finally { Remove-TemporaryTestDirectory $probe }
}
# Exercise the public entry: maintenance must not build the application or run twice in All.
$scopeFixture = New-TemporaryTestDirectory 'check-scope'
try {
    $fixtureTools = Join-Path $scopeFixture 'tools'
    $fixtureTests = Join-Path $scopeFixture 'tests/scripts'
    New-Item -ItemType Directory -Force (Join-Path $fixtureTools 'internal'), $fixtureTests | Out-Null
    Copy-Item (Join-Path $PSScriptRoot '../../tools/check.ps1') (Join-Path $fixtureTools 'check.ps1')
    [IO.File]::WriteAllText((Join-Path $fixtureTools 'internal/pipeline.ps1'), @'
function Invoke-Checked { param($Name, [scriptblock]$Action) & $Action }
function Invoke-Verification { 'APPLICATION' }
'@)
    foreach ($name in @('BuildScripts', 'ReleaseInputs', 'DevelopmentPaths', 'Documentation', 'UpstreamAudit')) {
        [IO.File]::WriteAllText((Join-Path $fixtureTests "$name.Tests.ps1"), "`$global:LASTEXITCODE = 19`n'MAINTENANCE:$name'")
    }
    foreach ($scope in @('', 'Maintenance', 'All')) {
        $arguments = @('-NoProfile', '-File', (Join-Path $fixtureTools 'check.ps1'))
        if ($scope) { $arguments += @('-Scope', $scope) }
        $output = @(& $engine @arguments)
        Assert-True ($LASTEXITCODE -eq 0) "Check scope failed: $scope"
        $applicationCount = @($output | Where-Object { $_ -eq 'APPLICATION' }).Count
        $maintenanceCount = @($output | Where-Object { $_ -like 'MAINTENANCE:*' }).Count
        Assert-True ($applicationCount -eq [int]($scope -ne 'Maintenance')) "Incorrect application execution for scope: $scope"
        Assert-True ($maintenanceCount -eq $(if ($scope) { 5 } else { 0 })) "Incorrect maintenance execution for scope: $scope"
    }
    [IO.File]::WriteAllText((Join-Path $fixtureTests 'ReleaseInputs.Tests.ps1'), "throw 'expected maintenance failure'")
    $output = @(& $engine -NoProfile -File (Join-Path $fixtureTools 'check.ps1') -Scope All 2>&1)
    Assert-True ($LASTEXITCODE -ne 0 -and 'APPLICATION' -notin $output) 'A maintenance failure did not stop All before application work.'
    $global:LASTEXITCODE = 0
}
finally { Remove-TemporaryTestDirectory $scopeFixture }
Write-Host 'Build/release pipeline regression tests passed.' -ForegroundColor Green
