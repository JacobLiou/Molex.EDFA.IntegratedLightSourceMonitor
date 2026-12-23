#requires -Version 5.1
<#
.SYNOPSIS
    LightSourceMonitor 自包含（Self-Contained）发布打包脚本：目标机无需安装 .NET 8 运行时。

.DESCRIPTION
    产物（默认输出到仓库根 dist\，不入库）：
      - dist\LightSourceMonitor\                                              可直接运行的完整程序目录
      - dist\LightSourceMonitor_v<版本>_<yyyyMMdd-HHmm>_win-x86_self-contained.zip   离线部署包（zip 内顶层即 LightSourceMonitor\）
      - 同名 .sha256 校验文件（sha256sum -c 兼容格式）

    发布参数：Release / win-x86 / --self-contained true（与 32 位原生依赖 libusbK.dll 匹配；
    UDL2_Server.dll 由公司 UDL 安装包部署于每台工控机固定目录 C:\Public-T\Software\UDL，不随包分发）。
    - DebugType=embedded：PDB 嵌入程序集，异常堆栈保留行号，包内不携带 .pdb 文件。
    - monitor.db 不随包分发：首次启动自动创建并迁移（开发库不得泄漏到现场）。
    - 包内附带《部署说明.md》（模板：scripts\部署说明模板.md）与《构建信息.txt》（构建元数据）。

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File scripts\publish.ps1

.EXAMPLE
    # 只产出可运行目录，不生成 zip
    powershell -ExecutionPolicy Bypass -File scripts\publish.ps1 -NoZip

.EXAMPLE
    # 同时清掉 dist\ 下旧的程序目录与历史 zip
    powershell -ExecutionPolicy Bypass -File scripts\publish.ps1 -CleanAll
#>
[CmdletBinding()]
param(
    [ValidateSet('Release', 'Debug')]
    [string]$Configuration = 'Release',

    [string]$Version = '1.1.0',
    [string]$Commit = '',

    # 发布输出根目录（默认 <仓库根>\dist）
    [string]$OutputRoot = '',

    # 只产出可运行目录，不生成 zip / sha256
    [switch]$NoZip,

    # 同时清理 dist\ 下旧的 zip 与校验文件（默认仅重建程序目录）
    [switch]$CleanAll
)

$ErrorActionPreference = 'Stop'

# ── 路径定位 ───────────────────────────────────────────────────────────────
$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$Project  = Join-Path $RepoRoot 'src\LightSourceMonitor\LightSourceMonitor.csproj'
$Template = Join-Path $PSScriptRoot '部署说明模板.md'
if ($OutputRoot -eq '') { $OutputRoot = Join-Path $RepoRoot 'dist' }
$AppDir = Join-Path $OutputRoot 'LightSourceMonitor'   # zip 内顶层目录名

function Write-Step([string]$Message) { Write-Host "==> $Message" -ForegroundColor Cyan }
function Write-Done([string]$Message) { Write-Host "    $Message" -ForegroundColor DarkGray }

if (-not (Test-Path $Project))  { throw "未找到项目文件: $Project" }
if (-not (Test-Path $Template)) { throw "未找到部署说明模板: $Template" }

# ── 构建元数据（git 提交 / 是否有未提交改动）──────────────────────────────
function Invoke-Git {
    param([Parameter(Mandatory = $true)][string[]]$GitArgs)
    $prev = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'   # PS5.1 下 EAP=Stop 会把 git 的 stderr 输出升级为异常
    try { $result = & git -C $RepoRoot @GitArgs 2>$null } catch { $result = $null }
    $ErrorActionPreference = $prev
    if ($LASTEXITCODE -ne 0) { return $null }
    return $result
}

$BuildTime = Get-Date
$BuildTimeUtc = $BuildTime.ToUniversalTime().ToString('o')
$Stamp     = $BuildTime.ToString('yyyyMMdd-HHmm')
if (-not $Commit) { $Commit = Invoke-Git @('rev-parse', '--short', 'HEAD') }
if (-not $Commit) { $Commit = 'nogit' }
$InformationalVersion = "$Version+$Commit"
$GitDirty = if (Invoke-Git @('status', '--porcelain')) { '（含未提交改动）' } else { '' }

