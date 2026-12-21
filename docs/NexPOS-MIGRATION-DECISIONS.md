# NexPOS-MIGRATION-DECISIONS.md — NexPOS 项目更名与迁移路线决策

> **生效日期**：2026-12-21  
> **状态**：已确认（对应 `docs/DECISIONS.md` D-029）  
> **适用范围**：本文件与 `AGENTS.md`、`docs/DECISIONS.md`、`docs/MIGRATION_CONTRACT.md`、`docs/ARCHITECTURE.md` 共同构成 NexPOS 后续开发的有效约束。原 `docs/CURRENT_PLAN.md` 中旧 P1~P7 串行推进口径自本决策起由本文件定义的 **R0~R5 UI 优先垂直迁移路线** 替代，历史阶段里程碑记录保持原样不删改。

---

## 一、正式项目身份

| 维度 | 正式约定 |
| --- | --- |
| **产品名称** | `NexPOS`（原 Wanxiang POS / 万象收银系统） |
| **GitHub 仓库** | `miozen/nexpos`（`https://github.com/miozen/nexpos`，SSH over 443：`ssh://git@ssh.github.com/miozen/nexpos.git`） |
| **本地仓库目录** | `D:\20_Projects\nexpos\nexpos`（已完成本地目录更名） |
| **解决方案** | `NexPOS.sln` |
| **C# 根命名空间** | `NexPOS`（`NexPOS.Domain` / `NexPOS.Application` / `NexPOS.Infrastructure` / `NexPOS.Desktop` 及对应测试工程） |
| **主应用程序** | `NexPOS.exe` |
| **历史兼容保留项** | 数据库文件名 `wanxiang.db`、表/字段/迁移 ID、备份清单标识 `WanxiangPOS`、密码哈希前缀 `$wx-pbkdf2$v1$`、互斥锁 `Local\WanxiangPOS.SingleInstance`、数据目录与环境变量 `WANXIANG_*`、`appsettings.json` 配置节 `WanxiangPOS` 暂保持兼容不变，未经用户明确评估与批准不得擅改。 |

---

## 二、已确认的十项迁移决策

1. **延续已有 Windows 迁移仓库**，不从零开始。
2. **冻结现有成果**，建立独立迁移开发分支（`feature/ui-first-migration`），保留原 `dev` 分支与所有历史提交。
3. **双基线原则**：原 `Money-POS` 作为**业务基线**，已有 Windows 原生版本作为**技术资产基线**；不将已有原生代码默认视为正确业务基线。
4. **先轻量级迁移资产盘点**，不进行全量代码审查。
5. **原有已确认的业务规则继续有效**（`DECISIONS.md` D-001 ~ D-028、`MIGRATION_CONTRACT.md`、1:1 后端业务复刻原则与 D-01/02/04/05 缺陷修复及 D-03 保留），不重新设计全部需求。
6. **调整为 UI 优先、按功能模块垂直迁移**。
7. **每个模块实行两次人工验收（人工验收 A / B）及一次 Codex 定向技术审查**。
8. **已有代码优先复用**，必要时才调整或重写。
9. **沿用现有项目文档体系**，仅进行必要的增量更新。
10. **全部模块完成后，再进行整体验收和生产切换**。

---

## 三、正式采纳方案 B

> **方案 B：保留现有工程及公共基础设施，按模块重新组织 UI 与后端接入。**

边界说明：
- 不重新创建空白工程，不废弃已有 `Domain` / `Application` / `Infrastructure` 后端与 SQLite 持久化底座，不开展全局重构。
- 已有业务规则（统一计价 `PosCalculationEngine`、库存原子事务与单据流水、会员资产账本、权限校验、热备恢复引擎）作为共享技术资产持续复用与演进。

---

## 四、双基线信息

| 基线类别 | 位置 / 标识 | 说明 |
| --- | --- | --- |
| **业务基线（原 Money-POS）** | `D:\20_Projects\money-pos`（严格只读；本地检出 `dev@2854b8f6c5a59d8c66d6415f85bf9e1ecb9f8d8f`，工作区干净；业务基线版本 `v1.0.14` / `V1.0.29` Schema） | 所有业务规则、计算口径、状态机、字段语义与交互流程的最终真源。 |
| **技术资产基线（更名前 WanxiangPOS）** | 分支 `dev` @ `81d2797cc288fa743f1cf0e679042851ab2bbe6d`；标签 `baseline/wanxiang-pos-pre-rename` | 冻结 P1 基础底座、P2.1~P2.4 基础资料与会员档案、P3 普通收银交易闭环（含 1:1 补齐与崩溃修复）全部代码、10 个增量迁移与 167 项自动化测试。 |
| **NexPOS 迁移开发分支** | 分支 `feature/ui-first-migration`；R0 更名提交 `41c569c01647816fe62f62cdff524d72e0aa8a9d` | 承载项目内部更名与后续 UI 优先垂直迁移工作；未经用户确认不推送、不合并至 `dev` 或 `main`。 |

---

## 五、UI 优先、按功能模块垂直迁移机制

每个功能模块严格执行以下 **9 步统一流程**：

