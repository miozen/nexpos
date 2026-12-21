#Requires -Version 7.0
<#
.SYNOPSIS
    NexPOS - 开发环境检查脚本（只读，不修改环境）。
.DESCRIPTION
    检查 Windows、PowerShell 7、.NET SDK、WPF 模板、Git、Git 身份、SSH 443 remote、
    NuGet、环境变量（User 持久化与当前进程继承）、路径、隔离、数据目录可写性，以及可选工具（nvm / Node.js）。
    结果分为：通过 / 失败 / 警告 / 未验证 / 不适用。
    退出码：存在“失败”时为 1，否则为 0；“警告”“未验证”与“不适用”不掩盖也不伪装通过。
.EXAMPLE
    pwsh -ExecutionPolicy Bypass -File .\scripts\Test-DevEnvironment.ps1
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Continue'

$ExpectedEnv = [ordered]@{
    'WANXIANG_PROJECT_ROOT' = 'D:\20_Projects\wanxiang-pos\nexpos'
    'WANXIANG_LEGACY_ROOT'  = 'D:\20_Projects\wanxiang-pos\money-pos'
    'WANXIANG_DATA_ROOT'    = 'D:\30_Data\WanxiangPOS-Dev'
}
$DataSubDirs = @('dev', 'test', 'migration', 'backup', 'logs')

$results = [System.Collections.Generic.List[object]]::new()
function Add-Result {
    param([string]$Name, [string]$Status, [string]$Detail)
    $results.Add([pscustomobject]@{
        '检查项' = $Name
        '状态'   = $Status
        '详情'   = $Detail
    })
}

function Get-CommandVersion {
    param([string]$CommandName, [string[]]$CommandArgs = @())
    try {
        $out = & $CommandName @CommandArgs 2>&1 | Out-String
        if ($LASTEXITCODE -ne 0) { return $null }
        return $out.Trim()
    }
    catch { return $null }
}

Write-Host '=== NexPOS 开发环境检查 ==='
Write-Host '（本脚本只读，不修改任何设置或数据）'
Write-Host ''

# ---- 1. 操作系统 ----
try {
    $os = Get-CimInstance Win32_OperatingSystem -ErrorAction Stop
    if ([System.Environment]::OSVersion.Platform -eq [System.PlatformID]::Win32NT) {
        Add-Result '操作系统' '通过' ("Windows: " + $os.Caption + " (Build " + $os.BuildNumber + ")")
    }
    else {
        Add-Result '操作系统' '失败' '当前平台不是 Windows'
    }
}
catch {
    Add-Result '操作系统' '未验证' ('无法读取操作系统信息: ' + $_.Exception.Message)
}

# ---- 2. PowerShell 7 ----
try {
    $psv = $PSVersionTable.PSVersion
    if ($psv.Major -ge 7 -and $PSVersionTable.PSEdition -eq 'Core') {
        Add-Result 'PowerShell 7' '通过' ("$psv (Edition: $($PSVersionTable.PSEdition))")
    }
    else {
        Add-Result 'PowerShell 7' '失败' ("当前为 $psv ($($PSVersionTable.PSEdition))，项目要求 PowerShell 7 (>= 7.0)")
    }
}
catch {
    Add-Result 'PowerShell 7' '未验证' ('无法读取版本: ' + $_.Exception.Message)
}

# ---- 3. .NET SDK ----
$sdkRaw = Get-CommandVersion -CommandName 'dotnet' -CommandArgs @('--version')
if ($sdkRaw) {
    $sdks = (Get-CommandVersion -CommandName 'dotnet' -CommandArgs @('--list-sdks') 2>&1) -replace "`r?`n", '; '
    $globalJsonPath = Join-Path $PSScriptRoot '..\global.json'
    $expectedSdk = $null
    if (Test-Path -LiteralPath $globalJsonPath) {
        try {
            $gj = Get-Content -LiteralPath $globalJsonPath -Raw -Encoding UTF8 | ConvertFrom-Json
            $expectedSdk = $gj.sdk.version
        }
        catch {}
    }
    if ($expectedSdk -and $sdkRaw -ne $expectedSdk) {
        Add-Result '.NET SDK' '警告' ("当前 dotnet $sdkRaw，与 global.json 期望 $expectedSdk 不完全一致；已安装 SDK: $sdks")
    }
    else {
        Add-Result '.NET SDK' '通过' ("dotnet $sdkRaw；已安装 SDK: $sdks")
    }
}
else {
    Add-Result '.NET SDK' '失败' 'dotnet 命令不可用或执行失败'
}

