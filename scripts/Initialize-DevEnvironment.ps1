#Requires -Version 7.0
<#
.SYNOPSIS
    NexPOS - 开发环境初始化脚本（可重复执行）。
.DESCRIPTION
    配置三个 Windows 用户级环境变量（并同步到当前进程），以及创建独立的开发数据目录。
    行为准则：
      - 仅支持 PowerShell 7（pwsh >= 7.0）。
      - 可重复执行（幂等），不会删除已有数据。
      - 仅在变量未设置时写入；若已设置为不同值，默认跳过，需显式 -Force 才覆盖。
      - 仅创建缺失的目录，不修改、不删除已有目录内任何内容。
.PARAMETER Force
    显式允许用本脚本中的预期值覆盖已存在的、值不同的用户级环境变量。
    不使用该参数时，任何与预期不符的已存在设置都会被保留并报告，且脚本以非零退出码结束。
.EXAMPLE
    pwsh -ExecutionPolicy Bypass -File .\scripts\Initialize-DevEnvironment.ps1
.EXAMPLE
    pwsh -ExecutionPolicy Bypass -File .\scripts\Initialize-DevEnvironment.ps1 -Force
#>
[CmdletBinding()]
param(
    [switch]$Force
)

$ErrorActionPreference = 'Stop'

# ---- 预期配置（本项目固定路径） ----
$Expected = [ordered]@{
    'WANXIANG_PROJECT_ROOT' = 'D:\20_Projects\wanxiang-pos\nexpos'
    'WANXIANG_LEGACY_ROOT'  = 'D:\20_Projects\wanxiang-pos\money-pos'
    'WANXIANG_DATA_ROOT'    = 'D:\30_Data\WanxiangPOS-Dev'
}

# ---- 数据子目录 ----
$DataSubDirs = @('dev', 'test', 'migration', 'backup', 'logs')

function Write-Step {
    param([string]$Status, [string]$Message)
    $color = switch ($Status) {
        'SET'    { 'Green' }
        'OK'     { 'DarkGreen' }
        'SYNC'   { 'Cyan' }
        'SKIP'   { 'Yellow' }
        'FORCE'  { 'Yellow' }
        'CREATE' { 'Green' }
        default  { 'Gray' }
    }
    Write-Host ("[{0,-6}] {1}" -f $Status, $Message) -ForegroundColor $color
}

Write-Host '=== NexPOS 开发环境初始化 ==='
Write-Host ("PowerShell: {0} ({1})" -f $PSVersionTable.PSVersion, $PSVersionTable.PSEdition)
Write-Host ("Force 覆盖模式: {0}" -f [bool]$Force)
Write-Host ''

$hasMismatch = $false

# ---- 1. 用户级环境变量（持久化 + 同步当前进程） ----
Write-Host '--- 用户级环境变量 ---'
foreach ($name in $Expected.Keys) {
    $target = $Expected[$name]
    $currentUser = [Environment]::GetEnvironmentVariable($name, 'User')

    if ([string]::IsNullOrWhiteSpace($currentUser)) {
        [Environment]::SetEnvironmentVariable($name, $target, 'User')
        [Environment]::SetEnvironmentVariable($name, $target, 'Process')
        Write-Step 'SET' "$name = $target（已持久化到 User 并同步到当前进程）"
    }
    elseif ($currentUser -ieq $target) {
        Write-Step 'OK' "$name 已持久化为 $currentUser"
        $currentProc = [Environment]::GetEnvironmentVariable($name, 'Process')
        if ($currentProc -ine $target) {
            [Environment]::SetEnvironmentVariable($name, $target, 'Process')
            Write-Step 'SYNC' "$name 已同步到当前进程"
        }
    }
    elseif ($Force) {
        [Environment]::SetEnvironmentVariable($name, $target, 'User')
        [Environment]::SetEnvironmentVariable($name, $target, 'Process')
        Write-Step 'FORCE' "$name 由 '$currentUser' 覆盖为 '$target'（User 与当前进程）"
    }
    else {
        $hasMismatch = $true
        Write-Step 'SKIP' "$name 当前为 '$currentUser'，与预期 '$target' 不同；未覆盖（如需覆盖请加 -Force）"
    }
}
Write-Host ''

# ---- 2. 数据目录（仅创建，不删除） ----
Write-Host '--- 数据目录 ---'
$dataRoot = $Expected['WANXIANG_DATA_ROOT']
$allDirs = @($dataRoot) + @($DataSubDirs | ForEach-Object { Join-Path $dataRoot $_ })

foreach ($dir in $allDirs) {
    if (Test-Path -LiteralPath $dir -PathType Container) {
        Write-Step 'OK' "目录已存在: $dir"
    }
    else {
        New-Item -ItemType Directory -Path $dir -Force | Out-Null
        Write-Step 'CREATE' "已创建目录: $dir"
    }
}
Write-Host ''

if ($hasMismatch) {
    Write-Host '=== 初始化未完全收口 ===' -ForegroundColor Yellow
    Write-Host '存在与预期不一致的用户级环境变量且未使用 -Force 覆盖，脚本返回退出码 1。' -ForegroundColor Yellow
    exit 1
}

Write-Host '=== 初始化完成 ==='
Write-Host '说明：三个用户级环境变量已持久化到 Windows 注册表 (HKCU:\Environment)，并同步至当前进程；新启动的终端将自动继承。'
Write-Host '可运行 pwsh -ExecutionPolicy Bypass -File .\scripts\Test-DevEnvironment.ps1 验证环境。'
exit 0
