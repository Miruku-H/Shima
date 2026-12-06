[CmdletBinding()]
param(
    [string]$ProjectName = 'shima',
    [string]$Branch = 'main',
    [string]$SiteDir = '',
    [switch]$DryRun
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($SiteDir)) {
    $SiteDir = Join-Path $repoRoot 'site'
}
$SiteDir = [IO.Path]::GetFullPath($SiteDir)

if (-not (Test-Path -LiteralPath $SiteDir -PathType Container)) {
    throw "Site directory not found: $SiteDir"
}

$indexPath = Join-Path $SiteDir 'index.html'
$manifestPath = Join-Path $SiteDir 'update.json'
if (-not (Test-Path -LiteralPath $indexPath -PathType Leaf)) {
    throw "Missing index.html in $SiteDir"
}
if (-not (Test-Path -LiteralPath $manifestPath -PathType Leaf)) {
    throw "Missing update.json in $SiteDir (generate/update site/update.json before deploying)"
}

$manifest = [IO.File]::ReadAllText($manifestPath, [Text.UTF8Encoding]::new($false)) | ConvertFrom-Json
if ([string]::IsNullOrWhiteSpace($manifest.version) -or [string]::IsNullOrWhiteSpace($manifest.exeSha256)) {
    throw "Invalid site/update.json: missing version or exeSha256"
}

Write-Host "[deploy-site] site=$SiteDir project=$ProjectName branch=$Branch version=$($manifest.version) tag=$($manifest.tag)"

$wrangler = Get-Command wrangler -ErrorAction SilentlyContinue
if (-not $wrangler) {
    throw "wrangler CLI not found on PATH. Install via: npm install -g wrangler"
}

if ($DryRun) {
    Write-Host "[deploy-site] DryRun OK: would run: wrangler pages deploy `"$SiteDir`" --project-name=$ProjectName --branch=$Branch"
    exit 0
}

& $wrangler.Source pages deploy $SiteDir --project-name=$ProjectName --branch=$Branch --commit-dirty=true
if ($LASTEXITCODE -ne 0) {
    throw "wrangler pages deploy failed (exit $LASTEXITCODE)"
}