# ── 清理输出 ───────────────────────────────────────────────────────────────
Write-Step "准备输出目录 $AppDir"
if ($CleanAll) {
    # 只定向清理本脚本产物（程序目录 + 本程序命名的历史 zip/sha256），不清空整个输出根
    Get-ChildItem -Path $OutputRoot -Filter 'LightSourceMonitor*' -ErrorAction SilentlyContinue |
        Remove-Item -Recurse -Force
}
New-Item -ItemType Directory -Path $AppDir -Force | Out-Null

# ── 自包含发布 ─────────────────────────────────────────────────────────────
Write-Step "dotnet publish（$Configuration / win-x86 / self-contained）"
$sw = [System.Diagnostics.Stopwatch]::StartNew()
dotnet publish $Project -c $Configuration -r win-x86 --self-contained true -p:DebugType=embedded -o $AppDir --nologo "-p:Version=$Version" "-p:InformationalVersion=$InformationalVersion" "-p:GitCommit=$Commit" "-p:BuildTimeUtc=$BuildTimeUtc"
if ($LASTEXITCODE -ne 0) { throw "dotnet publish 失败（退出码 $LASTEXITCODE）" }
Write-Done ("发布完成，耗时 {0:N1}s" -f $sw.Elapsed.TotalSeconds)

# ── 包内清理：不该随包分发的内容 ────────────────────────────────────────────
Write-Step '清理包内非分发内容'
Get-ChildItem "$AppDir\*.pdb" -ErrorAction SilentlyContinue |
    Remove-Item -Force   # 调试符号已嵌入程序集（embedded），无需独立 .pdb
Remove-Item "$AppDir\monitor.db", "$AppDir\monitor.db-shm", "$AppDir\monitor.db-wal" -Force -ErrorAction SilentlyContinue
Remove-Item "$AppDir\config\DriverConfig.json" -Force -ErrorAction SilentlyContinue   # 接入向导的机器特定产物
if (Test-Path "$AppDir\logs") { Remove-Item "$AppDir\logs" -Recurse -Force }          # 运行日志 / 诊断报告
if (Test-Path "$AppDir\data") { Remove-Item "$AppDir\data" -Recurse -Force }          # 大数据导出
if (Test-Path "$AppDir\backups") { Remove-Item "$AppDir\backups" -Recurse -Force }    # 本机 SQLite 备份不随包分发
if (Test-Path "$AppDir\support-packages") { Remove-Item "$AppDir\support-packages" -Recurse -Force }

# ── 版本 / 构建信息 / 部署说明 ─────────────────────────────────────────────
$buildInfo = @(
    'LightSourceMonitor 构建信息',
    '========================================',
    "版本      : $Version",
    "构建标识  : $InformationalVersion",
    "Git 提交  : $Commit$GitDirty",
    "构建时间  : $($BuildTime.ToString('yyyy-MM-dd HH:mm:ss'))（UTC: $BuildTimeUtc）",
    "构建配置  : $Configuration",
    "发布方式  : win-x86 自包含（Self-Contained，目标机无需安装 .NET 8 运行时）",
    "打包机器  : $env:COMPUTERNAME",
    "重建命令  : powershell -ExecutionPolicy Bypass -File scripts\ci.ps1 -Version $Version -Commit $Commit"
)
$Utf8Bom = New-Object System.Text.UTF8Encoding($true)
[System.IO.File]::WriteAllText((Join-Path $AppDir '构建信息.txt'), ($buildInfo -join [Environment]::NewLine), $Utf8Bom)

# 部署说明以 UTF-8 BOM 写出，兼容工控机旧版记事本
$deployDoc = [System.IO.File]::ReadAllText($Template, [System.Text.Encoding]::UTF8)
[System.IO.File]::WriteAllText((Join-Path $AppDir '部署说明.md'), $deployDoc, $Utf8Bom)

