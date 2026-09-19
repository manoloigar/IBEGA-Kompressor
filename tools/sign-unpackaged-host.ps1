param(
    [Parameter(Mandatory = $true)]
    [string] $TargetPath
)

# Smart App Control / WDAC on the Windows worker blocks an unsigned apphost.
# Sign with a per-user code-signing cert if one exists (never fails the build).
$ErrorActionPreference = "Continue"
if (-not (Test-Path -LiteralPath $TargetPath)) {
    exit 0
}

$cert = Get-ChildItem Cert:\CurrentUser\My -CodeSigningCert -ErrorAction SilentlyContinue |
    Where-Object { $_.Subject -eq "CN=IBEGA Development" -and $_.HasPrivateKey } |
    Select-Object -First 1

if (-not $cert) {
    exit 0
}

try {
    Set-AuthenticodeSignature -FilePath $TargetPath -Certificate $cert -HashAlgorithm SHA256 | Out-Null
} catch {
    Write-Host "sign-unpackaged-host: $($_.Exception.Message)"
}
exit 0
