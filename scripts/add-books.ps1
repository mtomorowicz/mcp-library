# Adds books to the shelf: copies the given files or folders into <data root>/raw, then convert, index, generate-index, status.
#   scripts/add-books.ps1 [-DryRun] [file-or-folder ...]
# With no paths it processes what is already in raw/. -DryRun only reports what convert would do.
param([switch]$DryRun, [Parameter(Position = 0, ValueFromRemainingArguments)][string[]]$Paths = @())
. (Join-Path $PSScriptRoot 'lib\common.ps1')
Assert-EnvFile

$dataRoot = Get-EnvValue 'LIBRARY_DATA_ROOT' '/data/library'
if ($Paths.Count -gt 0) {
    $raw = Join-Path $dataRoot 'raw'
    New-Item -ItemType Directory -Force $raw | Out-Null
    foreach ($source in $Paths) {
        $files = if (Test-Path $source -PathType Container) { Get-ChildItem $source -File | Where-Object { $_.Extension -in '.epub', '.pdf' } } else { Get-Item $source }
        foreach ($file in $files) {
            $target = Join-Path $raw $file.Name
            if (-not (Test-Path $target)) { Copy-Item $file.FullName $target }
        }
    }
}

if ($DryRun) {
    Invoke-ComposeRun --profile ingest run --rm library-ingest convert --dry-run
    exit 0
}

Invoke-ComposeRun --profile ingest run --rm library-ingest convert
Invoke-ComposeRun --profile ingest run --rm library-ingest index
if (Get-EnvValue 'LITELLM_URL') {
    Invoke-ComposeRun --profile ingest run --rm library-ingest generate-index
} else {
    Write-Output 'LITELLM_URL is not set in deploy/.env; skipping generate-index (summaries and tags)'
}
Invoke-ComposeRun --profile ingest run --rm library-ingest status
