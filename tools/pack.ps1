<#
.SYNOPSIS
    打包 IslandX 为单文件、免安装运行时的可执行文件。

.DESCRIPTION
    产物是**一个 exe**，目标机器不需要装 .NET。

    默认不压缩。这不是疏忽 —— 压缩把体积从 189MB 降到 78MB，
    代价是**内存从 182MB 涨到 341MB**：压缩的单文件启动时要把程序集解压到内存并常驻，
    不压缩的则能直接内存映射、按需分页。对一个开机就挂着的常驻小工具来说，
    天天多占 160MB 换一次性省下的 110MB 下载量，不划算。

    要小体积就加 -Compress。

.PARAMETER Compress
    压缩单文件。体积 189MB → 78MB，常驻内存 182MB → 341MB。

.PARAMETER Output
    输出目录，默认 dist（位于仓库根目录下）。

.PARAMETER Deploy
    部署打包产物到目标路径，覆盖前自动备份旧版，并在校验 SHA-256 后自动清理超出 -MaxBackups 上限的旧备份。
    目标路径优先级：-DeployPath > $env:ISLANDX_DEPLOY_DIR\IslandX.exe > <repo>\out\IslandX.exe。

.PARAMETER DeployPath
    部署目标路径（可传入完整 .exe 路径或目录）。未指定时依次回退至 $env:ISLANDX_DEPLOY_DIR 与仓库下的 out\IslandX.exe。

.PARAMETER DotnetExe
    可选：显式指定 dotnet.exe 路径（或所在目录）。未指定时依次检查 $env:DOTNET、$env:DOTNET_ROOT 与 PATH。

.PARAMETER MaxBackups
    部署目录最多保留的历史备份数（含 .backup-* / .bak* / .orig*），默认 3。

.PARAMETER PruneBackupsOnly
    仅按 -MaxBackups 清理部署目标同目录下的旧备份，不编译、不终止运行中的进程、不覆盖目标 exe。

.EXAMPLE
    .\tools\pack.ps1
    .\tools\pack.ps1 -Compress
    .\tools\pack.ps1 -Deploy
    .\tools\pack.ps1 -Deploy -DeployPath .\out\IslandX.exe
    .\tools\pack.ps1 -PruneBackupsOnly
