# The compose stack: scripts/stack.ps1 up|down|restart|status|logs [service ...]
param([Parameter(Position = 0)][string]$Action, [Parameter(Position = 1, ValueFromRemainingArguments)][string[]]$Services = @())
. (Join-Path $PSScriptRoot 'lib\common.ps1')
Assert-EnvFile

switch ($Action) {
    'up'      { Invoke-Compose up -d --wait @Services }
    'down'    { Invoke-Compose down @Services }
    'restart' { Invoke-Compose restart @Services }
    'status'  { Invoke-Compose ps @Services; Write-Output ''; & (Join-Path $PSScriptRoot 'health.ps1') }
    'logs'    { Invoke-Compose logs -f --tail 200 @Services }
    default {
        Write-Output 'usage: scripts/stack.ps1 up|down|restart|status|logs [service ...]'
        Write-Output '  overrides come from COMPOSE_OVERRIDES in deploy/.env'
        exit 2
    }
}