# ---- 4. WPF 模板 ----
try {
    $wpfOut = & dotnet new list wpf 2>&1 | Out-String
    if ($LASTEXITCODE -eq 0 -and $wpfOut -match '(?i)\bwpf\b') {
        Add-Result 'WPF 模板' '通过' 'dotnet new list wpf 检测到 WPF 项目模板'
    }
    else {
        Add-Result 'WPF 模板' '失败' '未在 dotnet new list 中检测到 WPF 模板'
    }
}
catch {
    Add-Result 'WPF 模板' '未验证' ('检查失败: ' + $_.Exception.Message)
}

# ---- 5. Git ----
$gitRaw = Get-CommandVersion -CommandName 'git' -CommandArgs @('--version')
if ($gitRaw) {
    Add-Result 'Git' '通过' $gitRaw
}
else {
    Add-Result 'Git' '失败' 'git 命令不可用或执行失败'
}

# ---- 6. Git 用户身份（准确读取配置来源，不修改） ----
try {
    $nameLine  = (& git config --show-origin --get user.name 2>$null | Select-Object -First 1)
    $emailLine = (& git config --show-origin --get user.email 2>$null | Select-Object -First 1)
    $envName   = $env:GIT_AUTHOR_NAME
    $envEmail  = $env:GIT_AUTHOR_EMAIL

    if ($nameLine -and $emailLine) {
        $nParts = $nameLine -split "`t", 2
        $eParts = $emailLine -split "`t", 2
        Add-Result 'Git 用户身份' '通过' ("name=$($nParts[1]) ($($nParts[0])), email=$($eParts[1]) ($($eParts[0]))")
    }
    elseif ($envName -and $envEmail) {
        Add-Result 'Git 用户身份' '通过' ("name=$envName, email=$envEmail（来自环境变量 GIT_AUTHOR_*）")
    }
    else {
        Add-Result 'Git 用户身份' '警告' '当前 Windows Git 配置（系统/全局/本地）与环境变量均未设置 user.name/user.email，提交前需人工配置'
    }
}
catch {
    Add-Result 'Git 用户身份' '未验证' ('检查失败: ' + $_.Exception.Message)
}

# ---- 7. Git Remote 与 SSH 443 ----
try {
    $repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
    $remoteUrl = (& git -C $repoRoot remote get-url origin 2>$null | Out-String).Trim()
    if ([string]::IsNullOrWhiteSpace($remoteUrl)) {
        Add-Result 'Git Remote (SSH 443)' '失败' '未配置 origin remote'
    }
    elseif ($remoteUrl -notmatch '^ssh://git@ssh\.github\.com/' -and $remoteUrl -notmatch '^git@ssh\.github\.com:') {
        Add-Result 'Git Remote (SSH 443)' '失败' ("origin URL 为 '$remoteUrl'，不符合 SSH 443 约定（ssh://git@ssh.github.com/...）")
    }
    else {
        $sshG = & ssh -G ssh.github.com 2>&1 | Out-String
        if ($LASTEXITCODE -eq 0 -and
            $sshG -match '(?m)^hostname\s+ssh\.github\.com\r?$' -and
            $sshG -match '(?m)^port\s+443\r?$' -and
            $sshG -match '(?m)^user\s+git\r?$') {
            $idLine = ([regex]::Match($sshG, '(?m)^identityfile\s+(.+?)\r?$')).Groups[1].Value.Trim()
            $expandedKey = $idLine -replace '^~', $env:USERPROFILE
            if ($idLine -and (Test-Path -LiteralPath $expandedKey -PathType Leaf)) {
                Add-Result 'Git Remote (SSH 443)' '通过' ("origin=$remoteUrl；ssh -G 生效: HostName=ssh.github.com, Port=443, User=git, Key=$idLine")
            }
            else {
                Add-Result 'Git Remote (SSH 443)' '失败' ("SSH 配置端口 443 正确，但密钥文件不存在: $idLine")
            }
        }
        else {
            Add-Result 'Git Remote (SSH 443)' '失败' 'ssh -G ssh.github.com 未解析出 HostName=ssh.github.com / Port=443 / User=git'
        }
    }
}
catch {
    Add-Result 'Git Remote (SSH 443)' '未验证' ('检查失败: ' + $_.Exception.Message)
}