#>
[CmdletBinding()]
param(
    [switch]$Compress,
    [string]$Output = 'dist',
    [switch]$Deploy,
    [string]$DeployPath = '',
    [string]$DotnetExe = '',
    [ValidateRange(0, 100)]
    [int]$MaxBackups = 3,
    [switch]$PruneBackupsOnly
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

function Resolve-DeployPath {
    param(
        [string]$ExplicitPath,
        [string]$RepoRoot
    )

    if (-not [string]::IsNullOrWhiteSpace($ExplicitPath)) {
        $trimmed = $ExplicitPath.Trim()
        if ((Test-Path -LiteralPath $trimmed -PathType Container) -or $trimmed.EndsWith('\') -or $trimmed.EndsWith('/')) {
            return Join-Path $trimmed 'IslandX.exe'
        }
        return $trimmed
    }

    if (-not [string]::IsNullOrWhiteSpace($env:ISLANDX_DEPLOY_DIR)) {
        $envDir = $env:ISLANDX_DEPLOY_DIR.Trim()
        if ($envDir.EndsWith('.exe', [StringComparison]::OrdinalIgnoreCase)) {
            return $envDir
        }
        return Join-Path $envDir 'IslandX.exe'
    }

    return Join-Path $RepoRoot 'out\IslandX.exe'
}

function Get-DeployBackupSortKey {
    param(
        [Parameter(Mandatory = $true)]
        [IO.FileInfo]$File,
        [Parameter(Mandatory = $true)]
        [string]$DeployName
    )

    $tsPattern = '^' + [regex]::Escape($DeployName) + '\.backup-(\d{8}-\d{6})(?:-(\d+))?$'
    if ($File.Name -imatch $tsPattern) {
        $dt = [DateTime]::MinValue
        if ([DateTime]::TryParseExact(
                $Matches[1],
                'yyyyMMdd-HHmmss',
                [Globalization.CultureInfo]::InvariantCulture,
                [Globalization.DateTimeStyles]::AssumeLocal,
                [ref]$dt)) {
            if ($Matches[2]) {
                $dt = $dt.AddTicks([long]$Matches[2])
            }
            return $dt
        }
    }

    return $File.LastWriteTime
}

function Invoke-PruneDeployBackups {
    param(
        [Parameter(Mandatory = $true)]
        [string]$TargetPath,
        [Parameter(Mandatory = $true)]
        [int]$Limit
    )

    $fullTarget = [IO.Path]::GetFullPath($TargetPath)
    $deployDir = Split-Path -Parent $fullTarget
    $deployName = Split-Path -Leaf $fullTarget

    if ([string]::IsNullOrWhiteSpace($deployDir) -or -not (Test-Path -LiteralPath $deployDir -PathType Container)) {
        return [pscustomobject]@{
            Remaining = 0
            Removed   = @()
        }
    }

    $pattern = '^' + [regex]::Escape($deployName) + '\.(?:backup-[^\\/:*?"<>|]+|bak(?:-.*)?|orig(?:-.*)?)$'
    $backups = @(
        Get-ChildItem -LiteralPath $deployDir -File |
            Where-Object { $_.Name -imatch $pattern } |
            Sort-Object -Property @(
                @{ Expression = { Get-DeployBackupSortKey -File $_ -DeployName $deployName }; Descending = $true },
                @{ Expression = { $_.LastWriteTimeUtc }; Descending = $true },
                @{ Expression = { $_.Name }; Descending = $true }
            )
    )

    $toRemove = if ($backups.Count -gt $Limit) {
        @($backups | Select-Object -Skip $Limit)
    } else {
        @()
    }

    $removed = New-Object 'System.Collections.Generic.List[string]'
    foreach ($old in $toRemove) {
        Remove-Item -LiteralPath $old.FullName -Force -ErrorAction Stop
        $removed.Add($old.Name)
        Write-Host ("  清理旧备份 : {0} ({1:F1} MB)" -f $old.Name, ($old.Length / 1MB)) -ForegroundColor DarkGray
    }

    $remaining = $backups.Count - $removed.Count
    return [pscustomobject]@{
        Remaining = $remaining
        Removed   = $removed.ToArray()
    }
}

$resolvedDeployPath = Resolve-DeployPath -ExplicitPath $DeployPath -RepoRoot $root

if ($PruneBackupsOnly) {
    $result = Invoke-PruneDeployBackups -TargetPath $resolvedDeployPath -Limit $MaxBackups
    Write-Host ("备份清理完成：保留 {0}/{1} 个，已删除 {2} 个。" -f $result.Remaining, $MaxBackups, $result.Removed.Count) -ForegroundColor Green
    return
}

$project = Join-Path $root 'src\IslandX.App\IslandX.App.csproj'

if (-not (Test-Path $project)) { throw "找不到项目：$project" }

function Resolve-DotnetExe {
    param([string]$ExplicitDotnet)

    $candidates = New-Object System.Collections.Generic.List[string]
    if (-not [string]::IsNullOrWhiteSpace($ExplicitDotnet)) {
        $p = $ExplicitDotnet.Trim()
        $candidates.Add($(if (Test-Path -LiteralPath $p -PathType Container) { Join-Path $p 'dotnet.exe' } else { $p }))
    }
    if (-not [string]::IsNullOrWhiteSpace($env:DOTNET)) {
        $p = $env:DOTNET.Trim()
        $candidates.Add($(if (Test-Path -LiteralPath $p -PathType Container) { Join-Path $p 'dotnet.exe' } else { $p }))
    }
    if (-not [string]::IsNullOrWhiteSpace($env:DOTNET_ROOT)) {
        $candidates.Add((Join-Path $env:DOTNET_ROOT 'dotnet.exe'))
    }
    $cmd = Get-Command dotnet -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($cmd -and -not [string]::IsNullOrWhiteSpace($cmd.Source)) {
        $candidates.Add($cmd.Source)
    }

    $seen = @{}
    foreach ($candidate in $candidates) {
        if ([string]::IsNullOrWhiteSpace($candidate)) { continue }
        $full = [IO.Path]::GetFullPath($candidate)
        if ($seen.ContainsKey($full)) { continue }
        $seen[$full] = $true
        if (-not (Test-Path $full -PathType Leaf)) { continue }

        $sdks = & $full --list-sdks 2>$null
        if ($LASTEXITCODE -eq 0 -and @($sdks | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }).Count -gt 0) {
            return $full
        }
    }

    throw "找不到带可用 SDK 的 dotnet.exe（已检查 -DotnetExe、DOTNET、DOTNET_ROOT 与 PATH）。"
}

$dotnetExe = Resolve-DotnetExe -ExplicitDotnet $DotnetExe
$outDir = if ([IO.Path]::IsPathRooted($Output)) { $Output } else { Join-Path $root $Output }

# 运行中的实例会锁住 exe，先停掉
Get-Process -Name IslandX -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500

if (Test-Path $outDir) {
    try {
        Remove-Item $outDir -Recurse -Force -ErrorAction Stop
    } catch {
        throw "无法清理输出目录 $outDir（可能有文件被占用）：$($_.Exception.Message)"
    }
}

$props = @(
    '--self-contained', 'true'
    '-p:PublishSingleFile=true'
    # WPF 的 5 个原生 DLL（wpfgfx / D3DCompiler / PresentationNative / PenImc / vcruntime）
    # 默认会留在 exe 旁边。要真正的单文件必须开这个，代价是首次启动解压到 %TEMP%\.net
    '-p:IncludeNativeLibrariesForSelfExtract=true'
    "-p:EnableCompressionInSingleFile=$($Compress.IsPresent.ToString().ToLower())"
    '-p:DebugType=none'
    # 不做 PublishTrimmed：SDK 直接拒绝（NETSDK1175，WinForms/WPF 不支持剪裁）。
    # 也不做 PublishReadyToRun：实测体积 +17MB、内存 +120MB、启动反而慢 0.2s，三项全输。
)

Write-Host "打包中（$(if ($Compress) { '压缩，小体积' } else { '不压缩，低内存' })，SDK: $dotnetExe）…" -ForegroundColor Cyan

$sw = [Diagnostics.Stopwatch]::StartNew()
& $dotnetExe publish $project -c Release -r win-x64 -o $outDir --nologo @props
if ($LASTEXITCODE -ne 0) { throw "打包失败（退出码 $LASTEXITCODE）" }

$files = @(Get-ChildItem $outDir -Recurse -File)
$exe = $files | Where-Object Name -eq 'IslandX.exe' | Select-Object -First 1
if (-not $exe) { throw "打包成功但输出目录中找不到 IslandX.exe：$outDir" }

Write-Host ''
Write-Host ("完成，用时 {0:F1}s" -f $sw.Elapsed.TotalSeconds) -ForegroundColor Green
Write-Host ("  产物   : {0}" -f $exe.FullName)
Write-Host ("  体积   : {0:F1} MB" -f ($exe.Length / 1MB))
Write-Host ("  文件数 : {0}{1}" -f $files.Count, $(if ($files.Count -eq 1) { '（真·单文件）' } else { '（应为 1，多出来的是没打进去的依赖）' }))

if ($files.Count -ne 1) {
    Write-Warning "输出不止一个文件，检查 IncludeNativeLibrariesForSelfExtract 是否生效："
    $files | Where-Object Name -ne 'IslandX.exe' | ForEach-Object { Write-Host ("    " + $_.Name) }
}

if ($Deploy) {
    $fullDeployPath = [IO.Path]::GetFullPath($resolvedDeployPath)
    $deployDir = Split-Path -Parent $fullDeployPath
    if (-not [string]::IsNullOrWhiteSpace($deployDir) -and -not (Test-Path -LiteralPath $deployDir -PathType Container)) {
        New-Item -ItemType Directory -Path $deployDir -Force | Out-Null
    }

    Get-Process -Name IslandX -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Milliseconds 300

    $backupCreated = $null
    if (-not [string]::Equals($exe.FullName, $fullDeployPath, [StringComparison]::OrdinalIgnoreCase)) {
        if ((Test-Path -LiteralPath $fullDeployPath -PathType Leaf) -and ($MaxBackups -gt 0)) {
            $stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
            $backupPath = "$fullDeployPath.backup-$stamp"
            $suffix = 1
            while (Test-Path -LiteralPath $backupPath -PathType Leaf) {
                $backupPath = "$fullDeployPath.backup-$stamp-$suffix"
                $suffix++
            }
            Copy-Item -LiteralPath $fullDeployPath -Destination $backupPath -Force -ErrorAction Stop
            $backupCreated = $backupPath
        }

        Copy-Item -LiteralPath $exe.FullName -Destination $fullDeployPath -Force -ErrorAction Stop
    }

    $srcHash = (Get-FileHash -LiteralPath $exe.FullName -Algorithm SHA256).Hash
    $dstHash = (Get-FileHash -LiteralPath $fullDeployPath -Algorithm SHA256).Hash
    if ($srcHash -ne $dstHash) {
        throw "部署校验失败：SHA-256 不匹配（源=$srcHash，目标=$dstHash）"
    }

    $pruneResult = Invoke-PruneDeployBackups -TargetPath $fullDeployPath -Limit $MaxBackups

    Write-Host ''
    Write-Host '部署完成：' -ForegroundColor Green
    Write-Host ("  目标   : {0}" -f $fullDeployPath)
    Write-Host ("  SHA256 : {0}" -f $dstHash)
    if ($backupCreated) {
        Write-Host ("  新备份 : {0}" -f $backupCreated)
    } elseif ($MaxBackups -eq 0) {
        Write-Host '  新备份 : 已跳过（MaxBackups=0）'
    } else {
        Write-Host '  新备份 : 无（目标原文件不存在或与源同路径）'
    }
    Write-Host ("  备份数 : {0}/{1}" -f $pruneResult.Remaining, $MaxBackups)
}