# ── 产物校验（缺一即失败）──────────────────────────────────────────────────
Write-Step '校验产物完整性'
$required = @(
    'LightSourceMonitor.exe', 'LightSourceMonitor.dll',
    'LightSourceMonitor.Watchdog.exe', 'LightSourceMonitor.Watchdog.deps.json', 'LightSourceMonitor.Watchdog.runtimeconfig.json',
    'hostfxr.dll', 'coreclr.dll', 'clrjit.dll',           # 自包含运行时标记
    'libusbK.dll',                                            # 32 位原生依赖（UDL2_Server.dll 由公司 UDL 安装包提供，不随包分发）
    'appsettings.json', 'appsettings.real.json',
    'config\UDL_WM.xml', 'config\AcquisitionConfig.json', 'config\EmailConfig.json', 'config\TmsConfig.json',
    '构建信息.txt', '部署说明.md'
)
$missing = @($required | Where-Object { -not (Test-Path (Join-Path $AppDir $_)) })
if ($missing.Count -gt 0) { throw "包内缺失必需文件: $($missing -join ', ')" }

function Get-PEMachine([string]$Path) {
    $fs = [System.IO.File]::OpenRead($Path)
    try {
        $br = New-Object System.IO.BinaryReader($fs)
        $null = $fs.Seek(0x3C, 'Begin'); $peOffset = $br.ReadInt32()
        $null = $fs.Seek($peOffset + 4, 'Begin'); return $br.ReadUInt16()
    }
    finally { $fs.Dispose() }
}
foreach ($exe in @('LightSourceMonitor.exe', 'LightSourceMonitor.Watchdog.exe')) {
    $machine = Get-PEMachine (Join-Path $AppDir $exe)
    if ($machine -ne 0x14C) { throw ("{0} 不是 32 位程序（PE machine = 0x{1:X}，应为 0x14C）" -f $exe, $machine) }
}

if (Test-Path "$AppDir\monitor.db") { throw 'monitor.db 仍存在于发布目录' }
if (Test-Path "$AppDir\logs")       { throw 'logs\ 仍存在于发布目录' }
if (Test-Path "$AppDir\backups")    { throw 'backups\ 仍存在于发布目录' }
if (Test-Path "$AppDir\support-packages") { throw 'support-packages\ 仍存在于发布目录' }
$leftoverPdb = @(Get-ChildItem "$AppDir\*.pdb" -ErrorAction SilentlyContinue)
if ($leftoverPdb.Count -gt 0) { throw "包内残留 .pdb: $($leftoverPdb.Name -join ', ')" }
Write-Done '必需文件 / 32 位 / 自包含运行时 / 无残留 均通过'

# ── 压缩与校验和 ───────────────────────────────────────────────────────────
$fileCount = @(Get-ChildItem $AppDir -Recurse -File).Count
$sizeMB = [math]::Round(((Get-ChildItem $AppDir -Recurse -File | Measure-Object Length -Sum).Sum) / 1MB, 1)

if (-not $NoZip) {
    $zipName = "LightSourceMonitor_v$($Version)_$($Stamp)_win-x86_self-contained.zip"
    $zipPath = Join-Path $OutputRoot $zipName
    Write-Step "压缩 $zipName"
    $sw.Restart()
    if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
    Compress-Archive -Path $AppDir -DestinationPath $zipPath -CompressionLevel Optimal

    $sha256 = (Get-FileHash $zipPath -Algorithm SHA256).Hash
    # sha256sum -c 兼容格式：两个空格 + LF 行尾（Set-Content 会写 CRLF 导致校验失败）
    [System.IO.File]::WriteAllText("$zipPath.sha256", "$sha256  $zipName`n", [System.Text.Encoding]::Ascii)
    $zipMB = [math]::Round((Get-Item $zipPath).Length / 1MB, 1)
    Write-Done ("zip {0} MB，SHA256 = {1}（耗时 {2:N1}s），校验文件 {3}" -f $zipMB, $sha256, $sw.Elapsed.TotalSeconds, "$zipName.sha256")
}

# ── 汇总 ──────────────────────────────────────────────────────────────────
Write-Host ''
Write-Host '==== 打包完成 ====' -ForegroundColor Green
Write-Host ("程序目录 : {0}（{1} 个文件，{2} MB）" -f $AppDir, $fileCount, $sizeMB)
if (-not $NoZip) { Write-Host ("部署包   : {0}" -f (Join-Path $OutputRoot $zipName)) }
Write-Host '部署前自检（可选）: dist\LightSourceMonitor\LightSourceMonitor.exe --diag'