# ---- 8. NuGet ----
try {
    $nugetSrc = & dotnet nuget list source 2>&1 | Out-String
    if ($LASTEXITCODE -eq 0 -and $nugetSrc -match 'nuget\.org') {
        Add-Result 'NuGet' '通过' 'dotnet nuget 检测到 nuget.org 源（已启用）'
    }
    else {
        Add-Result 'NuGet' '警告' '未检测到 nuget.org 源，还原包可能失败'
    }
}
catch {
    Add-Result 'NuGet' '未验证' ('检查失败: ' + $_.Exception.Message)
}

# ---- 9. 环境变量（User 持久化 + 当前进程继承） ----
foreach ($name in $ExpectedEnv.Keys) {
    $expected = $ExpectedEnv[$name]
    $userVal  = [Environment]::GetEnvironmentVariable($name, 'User')
    $procVal  = [Environment]::GetEnvironmentVariable($name, 'Process')

    if ([string]::IsNullOrWhiteSpace($userVal)) {
        Add-Result "环境变量 $name" '失败' 'Windows 用户级环境变量未设置'
    }
    elseif ($userVal -ine $expected) {
        Add-Result "环境变量 $name" '警告' "用户级值 '$userVal' 与预期 '$expected' 不同（未覆盖，需人工确认）"
    }
    elseif ($procVal -ine $userVal) {
        Add-Result "环境变量 $name" '警告' "用户级已持久化为 '$userVal'，但当前进程尚未继承（当前值 '$procVal'），请重启终端或运行初始化脚本"
    }
    else {
        Add-Result "环境变量 $name" '通过' "$userVal（用户级持久化且当前进程已继承）"
    }
}

# ---- 10. 路径存在性 ----
foreach ($name in $ExpectedEnv.Keys) {
    $value = [Environment]::GetEnvironmentVariable($name, 'User')
    if ([string]::IsNullOrWhiteSpace($value)) {
        Add-Result "路径 $name" '未验证' '变量未设置，无法检查路径'
    }
    elseif (Test-Path -LiteralPath $value -PathType Container) {
        $note = if ($name -eq 'WANXIANG_LEGACY_ROOT') { '（旧版目录，只读，不检查内容）' } else { '' }
        Add-Result "路径 $name" '通过' ("目录存在: $value " + $note)
    }
    else {
        Add-Result "路径 $name" '失败' ("目录不存在: $value")
    }
}

