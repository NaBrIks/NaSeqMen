<#
.SYNOPSIS
    Publishes self-contained win-x64 Portable ZIP and Inno Setup installer for NaSeqMen.
.DESCRIPTION
    Shared release packager used both locally and by GitHub Actions (.github/workflows/release.yml).
#>
param(
    [string] $Version = '',
    [switch] $SkipTests,
    [switch] $SkipInstaller
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Path $PSScriptRoot -Parent
Set-Location $repoRoot

function Fail([string]$msg) {
    Write-Host "ERROR: $msg" -ForegroundColor Red
    exit 1
}

# 1. Resolve version from Directory.Build.props unless overridden
$propsPath = Join-Path $repoRoot 'Directory.Build.props'
$propsContent = Get-Content -LiteralPath $propsPath -Raw -Encoding UTF8
if (-not $Version) {
    if ($propsContent -notmatch '<VersionMajor>(\d+)</VersionMajor>' -or
        $propsContent -notmatch '<VersionMinor>(\d+)</VersionMinor>' -or
        $propsContent -notmatch '<VersionPatch[^>]*>(\d+)</VersionPatch>') {
        Fail "Could not read VersionMajor/VersionMinor/VersionPatch from Directory.Build.props"
    }
    $maj = [regex]::Match($propsContent, '<VersionMajor>(\d+)</VersionMajor>').Groups[1].Value
    $min = [regex]::Match($propsContent, '<VersionMinor>(\d+)</VersionMinor>').Groups[1].Value
    $pat = [regex]::Match($propsContent, '<VersionPatch[^>]*>(\d+)</VersionPatch>').Groups[1].Value
    $Version = "$maj.$min.$pat"
}
$verParts = $Version.Split('.')
$patchArg = if ($verParts.Count -ge 3) { $verParts[2] } else { '0' }

Write-Host "=== NaSeqMen Release Packager v$Version (win-x64 self-contained) ===" -ForegroundColor Cyan

# 2. Clean staging directories
$publishRoot = Join-Path $repoRoot '.publish'
$stageRoot   = Join-Path $publishRoot 'stage'
$appStage    = Join-Path $stageRoot 'app'
$portStage   = Join-Path $stageRoot 'portable'
$releaseDir  = Join-Path $publishRoot 'release'

# Stop any host processes running inside .publish
Get-Process -Name 'NaSeqMen.Host' -ErrorAction SilentlyContinue | Where-Object {
    $_.Path -and $_.Path.StartsWith($publishRoot, [StringComparison]::OrdinalIgnoreCase)
} | ForEach-Object {
    Stop-Process -InputObject $_ -Force -ErrorAction SilentlyContinue
    $_.WaitForExit(5000) | Out-Null
}

foreach ($dir in @($stageRoot, $releaseDir)) {
    if (Test-Path -LiteralPath $dir) {
        Remove-Item -LiteralPath $dir -Recurse -Force
    }
}
New-Item -ItemType Directory -Force -Path $appStage, $portStage, $releaseDir | Out-Null

# 3. Restore, build, and optionally run tests
Write-Host 'Restoring and building solution (Release)...'
dotnet restore 'src\NaSeqMen.slnx' --nologo
if ($LASTEXITCODE -ne 0) { Fail 'dotnet restore failed.' }

dotnet build 'src\NaSeqMen.slnx' -c Release --no-restore --nologo "-p:VersionPatch=$patchArg"
if ($LASTEXITCODE -ne 0) { Fail 'dotnet build failed.' }

if (-not $SkipTests) {
    Write-Host 'Running automated test suite...'
    dotnet run --project 'src\NaSeqMen.Tests\NaSeqMen.Tests.csproj' -c Release --no-build
    if ($LASTEXITCODE -ne 0) { Fail 'Automated tests failed.' }
}

# 4. Publish self-contained win-x64 Host (no trimming / no single-file so Roslyn & dynamic plugins work on disk)
Write-Host 'Publishing NaSeqMen.Host (self-contained win-x64)...'
dotnet publish 'src\NaSeqMen.Host\NaSeqMen.Host.csproj' `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=false `
    -p:PublishTrimmed=false `
    -p:PublishReadyToRun=false `
    -p:DebugType=none `
    -p:DebugSymbols=false `
    "-p:VersionPatch=$patchArg" `
    -o $appStage `
    --nologo
if ($LASTEXITCODE -ne 0) { Fail 'Host publish failed.' }

# Remove any plugin output that MSBuild's StageExternalPlugins target may have copied into bin/,
# then republish the external plugins cleanly from Release with Core stripped.
$pluginsOut = Join-Path $appStage 'plugins'
if (Test-Path -LiteralPath $pluginsOut) {
    Remove-Item -LiteralPath $pluginsOut -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $pluginsOut | Out-Null

$externalPlugins = @(
    @{ Name = 'NaSeqMen.Nodes.NaFlexDeck'; Proj = 'src\NaSeqMen.Nodes.NaFlexDeck\NaSeqMen.Nodes.NaFlexDeck.csproj' }
    @{ Name = 'NaSeqMen.Nodes.Codex';   Proj = 'src\NaSeqMen.Nodes.Codex\NaSeqMen.Nodes.Codex.csproj' }
    @{ Name = 'NaSeqMen.Nodes.Antigravity'; Proj = 'src\NaSeqMen.Nodes.Antigravity\NaSeqMen.Nodes.Antigravity.csproj' }
    @{ Name = 'NaSeqMen.Nodes.Obs';          Proj = 'src\NaSeqMen.Nodes.Obs\NaSeqMen.Nodes.Obs.csproj' }
    @{ Name = 'NaSeqMen.Nodes.Interception'; Proj = 'src\NaSeqMen.Nodes.Interception\NaSeqMen.Nodes.Interception.csproj' }
    @{ Name = 'NaSeqMen.Nodes.Windows';      Proj = 'src\NaSeqMen.Nodes.Windows\NaSeqMen.Nodes.Windows.csproj' }
)

foreach ($p in $externalPlugins) {
    Write-Host "Publishing external plugin $($p.Name)..."
    $pOut = Join-Path $pluginsOut $p.Name
    dotnet publish $p.Proj `
        -c Release `
        --no-self-contained `
        -p:DebugType=none `
        -p:DebugSymbols=false `
        "-p:VersionPatch=$patchArg" `
        -o $pOut `
        --nologo
    if ($LASTEXITCODE -ne 0) { Fail "Plugin publish failed for $($p.Name)." }

    # Ensure shared Host assemblies (Core, NaTagBus, Scripting, Roslyn) are loaded from host root, never duplicated in plugins/
    foreach ($sharedName in @('NaSeqMen.Core.dll', 'NaTagBus.dll', 'NaSeqMen.Nodes.Scripting.dll')) {
        $dup = Join-Path $pOut $sharedName
        if (Test-Path -LiteralPath $dup) { Remove-Item -LiteralPath $dup -Force }
    }
    Get-ChildItem -LiteralPath $pOut -Filter 'Microsoft.CodeAnalysis*.dll' -File -ErrorAction SilentlyContinue | Remove-Item -Force
}

# Remove debug symbols, XML docs, and any accidental interception.dll from distribution
Write-Host 'Cleaning symbols and XML docs...'
Get-ChildItem -LiteralPath $appStage -Recurse -File -Include '*.pdb', '*.xml', 'interception.dll' | Remove-Item -Force

# Verify WPF / UIAutomation runtime assemblies required by external plugins are staged in self-contained root
foreach ($uiaDll in @('UIAutomationClient.dll', 'UIAutomationTypes.dll')) {
    if (-not (Test-Path -LiteralPath (Join-Path $appStage $uiaDll))) {
        Fail "Missing required runtime assembly '$uiaDll' in $appStage (check <UseWPF>true</UseWPF> in NaSeqMen.Host.csproj)."
    }
}

# Copy license, notices, docs, and changelog into distribution root
foreach ($doc in @('LICENSE', 'THIRD_PARTY_NOTICES.md', 'README.md', 'README.ru.md', 'CHANGELOG.md')) {
    $srcFile = Join-Path $repoRoot $doc
    if (Test-Path -LiteralPath $srcFile) {
        Copy-Item -LiteralPath $srcFile -Destination $appStage -Force
    }
}

# 5. Build Portable ZIP (adds portable.mode marker so workspace.json lives beside exe)
Write-Host 'Staging Portable directory...'
Copy-Item -Path "$appStage\*" -Destination $portStage -Recurse -Force
Set-Content -LiteralPath (Join-Path $portStage 'portable.mode') -Value 'portable' -Encoding ASCII
$zipPath = Join-Path $releaseDir "NaSeqMen-v$Version-win-x64-portable.zip"
Write-Host "Compressing Portable ZIP -> $zipPath ..."
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($portStage, $zipPath, [System.IO.Compression.CompressionLevel]::Optimal, $false)

# 6. Build Inno Setup installer (no portable.mode -> workspace.json in %APPDATA%\NaSeqMen)
if (-not $SkipInstaller) {
    $iscc = @(
        (Get-Command 'ISCC.exe' -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source -ErrorAction SilentlyContinue),
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'),
        (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
        (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe')
    ) | Where-Object { $_ -and (Test-Path -LiteralPath $_) } | Select-Object -First 1

    if (-not $iscc) {
        Fail 'Inno Setup 6 (ISCC.exe) not found. Install JRSoftware.InnoSetup or pass -SkipInstaller.'
    }

    Write-Host "Compiling Inno Setup installer with $iscc..."
    & $iscc "/DAppVersion=$Version" "/DStageDir=$appStage" "/DOutputDir=$releaseDir" (Join-Path $repoRoot 'installer\NaSeqMen.iss')
    if ($LASTEXITCODE -ne 0) { Fail 'Inno Setup compilation failed.' }
}

# 7. Write SHA256SUMS.txt
Write-Host 'Generating SHA256SUMS.txt...'
$sumLines = Get-ChildItem -LiteralPath $releaseDir -File | Where-Object { $_.Name -ne 'SHA256SUMS.txt' } | Sort-Object Name | ForEach-Object {
    $hash = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $($_.Name)"
}
Set-Content -LiteralPath (Join-Path $releaseDir 'SHA256SUMS.txt') -Value $sumLines -Encoding ASCII

Write-Host '=== Release Artifacts Ready ===' -ForegroundColor Green
Get-ChildItem -LiteralPath $releaseDir | Select-Object Name, @{N='SizeMB';E={[Math]::Round($_.Length / 1MB, 2)}} | Format-Table -AutoSize
