[CmdletBinding()]
param(
	[string] $Repository = (Join-Path $PSScriptRoot "../../../discord-api-docs"),
	[string] $Branch = "cap/feature-stack",
	[string] $Upstream = 'upstream/main',
	[string] $PublishedTip,
	[string] $OutputDirectory = (Get-Location).Path
)

$ErrorActionPreference = 'Stop'

function Invoke-DocsGit {
	$result = & git -C $Repository --no-replace-objects @args
	if ($LASTEXITCODE -ne 0) { throw "Git failed: $($args -join ' ')" }
	$result
}

$branchRef = if ($Branch -eq "HEAD") { Invoke-DocsGit symbolic-ref --quiet HEAD } else { "refs/heads/$Branch" }
$tip = Invoke-DocsGit rev-parse --verify "${branchRef}^{commit}"
$base = Invoke-DocsGit merge-base $Upstream $tip
if ($PublishedTip) {
	if ($PublishedTip -notmatch '^(?:[0-9a-f]{40}|[0-9a-f]{64})$') { throw 'PublishedTip must be a full Git commit SHA.' }
	if ($PublishedTip -eq $tip) {
		Write-Host "$branchRef already matches the published tip."
		return
	}
	& git -C $Repository --no-replace-objects merge-base --is-ancestor $PublishedTip $tip
	if ($LASTEXITCODE -eq 0) { $base = $PublishedTip }
	elseif ($LASTEXITCODE -eq 1) {
		Write-Warning 'The published tip is not on this branch. Existing tracker links keep their original SHAs; review any new matches before relinking.'
		Invoke-DocsGit range-diff "$base..$PublishedTip" "$base..$tip" | Out-Host
	} else { throw 'The published SHA is not available in this checkout. Omit PublishedTip to export from the upstream merge base.' }
}

Write-Host "Exporting $branchRef at $tip against $base (committed changes only)."
Invoke-DocsGit log --oneline "$base..$tip" | Out-Host
# A branch at the base still needs a ref to let the importer promote it.
$exclude = @()
if ($base -ne $tip) { $exclude = @("^$base") }
$out = Join-Path (Resolve-Path -LiteralPath $OutputDirectory).Path "tracker-docs-$tip.bundle"
if (Test-Path -LiteralPath $out) { throw "Bundle already exists: $out" }
$tmp = "$out.$([guid]::NewGuid().ToString('N')).tmp"
try {
	Invoke-DocsGit bundle create $tmp $branchRef @exclude | Out-Host
	$heads = @(Invoke-DocsGit bundle list-heads $tmp)
	if ($heads.Count -ne 1 -or $heads[0] -ne "$tip $branchRef") { throw 'Branch moved during export. Try again.' }
	Move-Item -LiteralPath $tmp -Destination $out
	Write-Output $out
} finally {
	if (Test-Path -LiteralPath $tmp) { Remove-Item -LiteralPath $tmp }
}
