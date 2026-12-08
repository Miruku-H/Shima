[CmdletBinding()]
param(
    [string]$ProjectName = 'shima',
    [string]$Branch = 'main',
    [string]$SiteDir = '',
    [switch]$DryRun,
    [switch]$SkipVerify,
    [string]$VerifyUrl = 'https://shima.miruku.tech/update.json'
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
$localVersion = if ($manifest.PSObject.Properties['version'] -and $manifest.version) { ([string]$manifest.version).Trim() } else { '' }
$localTag = if ($manifest.PSObject.Properties['tag'] -and $manifest.tag) { ([string]$manifest.tag).Trim() } else { '' }
$localSha = if ($manifest.PSObject.Properties['exeSha256'] -and $manifest.exeSha256) { ([string]$manifest.exeSha256).Trim().ToLowerInvariant() } else { '' }
$localSize = if ($manifest.PSObject.Properties['exeSize'] -and $null -ne $manifest.exeSize) { [int64]$manifest.exeSize } else { 0L }

if ([string]::IsNullOrWhiteSpace($localVersion) -or [string]::IsNullOrWhiteSpace($localTag) -or $localSha -notmatch '^[0-9a-f]{64}$' -or $localSize -le 0) {
    throw "Invalid site/update.json: missing or invalid version, tag, exeSha256, or exeSize"
}

Write-Host "[deploy-site] site=$SiteDir project=$ProjectName branch=$Branch version=$localVersion tag=$localTag"

$wrangler = Get-Command wrangler -ErrorAction SilentlyContinue
if (-not $wrangler) {
    throw "wrangler CLI not found on PATH. Install via: npm install -g wrangler"
}

if ($DryRun) {
    Write-Host "[deploy-site] DryRun OK: would run: wrangler pages deploy `"$SiteDir`" --project-name=$ProjectName --branch=$Branch"
    if (-not $SkipVerify) {
        Write-Host "[deploy-site] DryRun OK: would verify $VerifyUrl against local site/update.json (version=$localVersion tag=$localTag exeSize=$localSize exeSha256=$localSha)"
    }
    exit 0
}

& $wrangler.Source pages deploy $SiteDir --project-name=$ProjectName --branch=$Branch --commit-dirty=true
if ($LASTEXITCODE -ne 0) {
    throw "wrangler pages deploy failed (exit $LASTEXITCODE)"
}

if ($SkipVerify) {
    Write-Host "[deploy-site] SkipVerify set; skipping remote readback verification."
    exit 0
}

# Ensure TLS 1.2+ on Windows PowerShell 5.1 before querying HTTPS edge endpoint
try {
    [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
} catch { }

$maxRetries = 4
$retryDelaySec = 3
$lastError = ''
$verified = $false

for ($attempt = 0; $attempt -le $maxRetries; $attempt++) {
    if ($attempt -gt 0) {
        Write-Host "[deploy-site] Waiting ${retryDelaySec}s for edge propagation (retry $attempt/$maxRetries)..."
        Start-Sleep -Seconds $retryDelaySec
    }

    try {
        $remote = Invoke-RestMethod -Uri $VerifyUrl -Headers @{ 'Cache-Control' = 'no-cache'; 'Pragma' = 'no-cache' } -TimeoutSec 15
        if ($null -eq $remote -or $remote -is [string]) {
            $lastError = "unexpected non-JSON response from $VerifyUrl"
            continue
        }

        $remoteVersion = if ($remote.PSObject.Properties['version'] -and $remote.version) { ([string]$remote.version).Trim() } else { '' }
        $remoteTag = if ($remote.PSObject.Properties['tag'] -and $remote.tag) { ([string]$remote.tag).Trim() } else { '' }
        $remoteSha = if ($remote.PSObject.Properties['exeSha256'] -and $remote.exeSha256) { ([string]$remote.exeSha256).Trim().ToLowerInvariant() } else { '' }
        $remoteSize = if ($remote.PSObject.Properties['exeSize'] -and $null -ne $remote.exeSize) { [int64]$remote.exeSize } else { 0L }

        if ($remoteVersion -ceq $localVersion -and
            $remoteTag -ceq $localTag -and
            $remoteSha -ceq $localSha -and
            $remoteSize -eq $localSize) {
            $verified = $true
            break
        }

        $lastError = "mismatch (expected version=$localVersion tag=$localTag exeSha256=$localSha exeSize=$localSize; got version=$remoteVersion tag=$remoteTag exeSha256=$remoteSha exeSize=$remoteSize)"
    }
    catch {
        $lastError = $_.Exception.Message
    }
}

if (-not $verified) {
    throw "[deploy-site] Remote update.json verification failed at ${VerifyUrl}: $lastError"
}

Write-Host "[deploy-site] Verified remote update.json OK: version=$localVersion tag=$localTag exeSize=$localSize exeSha256=$localSha"