# ---- 11. 源码与数据目录隔离 ----
$proj = [Environment]::GetEnvironmentVariable('WANXIANG_PROJECT_ROOT', 'User')
$data = [Environment]::GetEnvironmentVariable('WANXIANG_DATA_ROOT', 'User')
if ($proj -and $data) {
    $p = [System.IO.Path]::GetFullPath($proj).TrimEnd('\') + '\'
    $d = [System.IO.Path]::GetFullPath($data).TrimEnd('\') + '\'
    if ($d.StartsWith($p, [System.StringComparison]::OrdinalIgnoreCase) -or
        $p.StartsWith($d, [System.StringComparison]::OrdinalIgnoreCase)) {
        Add-Result '源码/数据隔离' '失败' "数据目录与项目目录存在包含关系: $proj / $data"
    }
    else {
        Add-Result '源码/数据隔离' '通过' '数据目录位于项目目录之外'
    }
}
else {
    Add-Result '源码/数据隔离' '未验证' '相关环境变量未设置'
}

# ---- 12. 数据目录及子目录可写性 ----
if (-not [string]::IsNullOrWhiteSpace($data) -and (Test-Path -LiteralPath $data -PathType Container)) {
    $allDirs = @($data) + @($DataSubDirs | ForEach-Object { Join-Path $data $_ })
    foreach ($dir in $allDirs) {
        if (-not (Test-Path -LiteralPath $dir -PathType Container)) {
            Add-Result "可写性 $(Split-Path $dir -Leaf)" '失败' "目录不存在: $dir"
            continue
        }
        $probe = Join-Path $dir ("write-probe-" + [guid]::NewGuid().ToString('N') + ".tmp")
        try {
            [System.IO.File]::WriteAllText($probe, 'probe', [System.Text.Encoding]::ASCII)
            if (Test-Path -LiteralPath $probe) {
                Add-Result "可写性 $(Split-Path $dir -Leaf)" '通过' $dir
            }
            else {
                Add-Result "可写性 $(Split-Path $dir -Leaf)" '失败' "写入未生成文件: $dir"
            }
        }
        catch {
            Add-Result "可写性 $(Split-Path $dir -Leaf)" '失败' ("写入失败: " + $_.Exception.Message)
        }
        finally {
            if (Test-Path -LiteralPath $probe) {
                Remove-Item -LiteralPath $probe -Force -ErrorAction SilentlyContinue
            }
        }
    }
}
else {
    Add-Result '数据目录可写性' '未验证' 'WANXIANG_DATA_ROOT 未设置或目录不存在'
}

# ---- 13. 可选工具：nvm 与 Node.js（非 WPF 正式运行依赖） ----
$nvmCmd  = Get-Command nvm -ErrorAction SilentlyContinue
$nodeCmd = Get-Command node -ErrorAction SilentlyContinue
$npmCmd  = Get-Command npm -ErrorAction SilentlyContinue

if (-not $nvmCmd -and -not $nodeCmd) {
    Add-Result '可选: nvm / Node.js' '不适用' '未安装 nvm 与 Node.js；WPF 正式运行不依赖 Node.js'
}
else {
    $nvmVer  = if ($nvmCmd) { Get-CommandVersion -CommandName 'nvm' -CommandArgs @('--version') } else { $null }
    $nodeVer = if ($nodeCmd) { Get-CommandVersion -CommandName 'node' -CommandArgs @('-v') } else { $null }
    $npmVer  = if ($npmCmd) { Get-CommandVersion -CommandName 'npm' -CommandArgs @('-v') } else { $null }
    $nodeSrc = if ($nodeCmd) { $nodeCmd.Source } else { '(none)' }
    $nvmSrc  = if ($nvmCmd) { $nvmCmd.Source } else { '(none)' }
    $nvmHome = $env:NVM_HOME
    $managed = $false
    if ($nvmHome -and $nodeSrc -and $nodeSrc.StartsWith($nvmHome, [System.StringComparison]::OrdinalIgnoreCase)) {
        $managed = $true
    }
    elseif ($nvmSrc -and $nodeSrc) {
        $nvmDir = Split-Path $nvmSrc -Parent
        if ($nodeSrc.StartsWith($nvmDir, [System.StringComparison]::OrdinalIgnoreCase)) {
            $managed = $true
        }
    }
    $mgrText = if ($managed) { "由 nvm 托管 ($nvmSrc)" } else { "未由 nvm 托管 (nvm=$nvmSrc)" }
    if ($nvmCmd -and $nodeCmd -and $managed) {
        Add-Result '可选: nvm / Node.js' '通过' "nvm $nvmVer；Node $nodeVer；npm $npmVer；路径=$nodeSrc；$mgrText（非 WPF 运行依赖）"
    }
    else {
        Add-Result '可选: nvm / Node.js' '警告' "nvm=${nvmVer}；Node=${nodeVer}；npm=${npmVer}；路径=$nodeSrc；$mgrText（非 WPF 运行依赖）"
    }
}

# ---- 汇总 ----
Write-Host ''
$results | Format-Table -AutoSize -Wrap
Write-Host ''
$pass   = @($results | Where-Object { $_.'状态' -eq '通过' }).Count
$fail   = @($results | Where-Object { $_.'状态' -eq '失败' }).Count
$warn   = @($results | Where-Object { $_.'状态' -eq '警告' }).Count
$unver  = @($results | Where-Object { $_.'状态' -eq '未验证' }).Count
$na     = @($results | Where-Object { $_.'状态' -eq '不适用' }).Count
Write-Host ("汇总: 通过 {0} / 失败 {1} / 警告 {2} / 未验证 {3} / 不适用 {4}" -f $pass, $fail, $warn, $unver, $na)

if ($fail -gt 0) { exit 1 }
exit 0
