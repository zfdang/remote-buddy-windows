# Copyright (C) 2026 Remote Buddy Contributors
# SPDX-License-Identifier: GPL-3.0-only

param([Parameter(Mandatory)] [string]$Path)

$ErrorActionPreference = 'Stop'
$signature = Get-AuthenticodeSignature -LiteralPath $Path
if ($signature.Status -ne 'Valid') {
    throw "Invalid Authenticode signature: $($signature.Status)"
}
$signer = $signature.SignerCertificate
if ($signature.SignatureType -ne 'Authenticode' -or !$signer -or $signer.Subject -eq $signer.Issuer) {
    throw 'Expected an embedded signature from a CA-issued code signing certificate.'
}
if (!$signature.TimeStamperCertificate) {
    throw 'The release signature is missing a timestamp.'
}
Write-Host "Verified Authenticode signer $($signer.Subject) ($($signer.Thumbprint))"
Write-Host "Timestamp authority: $($signature.TimeStamperCertificate.Subject)"
