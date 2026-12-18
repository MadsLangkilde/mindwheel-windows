# Builds MindWheel-Setup-<version>.exe: the app (self-contained), the engine with its Swift runtime, and the
# plugin, packed by Inno Setup. Runs on Windows with the .NET 10 SDK, the Swift toolchain for Windows and Inno Setup 6.
#
#   installer\build.ps1                       # kb next to this repository: ..\claude_plugins\kb
#   installer\build.ps1 -Kb C:\src\kb -Platform ARM64
param(
    [string]$Kb = "",
    [ValidateSet("x64", "ARM64")] [string]$Platform = "x64"
)
$ErrorActionPreference = "Stop"
$repo = Split-Path -Parent $PSScriptRoot
if (-not $Kb) { $Kb = Join-Path (Split-Path -Parent $repo) "claude_plugins\kb" }
if (-not (Test-Path (Join-Path $Kb "core\Package.swift"))) { throw "No kb repository at $Kb (pass -Kb)." }
$rid = if ($Platform -eq "ARM64") { "win-arm64" } else { "win-x64" }
$version = (Get-Content (Join-Path $Kb ".claude-plugin\plugin.json") -Raw | ConvertFrom-Json).version
$out = Join-Path $repo "artifacts"
$stage = Join-Path $out "stage-$rid"
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Force $stage | Out-Null

Write-Host "== Engine"
$engine = Join-Path $repo "engine"
swift build -c release --package-path $engine
if ($LASTEXITCODE) { throw "swift build failed" }
$bin = (swift build -c release --package-path $engine --show-bin-path).Trim()
Copy-Item (Join-Path $bin "mindwheel-engine.exe") $stage
Get-ChildItem $bin -Filter *.dll | Copy-Item -Destination $stage
# The Swift runtime (swiftCore, Foundation, ICU, dispatch, …), so a PC without the toolchain runs the engine.
$core = (where.exe swiftCore.dll 2>$null | Select-Object -First 1)
if (-not $core) {
    $core = (Get-ChildItem "$env:LOCALAPPDATA\Programs\Swift\Runtimes" -Recurse -Filter swiftCore.dll -ErrorAction SilentlyContinue |
        Select-Object -First 1).FullName
}
if (-not $core) { throw "Couldn't find the Swift runtime (swiftCore.dll)." }
$runtime = Split-Path -Parent $core
Get-ChildItem $runtime -Filter *.dll | Copy-Item -Destination $stage -Force

Write-Host "== App $version ($rid)"
# The version goes into MindWheel.exe, which compares it with the release feed and passes it to the engine.
dotnet publish (Join-Path $repo "src\MindWheel.App\MindWheel.App.csproj") -c Release -p:Platform=$Platform -r $rid `
    -p:Version=$version -p:InformationalVersion=$version --self-contained true -o $stage
if ($LASTEXITCODE) { throw "dotnet publish failed" }

Write-Host "== Plugin"
$plugin = Join-Path $stage "plugin"
New-Item -ItemType Directory -Force $plugin | Out-Null
foreach ($part in ".claude-plugin", "scripts", "skills", "hooks", "bin", "strategies", "docs", "README.md", "LICENSE") {
    $p = Join-Path $Kb $part
    if (Test-Path $p) { Copy-Item $p $plugin -Recurse }
}
Get-ChildItem $plugin -Recurse -Directory -Filter __pycache__ | Remove-Item -Recurse -Force

Write-Host "== Installer"
$iscc = (Get-Command iscc.exe -ErrorAction SilentlyContinue).Source
if (-not $iscc) { $iscc = "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe" }
if (-not (Test-Path $iscc)) { throw "Inno Setup 6 isn't installed (winget install JRSoftware.InnoSetup)." }
& $iscc "/DAppVersion=$version" "/DStage=$stage" "/DArch=$Platform" "/O$out" (Join-Path $PSScriptRoot "MindWheel.iss")
if ($LASTEXITCODE) { throw "Inno Setup failed" }
Get-ChildItem $out -Filter "MindWheel-Setup-*.exe" | ForEach-Object { Write-Host "Built $($_.FullName)" }
