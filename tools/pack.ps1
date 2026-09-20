param(
    [string] $Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
Set-Location -LiteralPath $root

$project = Join-Path $root "src\IBEGA.Kompressor.App\IBEGA.Kompressor.App.csproj"
$publishDir = Join-Path $root "artifacts\publish\win-x64"
$iss = Join-Path $root "installer\ibega-kompressor.iss"
$sign = Join-Path $root "tools\sign-unpackaged-host.ps1"
$iscc = Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe"
if (-not (Test-Path -LiteralPath $iscc)) {
    $iscc = "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe"
}
if (-not (Test-Path -LiteralPath $iscc)) {
    throw "No se encontró ISCC.exe. Instala Inno Setup 6."
}

if (Test-Path -LiteralPath $publishDir) {
    Remove-Item -LiteralPath $publishDir -Recurse -Force
}

dotnet publish $project `
    -c $Configuration `
    -p:Platform=x64 `
    -p:DebugType=none `
    -p:DebugSymbols=false `
    --self-contained true `
    -r win-x64 `
    -o $publishDir
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish falló."
}

Get-ChildItem -LiteralPath $publishDir -Filter *.pdb -Recurse -ErrorAction SilentlyContinue |
    Remove-Item -Force

$exe = Join-Path $publishDir "IBEGA.Kompressor.App.exe"
if (Test-Path -LiteralPath $sign) {
    & $sign -TargetPath $exe
}

& $iscc $iss
if ($LASTEXITCODE -ne 0) {
    throw "Inno Setup falló."
}

$setup = Get-ChildItem (Join-Path $root "artifacts\installer\IBEGA-Kompressor-Setup-*.exe") |
    Sort-Object LastWriteTime -Descending |
    Select-Object -First 1
if ($setup -and (Test-Path -LiteralPath $sign)) {
    & $sign -TargetPath $setup.FullName
}

Write-Host "Instalador:" $setup.FullName
