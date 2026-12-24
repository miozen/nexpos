# R3.7 营销与满减券规则 — 旧版只读核查与 1:1 迁移对比清单

- **核查时间**：2026-12-24
- **旧版只读基线**：`D:\20_Projects\money-pos`（未写入/修改任何文件）
- **核查范围**：
  1. `money-app-api/.../entity/PosCouponRule.java`、`money-app-biz/.../controller/PosCouponRuleController.java`、`BatchIssueVoucherDTO.java`
  2. `money-pos-web/src/views/oms/analysis/marketing.vue`（营销作战看板 / 商品结构与爆品排榜）
- **适用原则**：1:1 复刻后端业务规则与计算口径（D-025 / D-026）；UI 遵循星云蓝紫全局契约（C-01～C-15、`NebulaConfirmDialog`、无 WebView2/内嵌浏览器）。

---

## 一、功能与数据模型对比清单

| 模块 / 功能 | 旧版 Money-POS 实现 | 新版 NexPOS 规划实现 | 差异与依据 |
| --- | --- | --- | --- |
| **1. 满减券规则表 (`pos_coupon_rule`)** | `id`, `name`, `threshold_amount`, `discount_amount`, `status` (1启用/0停用), `create_by`, `create_time`, `update_time`, `tenant_id` | 直接复用 R3.6 已建成的 `coupon_rule` 表（`id`, `name`, `threshold_amount`, `discount_amount`, `valid_days`, `enabled`, `remark`, `create_time`, `update_time`），**无需新建重复表或破坏性迁移** | 去 `tenant_id`（D-017）；金额列采用定点整数 `×100`；规则强制校验 `0 < discountAmount <= thresholdAmount`（D-02） |
| **2. 满减券规则 CRUD (`KeyCouponRules`)** | 分页模糊查询（按 `name`）、新增、编辑、启停、删除 | 后台「营销管理 → 满减券规则」（`CouponRulePage` + `CouponRuleEditorWindow`）：单行紧凑工具栏（统一模糊搜索 + 状态筛选 + 「新增」「刷新」）、表格（名称/满减门槛/减免金额/有效天数/状态/已发未用张数/备注/操作）、双击编辑 + 右键菜单 + `NebulaConfirmDialog` 删除确认 | 按 C-01～C-15 与 D-032/D-033 统一星云风格；删除增加**关联券守卫**（若存在未用/已用会员券则拦截并提示改用停用，见待确认项 #1） |
| **3. 批量发放满减券 (`BatchIssueVoucherDTO`)** | 选定一批会员 ID + `ruleId` + `quantity`，批量写入 `pos_member_coupon` 并记流水 | 复用 `MemberAssetBenefitService` 事务能力，新增 `BatchIssueVouchersAsync(memberIds, ruleId, quantity, remark)`：为每位会员生成对应未用 `member_coupon`（写入 `source_order_no` 支持 D-05 追溯）并写入 `member_log`（`VOUCHER / ISSUE` 活动发放）；同时在「满减券规则」页提供「批量发券」弹窗，并在「会员状态（沉睡召回）」页接通「批量发券召回」入口 | 完整覆盖旧版 `BatchIssueVoucherDTO` 营销召回闭环 |
| **4. 会员可用卡包聚合 (`getMemberCoupons`)** | `GET /pos/couponRule/memberCoupons/{memberId}`：统计会员全部 `UNUSED` 满减券，按 `ruleId` 分组返回 `ruleId/name/thresholdAmount/discountAmount/ownedCount` | 新增 `MarketingCouponService.GetMemberAvailableCouponsAsync(long memberId)`，1:1 返回按 `ruleId` 聚合的可用满减券清单（仅统计 `Status == "UNUSED"`），直接供后续 R3.5 前台「混合收银工作站」满减券下拉选择器调用 | 1:1 对齐旧版聚合口径，为 R3.5 前台收口扫清后端依赖 |
| **5. 营销作战看板 (`KeyMarketingBoard` / `marketing.vue`)** | 顶部日期范围选择（默认近 30 天）+ 刷新；2×2 四宫格：① 品类销售额占比结构图 ② Top 50 门店畅销爆品榜单（可勾选最多 5 个商品） ③ 门店品类创收排行榜 ④ 单品生命周期动销趋势对比（按日对比勾选的最多 5 个商品） | 新增 `MarketingAnalysisService`（基于 `sales_order` + `sales_order_item` 真实订单数据，剔除 `REFUNDED`/`CLOSED`/`RETURN` 全退单并按 `quantity - returnQuantity` 计算净售出件数与净销售额）+ 后台「营销管理 → 营销作战看板」（`MarketingBoardPage`）：顶部快捷时间（今天/近7天/近30天/本月）+ 自定义起止日期 + 刷新；原生 WPF 2×2 卡片工作区（① 品类占比可视化条形图 ② Top 50 爆品榜支持勾选最多 5 个 ③ 品类创收排行表 ④ 原生 WPF 折线趋势画布 + 日明细对比表） | 遵循 UI 规范禁用 WebView2/ECharts，使用纯 WPF 原生矢量画布绘制趋势折线图与占比条，性能轻量、零外部依赖 |

