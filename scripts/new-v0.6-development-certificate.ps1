[CmdletBinding()]
param(
    [string] $Subject = 'CN=AgentAccess Private Development',
    [string] $FriendlyName = 'AgentAccess Private Development Code Signing',
    [ValidateRange(1, 24)]
    [int] $ValidMonths = 6
)

$ErrorActionPreference = 'Stop'
if (-not $IsWindows) {
    throw 'The development code-signing certificate helper requires Windows.'
}
if ($Subject -notmatch '^CN=') {
    throw 'Development certificate subject must begin with CN=.'
}
$certificate = New-SelfSignedCertificate `
    -Type CodeSigningCert `
    -Subject $Subject `
    -FriendlyName $FriendlyName `
    -CertStoreLocation 'Cert:\CurrentUser\My' `
    -HashAlgorithm SHA256 `
    -KeyAlgorithm RSA `
    -KeyLength 3072 `
    -KeyExportPolicy NonExportable `
    -NotAfter (Get-Date).AddMonths($ValidMonths)
if ($null -eq $certificate -or -not $certificate.HasPrivateKey) {
    throw 'Development code-signing certificate creation failed.'
}
Write-Host 'PASS non-exportable current-user development code-signing certificate created'
Write-Output ([ordered]@{
    subject = $certificate.Subject
    thumbprint = $certificate.Thumbprint
    notBefore = $certificate.NotBefore.ToUniversalTime().ToString('O')
    notAfter = $certificate.NotAfter.ToUniversalTime().ToString('O')
    exportablePrivateKey = $false
} | ConvertTo-Json -Depth 4)
