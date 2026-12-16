# Dumps the database now, into <data root>/backups, the same way the nightly backup service does.
. (Join-Path $PSScriptRoot 'lib\common.ps1')
Assert-EnvFile
Invoke-Compose run --rm backup once
