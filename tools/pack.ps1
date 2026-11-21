param(
    [string] $Configuration = "Release",
    [switch] $RequireSignature,
    [string] $PfxPath
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
Set-Location -LiteralPath $root

function Get-ProductVersion {
    $propsPath = Join-Path $root "Directory.Build.props"
    [xml] $props = Get-Content -Raw -LiteralPath $propsPath
    $version = [string] $props.Project.PropertyGroup.Version
    if ([string]::IsNullOrWhiteSpace($version)) {
        throw "Directory.Build.props no define Version. Es la única fuente de la versión del producto."
    }

    return $version.Trim()
}

function Invoke-CodeSign([string] $Path) {
    $signArgs = @{
        TargetPath = $Path
    }
    if (-not [string]::IsNullOrWhiteSpace($PfxPath)) {
        $signArgs["PfxPath"] = $PfxPath
    }

    if ($RequireSignature) {
        & $sign @signArgs -Require
    } else {
        & $sign @signArgs
    }

    if ($LASTEXITCODE -ne 0) {
        throw "La firma de $Path falló (código $LASTEXITCODE)."
    }
}

$project = Join-Path $root "src\IBEGA.Kompressor.App\IBEGA.Kompressor.App.csproj"
$publishDir = Join-Path $root "artifacts\publish\win-x64"
$iss = Join-Path $root "installer\ibega-kompressor.iss"
$sign = Join-Path $root "tools\sign-unpackaged-host.ps1"
$version = Get-ProductVersion
Write-Host "Versión (Directory.Build.props): $version"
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
Invoke-CodeSign $exe

& $iscc "/DMyAppVersion=$version" $iss
if ($LASTEXITCODE -ne 0) {
    throw "Inno Setup falló."
}

$setup = Get-ChildItem (Join-Path $root "artifacts\installer\IBEGA-Kompressor-Setup-*.exe") |
    Sort-Object LastWriteTime -Descending |
    Select-Object -First 1
if (-not $setup) {
    throw "Inno Setup no dejó el instalador en artifacts\installer."
}

Invoke-CodeSign $setup.FullName
Write-Host "Instalador:" $setup.FullName