---

## 二、界面布局映射（D-028）

1. **「营销管理 → 满减券规则」（`CouponRulePage`）**：
   - 顶部单行工具栏：`UnifiedSearchBox`（搜索规则名称/备注）+ 状态下拉（全部/启用/停用）+ 「搜索」；右侧「批量发券」「新增」「刷新」。
   - 主区表格：规则名称、使用门槛（满 ¥）、减免金额（减 ¥）、有效天数、已发未用张数、状态、备注、操作（编辑 / 批量发券 / 删除）；支持双击编辑与右键菜单。
   - 底部智能 `PaginationBar` + 顶部浮动 `FeedbackBanner`。
2. **「营销管理 → 营销作战看板」（`MarketingBoardPage`）**：
   - 顶部筛选条：快捷时间按钮（今天 / 近 7 天 / 近 30 天 / 本月）+ 起止日期 `AppDatePicker` + 「刷新报表」+ 汇总 KPI 条（区间总净销售额、总净售出件数、动销商品数、品类数）。
   - 中部 2×2 网格（1:1 对应旧版 `marketing.vue`）：
     - 左上：品类销售额占比结构（占比条 + 百分比 + 金额）；
     - 右上：Top 50 门店畅销爆品榜单（复选框限选 5 个 + 排名 + 商品名 + 净售出件数 + 拉动营业额）；
     - 左下：门店品类创收排行榜（排名 + 品类名称 + 售出件数 + 拉动营业额）；
     - 右下：单品生命周期动销趋势对比（勾选上方商品后实时绘制原生多色折线图与图例）。

---

## 三、待用户确认事项（确认后立即开始 R3.7 编码）

1. **满减券规则删除守卫**（推荐 **A**）：
   - **A（推荐）**：若某满减券规则已关联历史发券记录（`member_coupon` 存在引用），禁止物理删除，提示管理员改用「停用」以保护历史订单与会员卡包引用完整性；无引用的规则允许直接删除。
   - **B**：允许物理删除，即使已有发券记录也直接删规则（可能导致历史券显示“未知规则”）。
2. **UAT 演示数据补齐**（推荐 **A**）：
   - **A（推荐）**：在 `UatDemoDataSeeder` 中幂等补充 4～6 笔历史已支付测试销售单（分布在近 15 天内、覆盖不同品类与商品），以便您打开「营销作战看板」时无需手工先刷几十单即可直接看到真实的品类占比、Top 50 爆品榜与多日动销折线趋势（同时也会让 R3.8 财务报表有真实数据底座）。
   - **B**：不预置演示销售单，保持空白等人工收银后再看报表。
