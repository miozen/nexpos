# R3.8 财务、交接班与决策看板 — 旧版只读核查与 1:1 迁移对比清单

- **核查时间**：2026-12-24
- **旧版只读基线**：`D:\20_Projects\money-pos`（未写入/修改任何文件）
- **核查范围**：
  1. 财务管理：`finance/index.vue`（今日财务大屏）、`finance/shiftHandover.vue`（交接班对账单）、`finance/profitRanking.vue`（利润暴击榜）、`oms/audit/index.vue`（毛利快照审计）、`finance/channel/index.vue`（支付渠道占比分析）、`finance/risk/index.vue`（收银风控雷达）
  2. 营销/业绩报表：`oms/analysis/index.vue`（销售大盘）、`oms/report/index.vue`（经营业绩汇总报表，日/周/月）
  3. 决策看板：`oms/analysis/traffic.vue`（客流价值分析，0–23 时段）、`oms/analysis/tide.vue`（潮汐趋势分析，周 1–7 / 月 1–31）
  4. 首页仪表盘：`dashboard/index.vue`（门店今日经营总览）
- **底层数据复用**：100% 基于现有 `sales_order`、`sales_order_item`、`sales_order_pay`、`recharge_order`、`member_profile`、`product` 表实时核算，**无需新增数据库迁移**。

---

## 一、全量功能与计算口径对比清单（11 个页面 + 1 个后端分析服务群）

| 菜单归属 | 页面名称（菜单 Key） | 旧版 Money-POS 业务规则与核心口径 | 新版 NexPOS 规划实现 | 差异与依据 |
| --- | --- | --- | --- | --- |
| **首页** | 仪表盘 (`KeyDashboard`) | 今日实收净额、订单数、毛利额、会员充值实收、近 7 日营业额趋势与快捷入口 | 独立星云卡片总览页（`DashboardPage`）：今日核心 4 指标 + 会员总沉淀余额 + 近 7 日趋势图 + 一键跳转常用模块 | 原生 WPF 矢量图表，无 WebView2 |
| **财务管理** | 今日财务大屏 (`KeyFinanceToday`) | 资金链路推演等式：`吊牌应收 - 会员券核销 - 店铺免券让利 - 满减活动 - 整单手工优惠 = 实付总计 - 售后退款冲回 = 最终实际净收`；3 大指标卡（当日毛利、全店流水入账含充值、全店隐形负债=会员总余额）；近 7 天资金趋势 + 渠道拆解 | `FinanceTodayPage`：1:1 复刻资金瀑布等式条、3 大财务指标卡、原生近 7 天资金趋势图与全渠道拆解明细 | 1:1 复刻财务大一统核算口径 |
| **财务管理** | 交接班对账单 (`KeyShiftHandover`) | 按收银员（留空查全部）+ 接班起始时间（默认当日 08:00:00）实时核算：现金支付、聚合扫码（按 `WECHAT/ALIPAY/NONGXIN/ABC/WEIDIAN` 细分）、会员余额、售后退款冲回、全渠道净收总额、营销与资产核销（会员券/满减券张数与金额/免券让利/手工优惠），支持打印交班单 | `ShiftHandoverPage` + 可复用 `FinanceAnalyticsService.BuildShiftHandoverAsync(...)`（同时供后续 R3.5 前台 POS 顶部「交接班」按钮直连调用），支持小票格式打印/导出 | 1:1 复刻票据式对账单与全口径公式 |
| **财务管理** | 利润暴击榜 (`KeyProfitBoard`) | 近 30 天内按单品绝对毛利额降序 Top 50：排名、商品名称、售出总数、创造营业额、净赚毛利润、单品毛利率（≥50% 标红、≥30% 标橙） | `ProfitBoardPage`：左 Top 20 毛利排行进度条 + 右 Top 50 详细利润账单（支持自定义近 7/30/90 天与刷新） | 原生 WPF 条形图 + 星云表格 |
| **财务管理** | 毛利快照审计 (`KeyGrossMarginAudit`) | 按订单号检索明细成本快照（吊牌价、实际成交价、进价快照、单件净利、毛利率），支持勾选「仅看异常数据（缺失成本 `purchasePrice <= 0` 或负毛利 `unitProfit < 0`）」，点击单号可穿透查看订单详情 | `GrossMarginAuditPage`：统一模糊搜索（单号/商品）+「仅看异常」复选框 + 明细审计表 + 双击/点击单号直接打开已有 `OrderDetailWindow` 穿透核查 | 复用 R3.5 已落地的 `OrderDetailWindow` |
| **财务管理** | 支付渠道占比分析 (`KeyPayChannelAnalysis`) | 按时间段解剖交易资金成分（现金、微信/支付宝/农信等各聚合扫码标签、会员余额、营销让利/券抵扣）堆叠趋势与占比 | `PayChannelAnalysisPage`：日期区间 + 渠道占比进度条 + 渠道明细与日维度汇总表 | 原生 WPF 展示，支持按全部/近7/30天/本月切换 |
| **财务管理** | 收银风控雷达 (`KeyRiskRadar`) | 拦截高危异常单（负毛利倒挂、大额手工改价、退单）、4 格风控指标（异常单数、倒挂直接损失、手工改价让利总额、退单总频次）+ 收银员操作黑榜（工号、经手单数、退单数、手工让利）+ 异常单明细穿透 | `RiskRadarPage`：1:1 复刻 4 格风控卡 + 左侧收银员风控榜 + 右侧高危异常单明细（双击单号穿透 `OrderDetailWindow`） | 完整复刻防损风控口径 |
| **营销管理** | 销售大盘 (`KeySalesOverview`) | 区间内净销售额、净毛利、客单价、订单数、毛利率、日销售/毛利趋势曲线与热销商品汇总 | `SalesOverviewPage`：快捷时间 + 5 格核心 KPI + 原生多日销售/毛利折线图 + 日明细表 | 1:1 对齐 `getSalesDashboard` |
| **营销管理** | 经营业绩汇总报表 (`KeyPerformanceReport`) | 按日（`DAILY`）/ 周（`WEEKLY`）/ 月（`MONTHLY`）维度聚合结单笔数、应收、实收、成本、毛利、毛利率，底部带合计行，旧版导出按钮为灰色待开通 | `PerformanceReportPage`：日/周/月切换 + 日期区间 + 汇总表 + 底部合计栏 + **直接开放真实 Excel (`.xlsx`) 导出**（复用已有 `XlsxExporter`） | 顺手补齐旧版待开通的 Excel 导出能力 |
| **决策看板** | 客流价值分析 (`KeyTrafficAnalysis`) | 0–23 点每小时客流单数、营业额、客单价分布，支持按星期几（全部/周一～周日）筛选，定位黄金高峰时段 | `TrafficAnalysisPage`：星期筛选 + 原生 24 小时柱状图画布 + 高峰时段明细表 | 原生 WPF 柱状图 |
| **决策看板** | 潮汐趋势分析 (`KeyTideAnalysis`) | 周潮汐（周一至周日客流与营业额规律）+ 月潮汐（1 号至 31 号客流与营业额规律）双视图 | `TideAnalysisPage`：上「周潮汐（周一～周日）」+ 下「月潮汐（1～31 日）」原生柱状图与汇总表 | 1:1 复刻 `weekly-traffic` & `monthly-traffic` |

