# Shared by every script in scripts/: finds the repository, reads deploy/.env and builds the compose command line.
# COMPOSE_FILE in deploy/.env lists the compose files; Compose resolves them against deploy/, so it runs there.
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$script:DeployDir = Join-Path $RepoRoot 'deploy'
$script:EnvFile = Join-Path $DeployDir '.env'

function Assert-EnvFile {
    if (-not (Test-Path $EnvFile)) {
        Write-Error 'deploy/.env is missing: copy deploy/example.env to deploy/.env and fill it in'
    }
    if (Get-EnvValue 'COMPOSE_OVERRIDES') {
        Write-Error 'deploy/.env still sets COMPOSE_OVERRIDES: list the files in COMPOSE_FILE instead, see deploy/example.env'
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
    Push-Location $DeployDir
    try { & docker compose @args } finally { Pop-Location }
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
