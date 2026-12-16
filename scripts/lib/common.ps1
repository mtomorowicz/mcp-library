# Shared by every script in scripts/: finds the repository, reads deploy/.env and builds the compose command line.
# COMPOSE_OVERRIDES in deploy/.env lists the override files to stack on docker-compose.yml, comma or space separated
# (docker-compose.local.yml on a workstation, docker-compose.metrics-export.yml or docker-compose.observability.yml as needed).
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$script:DeployDir = Join-Path $RepoRoot 'deploy'
$script:EnvFile = Join-Path $DeployDir '.env'

function Assert-EnvFile {
    if (-not (Test-Path $EnvFile)) {
        Write-Error 'deploy/.env is missing: copy deploy/.env.example to deploy/.env and fill it in'
    }
}

# The last KEY=value line of deploy/.env, without quotes, or the default.
function Get-EnvValue([string]$Key, [string]$Default = '') {
    if (-not (Test-Path $EnvFile)) { return $Default }
    $line = Get-Content $EnvFile | Where-Object { $_ -match "^$([regex]::Escape($Key))=" } | Select-Object -Last 1
    if (-not $line) { return $Default }
    $value = $line.Substring($Key.Length + 1).Trim().Trim('"')
    if ($value) { $value } else { $Default }
}

function Invoke-Compose {
    $files = @('-f', (Join-Path $DeployDir 'docker-compose.yml'))
    foreach ($override in ((Get-EnvValue 'COMPOSE_OVERRIDES') -split '[,\s]+' | Where-Object { $_ })) {
        $files += @('-f', (Join-Path $DeployDir $override))
    }
    & docker compose @files @args
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

# compose run for a one-off container; without a terminal on stdin compose must not allocate a TTY.
function Invoke-ComposeRun {
    $run = @($args)
    if ([Console]::IsInputRedirected) {
        $index = [Array]::IndexOf($run, 'run')
        if ($index -ge 0) { $run = $run[0..$index] + @('-T') + $run[($index + 1)..($run.Count - 1)] }
    }
    Invoke-Compose @run
}

# The address a client on this machine uses to reach the stack: BIND_ADDRESS, or loopback when it listens everywhere.
function Get-LocalHost {
    $bind = Get-EnvValue 'BIND_ADDRESS' '127.0.0.1'
    if ($bind -eq '0.0.0.0') { '127.0.0.1' } else { $bind }
}
