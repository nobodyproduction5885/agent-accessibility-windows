[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    dotnet run --project .\src\AgentAccess.Mcp.SelfTest\AgentAccess.Mcp.SelfTest.csproj -c Release --no-build
    if ($LASTEXITCODE -ne 0) { throw 'MCP adapter self-tests failed.' }
} finally {
    Remove-Item Env:AGENTACCESS_MCP_PIPE_NAME -ErrorAction SilentlyContinue
    Remove-Item Env:AGENTACCESS_MCP_CLIENT_ID -ErrorAction SilentlyContinue
    Remove-Item Env:AGENTACCESS_MCP_CLIENT_SECRET -ErrorAction SilentlyContinue
    Remove-Item Env:AGENTACCESS_MCP_ENABLE_ACTIONS -ErrorAction SilentlyContinue
    Remove-Item Env:AGENTACCESS_MCP_REQUEST_TIMEOUT_SECONDS -ErrorAction SilentlyContinue
    Pop-Location
}
