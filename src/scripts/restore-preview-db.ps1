$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$composeFile = Join-Path $repoRoot "docker-compose.preview.yml"
$backupPath = Join-Path $repoRoot ".local-preview\librarytracking.dump"
$containerBackupPath = "/tmp/librarytracking-preview.dump"
$composeArgs = @("compose", "--project-name", "tracker-design-preview", "--file", $composeFile)

if (-not (Test-Path -LiteralPath $backupPath -PathType Leaf)) {
	throw "Place the PostgreSQL custom-format backup at $backupPath before restoring."
}

& docker @composeArgs stop activity-preview
if ($LASTEXITCODE -ne 0) { throw "Could not stop the preview app before restoring the database." }

& docker @composeArgs up --detach --wait tracker-preview-db tracker-preview-redis
if ($LASTEXITCODE -ne 0) { throw "Could not start the preview database services." }

& docker @composeArgs run --rm tracker-preview-public-reader-provision
if ($LASTEXITCODE -ne 0) { throw "Could not provision the preview database's read-only public account." }

& docker @composeArgs cp $backupPath "tracker-preview-db:$containerBackupPath"
if ($LASTEXITCODE -ne 0) { throw "Could not copy the local database backup into the preview database container." }

& docker @composeArgs exec --no-TTY tracker-preview-db pg_restore --clean --if-exists --no-owner --username tracker --dbname librarytracking $containerBackupPath
if ($LASTEXITCODE -ne 0) { throw "PostgreSQL could not restore the local production-data copy." }

& docker @composeArgs up --detach --wait activity-preview
if ($LASTEXITCODE -ne 0) { throw "The preview app did not become healthy after restoring the local database." }

Write-Host "Restored the local database copy and restarted the preview app. The production database was not changed."
