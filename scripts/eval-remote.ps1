# Runs the retrieval evaluation from this workstation against a server's stack (its Postgres port must be reachable: PG_BIND_ADDRESS there).
#   scripts/eval-remote.ps1 <server> [eval options]     for example: scripts/eval-remote.ps1 10.0.0.5 --ablations
# Reads PG_PASSWORD and LIBRARY_DATA_ROOT (where eval/queries.json lives) from this machine's deploy/.env.
param([Parameter(Mandatory, Position = 0)][string]$Server, [Parameter(Position = 1, ValueFromRemainingArguments)][string[]]$EvalArguments = @())
. (Join-Path $PSScriptRoot 'lib\common.ps1')
Assert-EnvFile

$env:Library__DataRoot = Get-EnvValue 'LIBRARY_DATA_ROOT' '/data/library'
$env:PG_CONNECTION = "Host=$Server;Port=5433;Database=library;Username=library;Password=$(Get-EnvValue 'PG_PASSWORD')"
$env:Models__EmbedUrl = "http://${Server}:8081"
$env:Models__RerankUrl = "http://${Server}:8082"
$env:Logging__LogLevel__Default = 'Warning'
& dotnet run --project (Join-Path $RepoRoot 'src\Library.Ingest') -c Release -- eval @EvalArguments
exit $LASTEXITCODE
