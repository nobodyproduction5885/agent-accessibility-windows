[CmdletBinding()]
param(
    [switch] $AsEnvironmentAssignment
)

$bytes = [byte[]]::new(48)
[Security.Cryptography.RandomNumberGenerator]::Fill($bytes)
$token = [Convert]::ToBase64String($bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_')

if ($AsEnvironmentAssignment) {
    Write-Output "`$env:AGENTACCESS_API_TOKEN = '$token'"
} else {
    Write-Output $token
}