---

## 二、后端服务架构规划

- 新建 `src/NexPOS.Application/Finance/FinanceDtos.cs` 与 `FinanceAnalyticsService.cs`（注册到 DI，供后台 11 个页面与后续 R3.5 前台「交接班」弹窗共用）。
- 所有金额计算均采用 `PosMath.RoundHalfUp(..., 2)` 定点口径，严格剔除已作废/全额退款订单（退款统计单独在退款项显式列示）。

---

## 三、待用户确认事项（确认后立即开始 R3.8 编码）

1. **R3.8 一次性全量交付范围**（推荐 **A**）：
   - **A（推荐）**：本轮一次性完整交付上述全部 **11 个 R3.8 页面**（首页仪表盘 + 财务管理 6 页 + 营销管理 2 页 + 决策看板 2 页）及 `FinanceAnalyticsService`，让后台除 R3.9（系统管理）与 R3.10（云同步）外全部菜单一次点亮。
   - **B**：拆分为 R3.8a（财务 6 页 + 交接班）与 R3.8b（营销大盘/报表 + 决策看板 2 页 + 首页仪表盘）两轮交付。
2. **「经营业绩汇总报表」Excel 导出**（推荐 **A**）：
   - **A（推荐）**：直接复用项目已有的 `XlsxExporter` 开放真实 `.xlsx` 导出按钮（旧版前端标为“待开通”）。
   - **B**：按旧版置灰暂不开通。
