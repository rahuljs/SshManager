# Local release build: test, publish (self-contained win-x64), portable zip, and the setup if Inno Setup is installed.
#   pwsh build/release.ps1 -Version 1.2.3
# GitHub Actions does the same on every v* tag (see .github/workflows/release.yml).
param(
    [string]$Version = "1.0.0",
    [switch]$SkipTests
)
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$artifacts = Join-Path $root 'artifacts'
$publish = Join-Path $artifacts 'publish'
$env:DOTNET_NOLOGO = '1'

if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
New-Item -ItemType Directory -Force $artifacts | Out-Null

if (-not $SkipTests) {
    dotnet test (Join-Path $root 'SshManager.sln') -c Release
    if ($LASTEXITCODE) { throw "Tests failed" }
}

dotnet publish (Join-Path $root 'src/SshManager.App/SshManager.App.csproj') -c Release -r win-x64 --self-contained `
    -p:PublishReadyToRun=true -p:Version=$Version -o $publish
if ($LASTEXITCODE) { throw "Publish failed" }
Get-ChildItem $publish -Filter *.pdb | Remove-Item

$zip = Join-Path $artifacts "SshManager-$Version-portable-win-x64.zip"
if (Test-Path $zip) { Remove-Item $zip }
Compress-Archive -Path (Join-Path $publish '*') -DestinationPath $zip -CompressionLevel Optimal
Write-Host "Portable: $zip"

$iscc = @(
    (Get-Command iscc -ErrorAction SilentlyContinue)?.Source,
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
) | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
if ($iscc) {
    & $iscc "/DMyVersion=$Version" "/DSourceDir=$publish" "/DOutputDir=$artifacts" (Join-Path $root 'installer/SshManager.iss')
    if ($LASTEXITCODE) { throw "Installer build failed" }
} else {
    Write-Warning "Inno Setup 6 not found: skipped the setup .exe (CI builds it)."
}

Get-ChildItem $artifacts -File | Where-Object Name -match '\.(exe|zip)$' |
    ForEach-Object { "{0}  {1}" -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLower(), $_.Name } |
    Set-Content (Join-Path $artifacts 'SHA256SUMS.txt')
Get-Content (Join-Path $artifacts 'SHA256SUMS.txt')