1. **业务梳理**：对照原 `Money-POS` 梳理当前模块的业务规则、字段与功能范围（遵守 D-022 对比清单前置原则）。
2. **UI 实现/调整**：实现或调整 Windows 原生 WPF UI（视觉按统一 WPF 风格，布局结构与操作路径贴近原版，见 D-025 / D-028）。
3. **模拟数据交互**：使用模拟数据实现完整界面交互与状态流转。
4. **人工验收 A（UI 与操作流程）**：由用户确认界面布局、信息呈现与操作路径。
5. **后端接入与适配**：接入已有 `Application` / `Domain` / `Infrastructure` 后端，必要时进行适配或局部补充。
6. **自动化测试**：完成业务规则测试、SQLite 持久化测试及回归测试。
7. **Codex 定向技术审查**：针对当前模块进行独立/定向技术审查（核查业务等价性、事务边界、幂等与回归风险）。
8. **人工验收 B（业务结果）**：由用户实际操作并验证真实数据落库与业务结果。
9. **模块收口**：记录验收成果、更新状态矩阵与交接快照后，再进入下一模块。

**硬性约束**：
- 未经**人工验收 A**，不得提前开展对应模块的大规模后端调整。
- 模块垂直迁移不得破坏统一计价、库存事务、会员权益及其他共享业务规则。
- 人工体验验收（A/B）与技术正确性验收（自动化测试 + Codex 审查）必须同时保留。

---

## 六、R0 ~ R5 阶段安排

| 阶段 | 目标与主要内容 | 状态 |
| --- | --- | --- |
| **R0** | 项目更名（`NexPOS`）、`dev` 基线冻结与标签（`baseline/wanxiang-pos-pre-rename`）、建独立分支 `feature/ui-first-migration`、远端 `nexpos` 切换、内部更名与构建/测试/发布/冒烟验证 | **已完成并已推送基线（本地目录更名与收口完成）** |
| **R1** | 轻量级迁移资产盘点（功能模块迁移状态矩阵 + 公共技术资产复用清单）与决策文档落地（本文件 + `docs/R0_R1_REPORT.md`） | **已完成并审阅通过** |
| **R2** | 确定 UI-001~UI-021、R2-001~R2-007、R3.0~R3.10 顺序、双路径开发机制、视觉交互规范与性能基线，落地 `docs/NexPOS-R2-DECISIONS-PLAN.md` | **已完成** |
| **R3** | 按 R3.0 全局 UI 框架门禁 → R3.1~R3.10 双路径垂直迁移顺序推进 | **R3.0 实施中** |
| **R4** | 旧版真实备份兼容迁移工具（方案 A）、全库对账、实机外设联调（小票/钱箱/扫码枪/副屏）、云同步联调与全功能整体验收 | 未开始 |
| **R5** | 门店停业终备、正式数据导入对账签字、生产切换上线与应急回退保障 | 未开始 |

---

## 七、当前阶段授权边界

- 本轮仅授权执行 **R0 与 R1** 阶段。
- 禁止事项：不进入 R2/R3 或任何具体业务模块开发；不重设数据库；不进行全量代码审查或大规模重写后端；不合并至 `dev`/`main`；未经用户明确确认不推送新分支、标签或提交至远端。

---

## 八、待讨论与待确认事项

1. **本地目录手动更名**：将 `D:\20_Projects\wanxiang-pos\wanxiang-pos` 原地更名为 `D:\20_Projects\wanxiang-pos\nexpos`，并从新目录重新打开 IDE/工作区（如使用开发环境变量脚本，需同步执行 `Initialize-DevEnvironment.ps1 -Force` 更新 `WANXIANG_PROJECT_ROOT`）。
2. **Git 推送授权**：是否允许将本地 `dev` 基线冻结提交 `81d2797`、标签 `baseline/wanxiang-pos-pre-rename` 以及 `feature/ui-first-migration`（含 R0/R1 提交）推送至 `origin`（`miozen/nexpos`）。
3. **遗留临时文件清理**：工作区未跟踪的 `src/WanxiangPOS.Desktop/WanxiangPOS.Desktop_lzdp3jdo_wpftmp.csproj` 与 `.workbuddy-ai/` 是否允许清理/加入 `.gitignore`。
4. **R2 模块迁移顺序**：审阅 `docs/R0_R1_REPORT.md` 中的功能模块矩阵后，确认 R3 首个垂直迁移模块及整体模块顺序。
5. **持久化兼容旧标识**：确认继续保持 `wanxiang.db`、`WanxiangPOS` 备份清单标识、`Local\WanxiangPOS.SingleInstance` 与 `WANXIANG_*` 环境变量不变，还是在 R4 另立兼容迁移方案。

---

## 九、决策变更历史

| 日期 | 编号 | 变更摘要 |
| --- | --- | --- |
| 2026-11-29 ~ 2026-12-02 | D-001 ~ D-028 | 见 `docs/DECISIONS.md`：确立 `.NET 10 + WPF + EF Core 10 + SQLite` 四工程架构、单店去租户、1:1 后端业务复刻、D-01/02/04/05 修复与 D-03 保留、UI 布局贴近旧版 + WPF 统一视觉风格。 |
| 2026-12-21 | D-029 | 正式更名为 `NexPOS`（仓库 `miozen/nexpos`），冻结 `dev` 基线并建 `feature/ui-first-migration` 分支，采纳方案 B 与 UI 优先 9 步垂直迁移路线（R0~R5）。 |
| 2026-12-21 | D-030 | R2 规划收口：确认 UI-001~UI-021、R2-001~R2-007、R3.0~R3.10 迁移顺序与双路径机制，落地 `docs/NexPOS-R2-DECISIONS-PLAN.md`（v1.0）。 |
