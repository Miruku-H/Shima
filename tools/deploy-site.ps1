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
$sigPath = Join-Path $SiteDir 'update.json.sig'
$signScript = Join-Path $repoRoot 'tools\sign-update.mjs'
if (-not (Test-Path -LiteralPath $indexPath -PathType Leaf)) {
    throw "Missing index.html in $SiteDir"
}
if (-not (Test-Path -LiteralPath $manifestPath -PathType Leaf)) {
    throw "Missing update.json in $SiteDir (generate/update site/update.json before deploying)"
}
if (-not (Test-Path -LiteralPath $sigPath -PathType Leaf)) {
    throw "Missing update.json.sig in $SiteDir (sign update.json via: node tools/sign-update.mjs --sign --in site/update.json --out site/update.json.sig --key <private.pem>)"
}
if (-not (Test-Path -LiteralPath $signScript -PathType Leaf)) {
    throw "Missing signing tool: $signScript"
}

$localManifestBytes = [IO.File]::ReadAllBytes($manifestPath)
$localSigBytes = [IO.File]::ReadAllBytes($sigPath)
if ($localSigBytes.Length -ne 64) {
    throw "Invalid update.json.sig in ${SiteDir}: expected 64 bytes, got $($localSigBytes.Length)"
}

$nodeCmd = Get-Command node -ErrorAction SilentlyContinue
if (-not $nodeCmd) {
    throw "node CLI not found on PATH (required to verify update.json.sig)"
}

& $nodeCmd.Source $signScript --verify --in $manifestPath --sig $sigPath
if ($LASTEXITCODE -ne 0) {
    throw "Pre-deploy Ed25519 signature verification failed for $manifestPath + $sigPath (exit $LASTEXITCODE)"
}

$manifest = [Text.UTF8Encoding]::new($false).GetString($localManifestBytes) | ConvertFrom-Json
$localVersion = if ($manifest.PSObject.Properties['version'] -and $manifest.version) { ([string]$manifest.version).Trim() } else { '' }
$localTag = if ($manifest.PSObject.Properties['tag'] -and $manifest.tag) { ([string]$manifest.tag).Trim() } else { '' }
$localSha = if ($manifest.PSObject.Properties['exeSha256'] -and $manifest.exeSha256) { ([string]$manifest.exeSha256).Trim().ToLowerInvariant() } else { '' }
$localSize = if ($manifest.PSObject.Properties['exeSize'] -and $null -ne $manifest.exeSize) { [int64]$manifest.exeSize } else { 0L }

if ([string]::IsNullOrWhiteSpace($localVersion) -or [string]::IsNullOrWhiteSpace($localTag) -or $localSha -notmatch '^[0-9a-f]{64}$' -or $localSize -le 0) {
    throw "Invalid site/update.json: missing or invalid version, tag, exeSha256, or exeSize"
}

Write-Host "[deploy-site] site=$SiteDir project=$ProjectName branch=$Branch version=$localVersion tag=$localTag sig=64B"

$wrangler = Get-Command wrangler -ErrorAction SilentlyContinue
if (-not $wrangler) {
    throw "wrangler CLI not found on PATH. Install via: npm install -g wrangler"
}

