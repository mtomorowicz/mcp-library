# Builds the two application images; -WithConvert also rebuilds the conversion base image (pandoc, marker, pdftotext; about 1.7 GB, needed once per tool bump).
param([switch]$WithConvert)
. (Join-Path $PSScriptRoot 'lib\common.ps1')
Assert-EnvFile

$convertImage = 'mcp-library/convert:local'
& docker image inspect $convertImage *> $null
$exists = $LASTEXITCODE -eq 0
if ($WithConvert -or -not $exists) {
    if (-not $exists) { Write-Output "the conversion base image $convertImage does not exist yet; building it (once, about 1.7 GB)" }
    & docker build -f (Join-Path $RepoRoot 'tools\convert.Dockerfile') -t $convertImage (Join-Path $RepoRoot 'tools')
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

Invoke-Compose build library-mcp
Invoke-Compose --profile ingest build library-ingest
