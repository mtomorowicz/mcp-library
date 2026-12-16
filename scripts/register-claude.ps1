# Registers the library in Claude Code with the token from deploy/.env.
#   scripts/register-claude.ps1 [host]          host defaults to BIND_ADDRESS from deploy/.env
#   scripts/register-claude.ps1 -Print [host]   only prints the command
param([switch]$Print, [Parameter(Position = 0)][string]$ServerHost)
. (Join-Path $PSScriptRoot 'lib\common.ps1')
Assert-EnvFile

if (-not $ServerHost) { $ServerHost = Get-LocalHost }
$token = Get-EnvValue 'LIBRARY_TOKEN'
if (-not $token -or $token -eq 'change-me-too') { Write-Error 'LIBRARY_TOKEN in deploy/.env is not set' }

if ($Print) {
    Write-Output "claude mcp add --transport http library http://${ServerHost}:8321/mcp --header `"Authorization: Bearer <LIBRARY_TOKEN from deploy/.env>`""
    exit 0
}
& claude mcp add --transport http library "http://${ServerHost}:8321/mcp" --header "Authorization: Bearer $token"
exit $LASTEXITCODE
