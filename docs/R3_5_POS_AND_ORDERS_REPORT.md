# R3.5 普通收银、订单与退款整合阶段报告

- **阶段编号**：R3.5（普通收银、订单与退款，路径 A：已有 P3 交易引擎复验 + 后台工作区整合）
- **当前状态**：`R3_5_READY_FOR_USER_ACCEPTANCE`
- **日期**：2026-12-23
- **遵守契约**：`docs/UI_TERMINOLOGY_AND_CONTRACT.md`（C-01～C-15）、`docs/P3_POS_CHECKOUT_MAPPING.md`（D-027 / D-028）

---

## 一、本阶段交付范围

1. **后台「营销管理 → 销售单据」（新增原生工作区页 `SalesOrderPage`）**
   - 替换原占位页，完整接入 `OrderQueryService`、`OrderRefundService` 与 `ReceiptPrintCoordinator`（全部在独立管理员作用域 `BeginAdminScope()` 内执行）。
   - 顶部 4 张汇总 KPI 卡（当前筛选单数、实付总额、已支付单数、含退款单数）+ 单行紧凑工具栏（统一模糊搜索订单号/会员/退款原因 + 中文状态下拉 + `AppDatePicker` 起止日期 + 刷新）。
   - 订单状态全面中文化（`已支付`/`部分退款`/`已退款`/`已取消` 彩色胶囊标签），空值留空（C-07）。
   - 支持行内操作（`详情` / `整单退款` / `部分退款` / `重打`）与全局 **C-11 双击查看订单详情 + 右键星云快捷菜单**；重打小票严格遵循旧版规范不开钱箱。
2. **订单详情与退款弹窗星云化升级（C-12）**
   - 新增 **`OrderDetailWindow`**（替代原 `MessageBox` 文本提示）：订单概要卡 + 中文状态标签 + 商品明细表 + 支付构成表 + 「重打小票」「关闭」，同步应用于后台「销售单据」与前台收银台「销售单」快捷入口。
   - 升级 **`RefundReasonDialog`** 与 **`PartialRefundDialog`** 为统一星云圆角卡片与按钮样式。
3. **前台收银台（`PosCheckoutWindow`）联动闭环**
   - 结合持久 UAT 演示库 `nexpos-uat`（7 件商品含套餐与价格矩阵、5 位带品牌等级会员、已入库库存），支持直接端到端验证：扫码加购 → 选会员自动享品牌价/券 → 组合支付找零结算 → 自动扣库写 `SALE` 流水 → 后台「销售单据」实时查单 → 整单/部分退款回库回资产写 `RETURN` 流水。

---

## 二、验证与实机结果

- **Release 编译**：`dotnet build NexPOS.sln -c Release -m:1 --no-restore` → **0 警告 0 错误**。
- **全量自动化测试**：`dotnet test NexPOS.sln -c Release --no-build --filter "Category!=RealBackup"` → **180/180 通过**（Domain 72 / Desktop 58 / Integration 50）。
- **统一自包含发布**：`D:\30_Data\WanxiangPOS-Dev\test\nexpos-publish\NexPOS.exe`。
- **隔离冒烟与实机截图**：`SmokeExit=0`、`CaptureExit=0`，已视觉核验 `16-admin-sales-orders.png`。

---

## 三、R3.5 人工验收清单

- [ ] **前台收银全闭环**：在 `nexpos-uat` 中登录 `admin` / `123` 进入收银台，扫码/录入条码（如 `6901001`、`6902001`、`6909001`）加购，测试绑定会员（如林清韵 13800138001）后自动套用品牌会员价与券额，完成现金/组合支付找零结算。
- [ ] **挂单与取单**：测试挂单保存、清空购物车、取单恢复（含会员快照）。
- [ ] **后台销售单据查询**：二次验证进入后台「营销管理 → 销售单据」，核对刚结算的订单实时显示、KPI 汇总准确、状态为中文标签、关键词/状态/日期筛选正常。
- [ ] **星云订单详情与重打小票**：双击订单行或点击「详情」打开 `OrderDetailWindow`，核对商品明细与支付构成；点击「重打小票」确认不触发开钱箱。
- [ ] **部分退款与整单退款**：测试部分退货（校验退货数量上限 + 录入退款原因）与整单全额退款，确认退款后订单状态更新为「部分退款」/「已退款」，且「库存流水」出现对应 `RETURN` 回库流水。
- [ ] **权限隔离**：无 `order.return` 权限的后台账号不可执行整单/部分退款操作。

---

## 四、R3.5 实机缺陷修复与 1:1 补齐（2026-12-23）

1. **修复点击「收款」闪退崩溃（根因修复）**：`CheckoutDialog.xaml` 中 `ManualDeductBox` 的 `TextChanged` 在 XAML 构造阶段早于 `TotalPaidText` / `ChangeText` 触发导致 `NullReferenceException`；已加 `_ready` 初始化守卫，将 `CheckoutDialog` 全面升级为星云风格（中文支付方式下拉 + 实收/找零实时联动），并在 `R30GlobalUiFrameworkTests` 补充大额构造回归断言；同时为 `PosCheckoutWindow.OnCheckout` 增加外层异常兜底与焦点数量框提交。
2. **修复收银台修改数量后金额不刷新/卡顿**：修复 `OnQtyLostFocus` 因 `TwoWay` 绑定先行写入导致跳过 `RefreshCart()` / `ScheduleTrial()` 的缺陷，新增 `OnQtyTextChanged` 实时联动小计与防抖试算，并补齐收银购物车单元格垂直居中。
3. **挂单取消阻塞确认弹窗**：挂单直接落盘清空购物车并更新挂单角标，改用顶部居中浮动 `FeedbackBanner` 非阻塞提示。
4. **销售单据 1:1 对齐旧版 `oms/order/index.vue`**：补齐「今天 / 近 7 天 / 近 30 天 / 本月 / 全部」快捷时间切换，汇总 KPI 与列表列对齐旧版「销售额（实付）/ 成本 / 利润 / 订单数」。
