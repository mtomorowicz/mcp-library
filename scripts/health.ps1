# Asks the MCP server's open health endpoint; prints the JSON and fails when any dependency is down.
param([Parameter(Position = 0)][string]$ServerHost)
. (Join-Path $PSScriptRoot 'lib\common.ps1')
if (-not $ServerHost) { $ServerHost = Get-LocalHost }
Invoke-RestMethod -Uri "http://${ServerHost}:8321/healthz" | ConvertTo-Json -Depth 5
