# One ingest CLI command inside the library-ingest container (pandoc, marker and pdftotext bundled; GPU for marker):
#   scripts/ingest.ps1 convert [--dry-run] [path]   scripts/ingest.ps1 index [--book slug]   scripts/ingest.ps1 status
#   scripts/ingest.ps1 generate-index   scripts/ingest.ps1 search "question"   scripts/ingest.ps1 eval   scripts/ingest.ps1 usage --since 2026-01-01
param([Parameter(Position = 0, ValueFromRemainingArguments)][string[]]$Arguments = @())
. (Join-Path $PSScriptRoot 'lib\common.ps1')
Assert-EnvFile

if ($Arguments.Count -eq 0) {
    Invoke-ComposeRun --profile ingest run --rm library-ingest --help
    exit 2
}
Invoke-ComposeRun --profile ingest run --rm library-ingest @Arguments
