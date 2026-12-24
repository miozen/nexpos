# NexPOS — R3.7 营销与满减券规则阶段交付报告

- **阶段状态**：`R3_7_READY_FOR_USER_ACCEPTANCE`
- **完成日期**：2026-12-24
- **适用分支**：`dev`（本地提交，待人工验收通过后推送）
- **决策依据**：`docs/R3_7_MARKETING_AND_COUPONS_MAPPING.md`、`docs/MIGRATION_CONTRACT.md` §9.12、**D-02**、**D-035**

---

## 一、本轮实施范围与核心交付

### 1. 应用层核心服务（`MarketingCouponService`）
- **满减券规则 CRUD（复用 `coupon_rule` 表，零破坏性迁移）**：
  - `ListCouponRulesAsync`：按名称/备注模糊搜索 + 状态筛选，实时聚合各规则的「在途未用张数」与累计发券数。
  - `SaveCouponRuleAsync`：严格执行 **D-02** 校验（`0 < 减免金额 <= 使用门槛`）。
  - `DeleteCouponRuleAsync`：按用户确认选项 A 实现**引用删除守卫**——存在历史 `member_coupon` 引用时禁止物理删除并提示改用「停用」，无引用规则允许直接删除。
- **批量发券召回（1:1 对齐旧版 `BatchIssueVoucherDTO`）**：
  - `BatchIssueVouchersAsync`：事务内按批号 `MI{yyyyMMdd}{seq:D4}` 为选定会员批量写入 `member_coupon`（含 `source_order_no` 支持 D-05 追溯）并记录 `member_log`（`VOUCHER / ISSUE` 活动发放）。
- **收银台可用卡包聚合（1:1 对齐旧版 `GET /pos/couponRule/memberCoupons/{memberId}`）**：
  - `GetMemberAvailableCouponsAsync`：按 `ruleId` 聚合会员全部 `UNUSED` 满减券张数及门槛/减免金额，为 R3.5 前台收银台终极收口做好后端直连准备。
- **营销作战看板分析（1:1 对齐旧版 `marketing.vue` 口径）**：
  - `GetMarketingBoardAsync` & `GetGoodsTrendAsync`：基于真实 `sales_order` / `sales_order_item`，剔除全退/作废订单并按 `quantity - returnQuantity` 计算净售出件数与净销售额，输出品类销售额占比、Top 50 门店畅销爆品榜、门店品类创收排行榜及最多 5 个单品的多日动销趋势序列。

### 2. 星云蓝紫后台 UI（严格遵循 C-01～C-15 与 `NebulaConfirmDialog`）
- **「营销管理 → 满减券规则」（`CouponRulePage` + `CouponRuleEditorWindow` + `BatchIssueVoucherWindow`）**：
  - 单行紧凑工具栏、双击编辑、右键快捷菜单、`NebulaConfirmDialog` 删除确认，支持一键「批量发券」。
- **「会员管理 → 会员状态」（`MemberStatusPage`）**：
  - 移除 R3.7 占位提示，正式接通「批量发券召回」按钮，自动预勾选当前沉睡会员列表一键发券。
- **「营销管理 → 营销作战看板」（`MarketingBoardPage`）**：
  - 顶部快捷日期（今天/近7天/近30天/本月）+ 自定义日期 + 4 格 KPI 汇总带 + 2×2 四宫格（品类占比可视化进度条、Top 50 爆品榜限选 5 个、品类创收榜、纯 WPF 原生矢量多系列折线趋势画布与悬停提示）。
- **UAT 演示销售单补齐（选项 A）**：
  - `UatDemoDataSeeder` 幂等预置 6 笔近 15 天已支付测试销售单，开箱即可验证看板图表与趋势折线。

---

## 二、验证与实机截图结果

- **Release 全量构建**：`dotnet build NexPOS.sln -c Release -m:1 --no-restore` → **0 警告 / 0 错误**。
- **全量自动化测试**：`dotnet test NexPOS.sln -c Release --no-build --filter "Category!=RealBackup"` → **188/188 全部通过**（Domain 72 / Desktop 58 / Integration 58，含新增 3 项 `R37MarketingAndCouponsTests` 及 `CouponRuleEditorWindow`/`BatchIssueVoucherWindow` STA 构造回归断言）。
- **自包含发布与持久 UAT 库升级**：发布至 `D:\30_Data\WanxiangPOS-Dev\test\nexpos-publish\NexPOS.exe`，持久演示库 `D:\30_Data\WanxiangPOS-Dev\test\nexpos-uat` 已平滑补齐 6 笔演示销售单（ExitCode=0）。
- **实机视觉查验**：已查验 `20-admin-coupon-rules.png`、`21-admin-marketing-board.png`、`11-admin-member-status.png` 并顺手修正看板卡片标题右侧对齐。

---

## 三、R3.7 人工验收清单（待用户实测签字）

启动命令（账号 `admin`，密码 `123`）：
```powershell
D:\30_Data\WanxiangPOS-Dev\test\nexpos-publish\NexPOS.exe --data-dir "D:\30_Data\WanxiangPOS-Dev\test\nexpos-uat"
```

- [ ] **满减券规则 CRUD 与 D-02 校验**：在「营销管理 → 满减券规则」新增规则（测试减免 > 门槛被正确拦截）、双击编辑、右键删除（测试已发券规则被删除守卫拦截并提示停用，新建未发券规则可直接删除）。
- [ ] **批量发券与流水记录**：点击「批量发券」勾选多位会员发券，确认弹出星云确认窗；发券后到「会员档案」「资金流水」核对满减券张数增加且记录「活动发放」中文流水。
- [ ] **沉睡会员召回联动**：在「会员管理 → 会员状态」点击右上角「批量发券召回」，确认弹出批量发券窗且默认填入沉睡召回备注。
- [ ] **营销作战看板**：打开「营销管理 → 营销作战看板」，确认 KPI、品类销售额占比条、Top 50 爆品榜、品类创收榜与右下角多日折线图均正常渲染；测试切换「近7天 / 近30天 / 本月」与勾选/取消勾选商品（最多 5 个）实时刷新折线图。
