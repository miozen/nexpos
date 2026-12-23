# R3.4 库存与库存流水整合阶段报告

- **阶段编号**：R3.4（库存与库存流水，路径 A：已有 P2.3 业务模块复用与 UI 优化）
- **当前状态**：`R3_4_READY_FOR_USER_ACCEPTANCE`
- **日期**：2026-12-23
- **遵守契约**：`docs/UI_TERMINOLOGY_AND_CONTRACT.md`（C-01～C-15）、`docs/P23_INVENTORY_MAPPING.md`（D-024）

---

## 一、本阶段交付范围

完整将 P2.3 已验收的 `InventoryManagementService` 后端能力按星云全局 UI 契约整合进后台工作台，覆盖「库存管理」下全部 5 个子菜单及「决策看板 → 周转预警中心」共 6 个页面：

1. **采购入库 / 库存盘点 / 报损出库（`InventoryDocPage` 三模式原生工作区页）**
   - 复用星云化升级后的 `SmartGoodsSelector`（扫码/条码/拼音/名称联想选品）与 `InventoryConfirmWindow`（提交确认弹窗）。
   - **采购入库**：支持行内编辑本次入库价与数量，实时计算小计与总额，提交后按 WMA 重算均价并写 `INBOUND` 流水。
   - **库存盘点**：录入货架实盘数，实时计算盘盈/盘亏差额（正绿负红），提交后按实盘数覆盖账面库存并写 `CHECK` 流水。
   - **报损出库**：校验非零库存与必填报损原因，防负库存 CAS 保护并写 `OUTBOUND` 流水。
   - 接入 `IAdminPage.HasUnsavedChanges`（未提交清单离开时弹出确认，UI-015）。
2. **库存流水（`StockLogPage`）**
   - 统一模糊搜索（商品名称 / 条码 / 单号 / 备注）+ 变动类型白底圆角筛选下拉（采购入库 / 销售出库 / 销售退货 / 库存盘点 / 报损出库 / 手工调整）。
   - 支持双击行 / 右键「查看单据审计」或点「详情」打开星云化 `StockLogDetailWindow`，查看同单号明细与合计盈亏。
3. **进销存分析报表（`StockAnalysisPage`）**
   - 顶部 4 张汇总 KPI 卡片（期间采购入库 / 期间销售出库 / 库存净变动 / 期间损耗金额）+ 日期范围选择 + 统一搜索 + 「导出数据」（`XlsxExport` 原生 Excel 导出）。
4. **周转预警中心（`TurnoverWarningPage`）**
   - 双栏并排展示「智能补货预警」与「滞销积压预警」，支持跨双榜统一搜索与底部近 30 次巡检快照趋势摘要。

---

## 二、验证与实机结果

- **Release 编译**：`dotnet build NexPOS.sln -c Release -m:1 --no-restore` → **0 警告 0 错误**。
- **全量自动化测试**：`dotnet test NexPOS.sln -c Release --no-build --filter "Category!=RealBackup"` → **180/180 通过**（Domain 72 / Desktop 58 / Integration 50）。
- **`win-x64` 自包含发布**：`D:\30_Data\WanxiangPOS-Dev\test\r34-nexpos-publish\NexPOS.exe`。
- **隔离冒烟与实机截图**：`SmokeExit=0`、`CaptureExit=0`，已采集并视觉核验 15 张真实截图于 `D:\30_Data\WanxiangPOS-Dev\test\r34-captures-20261223\`（含 `12-admin-stock-inbound.png`、`13-admin-stock-log.png`、`14-admin-stock-analysis.png`、`15-admin-turnover-warning.png`）。

---

## 三、R3.4 人工验收清单

- [ ] **采购入库**：通过选品框加入商品，修改入库价与数量，验证金额汇总、离开未保存提示及确认提交后库存增加与 WMA 均价更新。
- [ ] **库存盘点**：加入商品并录入货架实盘数，验证盈亏差额实时变色计算，提交后账面库存按实盘数更新。
- [ ] **报损出库**：校验未填报损原因时阻止提交，填写原因并提交后库存扣减且不可扣成负数。
- [ ] **库存流水与单据审计**：查询前述入库/盘点/报损/手工改库存产生的流水，按类型筛选与关键词搜索正常；双击或右键打开「单据审计」弹窗查看同单号明细与合计盈亏。
- [ ] **进销存分析报表**：按日期区间与关键词查询汇总 KPI 与明细表，点击「导出数据」正常生成 `.xlsx` 文件。
- [ ] **周转预警中心**：进入「决策看板 → 周转预警中心」，核对双栏补货/滞销预警列表、跨双榜搜索与底部巡检趋势摘要。
