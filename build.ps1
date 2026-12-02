# Builds FreeKeeper: self-contained Release publish into .\publish, then the installer into .\dist (if Inno Setup 6 is installed).
param([switch]$NoInstaller)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot

Write-Host "Checking theme contrast..." -ForegroundColor Cyan
dotnet run --project "$root\tools\ThemeCheck" -nologo -v q
if ($LASTEXITCODE -ne 0) { throw "A theme fails the contrast rules (see above). Fix it in src\FreeKeeper.Core\Themes\themes.json." }

Write-Host "Publishing FreeKeeper (self-contained, ReadyToRun)..." -ForegroundColor Cyan
if (Test-Path "$root\publish") { Remove-Item "$root\publish" -Recurse -Force }
dotnet publish "$root\src\FreeKeeper.App\FreeKeeper.App.csproj" -c Release -r win-x64 --self-contained true `
    -p:PublishReadyToRun=true -p:DebugType=none -p:SatelliteResourceLanguages=en -o "$root\publish" -nologo
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }
dotnet publish "$root\src\FreeKeeper.Cli\FreeKeeper.Cli.csproj" -c Release -r win-x64 --self-contained true `
    -p:PublishReadyToRun=true -p:DebugType=none -p:SatelliteResourceLanguages=en -o "$root\publish" -nologo
if ($LASTEXITCODE -ne 0) { throw "dotnet publish (freekeeper-cli) failed" }

if ($NoInstaller) { return }

$iscc = @(
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1

if (-not $iscc) {
    Write-Warning "Inno Setup 6 isn't installed, so only .\publish was built. Install it with:  winget install JRSoftware.InnoSetup"
    return
}
Write-Host "Building installer..." -ForegroundColor Cyan
& $iscc "$root\installer\FreeKeeper.iss"
if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed" }
Get-ChildItem "$root\dist\*.exe" | ForEach-Object { Write-Host "Installer: $($_.FullName)" -ForegroundColor Green }
