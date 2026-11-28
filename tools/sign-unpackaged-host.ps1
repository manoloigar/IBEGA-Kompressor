param(
    [Parameter(Mandatory = $true)]
    [string] $TargetPath,

    # Sin certificado, -Require hace fallar el script. Sin el switch, avisa y sale 0
    # para no romper el build local, y no dice que el archivo quedó firmado.
    [switch] $Require,

    [string] $PfxPath,

    [string] $TimestampUrl = "http://timestamp.digicert.com"
)

$ErrorActionPreference = "Stop"

function Exit-Unsigned([string] $Message) {
    if ($Require) {
        throw $Message
    }

    Write-Host "sign-unpackaged-host: $Message"
    exit 0
}

if (-not (Test-Path -LiteralPath $TargetPath)) {
    Exit-Unsigned "No se encontró el archivo a firmar: $TargetPath"
}

function Resolve-PfxPath {
    if (-not [string]::IsNullOrWhiteSpace($PfxPath)) {
        return $PfxPath
    }

    if (-not [string]::IsNullOrWhiteSpace($env:IBEGA_SIGN_PFX) -and (Test-Path -LiteralPath $env:IBEGA_SIGN_PFX)) {
        return $env:IBEGA_SIGN_PFX
    }

    return $null
}

function Resolve-SignTool {
    $cmd = Get-Command signtool.exe -ErrorAction SilentlyContinue
    if ($cmd) {
        return $cmd.Source
    }

    $kits = "${env:ProgramFiles(x86)}\Windows Kits\10\bin"
    if (-not (Test-Path -LiteralPath $kits)) {
        return $null
    }

    $found = Get-ChildItem -LiteralPath $kits -Recurse -Filter signtool.exe -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -match '\\x64\\signtool.exe$' } |
        Sort-Object FullName -Descending |
        Select-Object -First 1
    if ($found) {
        return $found.FullName
    }

    return $null
}

$resolvedPfx = Resolve-PfxPath
$certificate = $null
if (-not $resolvedPfx) {
    try {
        $certificate = Get-ChildItem -Path Cert:\CurrentUser\My -CodeSigningCert -ErrorAction SilentlyContinue |
            Where-Object { $_.Subject -eq "CN=IBEGA Development" -and $_.HasPrivateKey } |
            Select-Object -First 1
    } catch {
        $certificate = $null
    }
}

if (-not $resolvedPfx -and -not $certificate) {
    Exit-Unsigned "No hay certificado (PFX en -PfxPath o IBEGA_SIGN_PFX, ni CN=IBEGA Development en Cert:\CurrentUser\My). No se firmó '$TargetPath'."
}

$signtool = Resolve-SignTool
if (-not $signtool) {
    throw "Hay certificado, pero no está signtool.exe. Sin él no se puede sellar con RFC 3161 (/tr $TimestampUrl /td sha256)."
}

if ($resolvedPfx) {
    if (-not (Test-Path -LiteralPath $resolvedPfx)) {
        throw "No se encontró el PFX: $resolvedPfx"
    }

    if ([string]::IsNullOrWhiteSpace($env:IBEGA_SIGN_PASSWORD)) {
        throw "Hay un PFX pero falta la contraseña en IBEGA_SIGN_PASSWORD."
    }

    $secure = ConvertTo-SecureString -String $env:IBEGA_SIGN_PASSWORD -AsPlainText -Force
    $imported = @(Import-PfxCertificate -FilePath $resolvedPfx -CertStoreLocation Cert:\CurrentUser\My -Password $secure) |
        Select-Object -First 1
    if (-not $imported) {
        throw "No se pudo importar el PFX en Cert:\CurrentUser\My."
    }

    # Un certificado privado solo da Status Valid si la máquina confía en él.
    if ($env:IBEGA_SIGN_TRUST_FOR_VERIFY -eq "1") {
        Import-PfxCertificate -FilePath $resolvedPfx -CertStoreLocation Cert:\CurrentUser\Root -Password $secure | Out-Null
        Import-PfxCertificate -FilePath $resolvedPfx -CertStoreLocation Cert:\CurrentUser\TrustedPublisher -Password $secure | Out-Null
    }

    $thumbprint = $imported.Thumbprint
} else {
    $thumbprint = $certificate.Thumbprint
}

& $signtool @(
    "sign",
    "/fd", "SHA256",
    "/sha1", $thumbprint,
    "/tr", $TimestampUrl,
    "/td", "sha256",
    $TargetPath
)
if ($LASTEXITCODE -ne 0) {
    throw "signtool devolvió $LASTEXITCODE al firmar '$TargetPath'."
}

$signature = Get-AuthenticodeSignature -LiteralPath $TargetPath
if ([string] $signature.Status -ne "Valid") {
    throw "La firma de '$TargetPath' no es válida: $($signature.Status). $($signature.StatusMessage)"
}

Write-Host "Firma válida (Status=Valid) con sello RFC 3161: $TargetPath"
exit 0
