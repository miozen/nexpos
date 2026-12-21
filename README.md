# NexPOS（nexpos）

> 状态：已由原 Wanxiang POS 正式更名为 **NexPOS**，并切换至 **UI 优先、按功能模块垂直迁移** 路线（方案 B：保留现有工程及公共基础设施，按模块重新组织 UI 与后端接入）。详见 [docs/NexPOS-MIGRATION-DECISIONS.md](docs/NexPOS-MIGRATION-DECISIONS.md)。

本仓库为原 Money-POS 的 Windows 原生桌面端迁移项目（`.NET 10 + WPF + EF Core 10 + SQLite`）。
旧版参考项目位于 `D:\20_Projects\wanxiang-pos\money-pos`，**严格只读**。

## 目录约定

| 路径 | 用途 |
| --- | --- |
| `D:\20_Projects\wanxiang-pos\nexpos` | NexPOS 源码仓库（本目录） |
| `D:\20_Projects\wanxiang-pos\money-pos` | 旧版参考，只读 |
| `D:\30_Data\WanxiangPOS-Dev` | 独立开发数据目录（不在 Git 仓库内） |

数据目录子目录：`dev`（开发）、`test`（测试）、`migration`（迁移）、`backup`（备份）、`logs`（日志）。

## 用户级环境变量

| 变量 | 值 |
| --- | --- |
| `WANXIANG_PROJECT_ROOT` | `D:\20_Projects\wanxiang-pos\nexpos` |
| `WANXIANG_LEGACY_ROOT` | `D:\20_Projects\wanxiang-pos\money-pos` |
| `WANXIANG_DATA_ROOT` | `D:\30_Data\WanxiangPOS-Dev` |

初始化脚本会将以上变量持久化写入 Windows 用户级环境变量（`HKCU:\Environment`），并同步至当前进程；重新启动终端或桌面应用后会自动继承。若在已有终端窗口中执行并希望立即在当前会话生效，可使用点源方式执行（`. .\scripts\Initialize-DevEnvironment.ps1`）。

## 脚本（要求 PowerShell 7）

本项目环境脚本统一使用 **PowerShell 7（`pwsh >= 7.0`）**，不要求兼容 Windows PowerShell 5.1。

```powershell
# 初始化环境（可重复执行；不会删除数据，不覆盖未确认的设置）
pwsh -ExecutionPolicy Bypass -File .\scripts\Initialize-DevEnvironment.ps1

# 检查环境（只读；结果分通过 / 失败 / 警告 / 未验证 / 不适用）
pwsh -ExecutionPolicy Bypass -File .\scripts\Test-DevEnvironment.ps1
```

存在“失败”时检查脚本退出码为 1，否则为 0（“警告”“未验证”“不适用”不掩盖也不计为失败）。

## Git 与远程

- 远程：`ssh://git@ssh.github.com/miozen/nexpos.git`（SSH over 443）
- SSH 主机别名 `ssh.github.com` 已在 `~/.ssh/config` 配置（`HostName ssh.github.com`、`Port 443`、`User git`），复用现有 `id_ed25519_github` 密钥（`IdentitiesOnly yes`，请勿提交或记录私钥内容）
- 分支：`main`（稳定）、`dev`（原迁移基线开发分支）、`feature/ui-first-migration`（UI 优先垂直迁移开发分支）
- 历史基线标签：`baseline/wanxiang-pos-pre-rename`

## 开发规则与文档

- `AGENTS.md`：开发行为约定（工具无关）
- `docs/CURRENT_PLAN.md`：当前任务顺序与状态
- `docs/HANDOFF.md`：简明交接快照
- `docs/DECISIONS.md`：已确认决策记录
- `docs/MIGRATION_REVIEW.md`：旧版基线审查复核与收敛迁移方案

开始任何任务前请先阅读上述文档。

## 可选工具说明（nvm 与 Node.js）

本机已安装 `Author Software\nvm`（v2.1.0-beta.17，`NVM_HOME = C:\Users\zen\AppData\Local\Author Software\nvm`），当前默认由 nvm 托管 Node.js `v22.23.5` 与 npm `10.9.9`（路径 `C:\Users\zen\AppData\Local\Author Software\nvm\.nodejs\node.exe`）。
Node.js 暂不作为新版 WPF 桌面端正式运行依赖，仅在检查脚本中作为可选工具标注。