if ($DryRun) {
    Write-Host "[deploy-site] DryRun OK: would run: wrangler pages deploy `"$SiteDir`" --project-name=$ProjectName --branch=$Branch"
    if (-not $SkipVerify) {
        Write-Host "[deploy-site] DryRun OK: would verify $VerifyUrl and $VerifyUrl.sig byte-for-byte + Ed25519 signature against local site/update.json(.sig) (version=$localVersion tag=$localTag exeSize=$localSize exeSha256=$localSha)"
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

Add-Type -AssemblyName System.Net.Http

function Get-RemoteBytesNoCache {
    param(
        [Parameter(Mandatory = $true)][System.Net.Http.HttpClient]$Client,
        [Parameter(Mandatory = $true)][string]$Url
    )
    $req = [System.Net.Http.HttpRequestMessage]::new([System.Net.Http.HttpMethod]::Get, $Url)
    $req.Headers.TryAddWithoutValidation('Cache-Control', 'no-cache') | Out-Null
    $req.Headers.TryAddWithoutValidation('Pragma', 'no-cache') | Out-Null
    $resp = $null
    try {
        $resp = $Client.SendAsync($req).GetAwaiter().GetResult()
        $resp.EnsureSuccessStatusCode() | Out-Null
        return [byte[]]$resp.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult()
    }
    finally {
        if ($null -ne $resp) { $resp.Dispose() }
        $req.Dispose()
    }
}

$verifySigUrl = "$VerifyUrl.sig"
$maxRetries = 4
$retryDelaySec = 3
$lastError = ''
$verified = $false

$httpClient = [System.Net.Http.HttpClient]::new()
$httpClient.Timeout = [TimeSpan]::FromSeconds(15)
try {
    for ($attempt = 0; $attempt -le $maxRetries; $attempt++) {
        if ($attempt -gt 0) {
            Write-Host "[deploy-site] Waiting ${retryDelaySec}s for edge propagation (retry $attempt/$maxRetries)..."
            Start-Sleep -Seconds $retryDelaySec
        }

        try {
            $remoteManifestBytes = Get-RemoteBytesNoCache -Client $httpClient -Url $VerifyUrl
            $remoteSigBytes = Get-RemoteBytesNoCache -Client $httpClient -Url $verifySigUrl

            if ($remoteSigBytes.Length -ne 64) {
                $lastError = "remote signature length mismatch (expected 64, got $($remoteSigBytes.Length))"
                continue
            }

            if (-not [System.Linq.Enumerable]::SequenceEqual([byte[]]$remoteManifestBytes, [byte[]]$localManifestBytes)) {
                $lastError = "remote update.json bytes differ from local $manifestPath (remoteLen=$($remoteManifestBytes.Length), localLen=$($localManifestBytes.Length))"
                continue
            }

            if (-not [System.Linq.Enumerable]::SequenceEqual([byte[]]$remoteSigBytes, [byte[]]$localSigBytes)) {
                $lastError = "remote update.json.sig bytes differ from local $sigPath"
                continue
            }

            $tmpVerifyDir = Join-Path ([IO.Path]::GetTempPath()) ("shima-deploy-verify-" + [Guid]::NewGuid().ToString('N'))
            [IO.Directory]::CreateDirectory($tmpVerifyDir) | Out-Null
            try {
                $tmpRemoteManifest = Join-Path $tmpVerifyDir 'update.json'
                $tmpRemoteSig = Join-Path $tmpVerifyDir 'update.json.sig'
                [IO.File]::WriteAllBytes($tmpRemoteManifest, $remoteManifestBytes)
                [IO.File]::WriteAllBytes($tmpRemoteSig, $remoteSigBytes)
                & $nodeCmd.Source $signScript --verify --in $tmpRemoteManifest --sig $tmpRemoteSig | Out-Null
                if ($LASTEXITCODE -ne 0) {
                    $lastError = "sign-update.mjs --verify failed on remote bytes (exit $LASTEXITCODE)"
                    continue
                }
            }
            finally {
                if (Test-Path -LiteralPath $tmpVerifyDir) {
                    Remove-Item -LiteralPath $tmpVerifyDir -Recurse -Force -ErrorAction SilentlyContinue
                }
            }

            $remote = [Text.UTF8Encoding]::new($false).GetString($remoteManifestBytes) | ConvertFrom-Json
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
}
finally {
    $httpClient.Dispose()
}

if (-not $verified) {
    throw "[deploy-site] Remote update.json / update.json.sig verification failed at ${VerifyUrl}: $lastError"
}

Write-Host "[deploy-site] Verified remote update.json + update.json.sig OK: version=$localVersion tag=$localTag exeSize=$localSize exeSha256=$localSha (Ed25519 verified)"
