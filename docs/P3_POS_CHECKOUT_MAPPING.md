# P3 普通收银交易闭环 —— 1:1 迁移对比清单（已裁决）

> 状态：**用户已于 2026-12-02 按 D-027 逐项裁决 9 项待确认事项，清单已获确认，进入编码阶段。**
> 第 8 节裁决中，第 5 项"退款原因字段"为新版新增字段（获许可的产品变更，与旧版差异），其余按旧版完整复刻或既定技术适配执行。
> 依据：`docs/DECISIONS.md` D-010（外设/副屏/云同步继承原则）、D-011/D-013（P3 统一计价、预留 P4 接入、严禁两套计价体系）、D-012（D-01/02/04/05 修复、D-03 保留）、D-016（定点精度与持久性）、D-025（1:1 限定后端业务功能，UI 按 WPF 统一风格）、D-026（完整迁移优先、修正另立清单）。
> 旧版来源全程只读：`D:\20_Projects\wanxiang-pos\money-pos`（Java 后端 v1.0.14 源码基线）、`money-pos-web`（Vue 前端）；真实备份 `MoneyPOS_备份_1796038956129.zip`（V1.0.29 Schema），导出只读 SQL 副本 `D:\30_Data\WanxiangPOS-Dev\test\member-review\money_pos.sql`（不在 Git 仓库内）。
> 核查标记：【事实】= 源码/DDL/备份直接核实；【核查中】= 只读核查进行中，返回后精修；【待确认】= 需用户裁决的差异或未决事项。
> 路径前缀（后端核查）：`BIZ` = `money-pos/qk-money-app/money-app-biz/src/main/java/com/money/`，`API` = `money-pos/qk-money-app/money-app-api/src/main/java/com/money/`，`WEB` = `money-pos-web/src/`。

---

## 0. 阶段判断与前置结论

用户于 2026-12-02 明确"P2 已完成的话可以启动 P3"。按 `docs/CURRENT_PLAN.md`，P3 前置依赖 P2 已完整收口，条件成立。本轮按 D-022 先做旧版只读核查并产出对比清单；**本轮不编码**。清单经用户裁决后进入实现。

P3 架构红线（D-011/D-013/D-015）：构建 `PosCalculationEngine`、`CheckoutOrchestrator`、`OrderRefundService` 必须沿用旧版成熟边界，**预留 P4 会员资产与权益接入点，严禁建设两套独立计价体系**。

---

## 1. 真实备份事实核对（P3 相关表）

【事实】备份中 P3 直接相关表及约束（v1.0.14 备份 / V1.0.29 Schema）：

| 表 | 行数/序列 | 关键字段与约束 | 与 P3 的关系 |
| --- | --- | --- | --- |
| `oms_order` | — | `order_no`(uk_order_no)、`request_no`(uk_order_request_no 唯一)、`member`/`member_id`、`status`、`cost_amount`/`total_amount`/`pay_amount`/`final_sales_amount` 均 DECIMAL(10,2)、`use_voucher_amount`/`manual_discount_amount`/`privilege_amount`/`actual_coupon_deduct`/`waived_coupon_amount` DECIMAL(10,2)、`payment_time`/`completion_time`、`tenant_id` | 订单主表，核心迁移表 |
| `oms_order_detail` | — | `order_no`(idx)、`goods_id`/`goods_barcode`/`goods_name`、`goods_price`/`sale_price`/`purchase_price`/`vip_price`/`coupon` DECIMAL(10,2)、`quantity`/`return_quantity` int、`brand_id`/`category_id`/`category_name` 快照 | 订单明细，退货按 `return_quantity` |
| `oms_order_pay` | AUTO_INCREMENT=2250 | `pay_method_code`/`pay_method_name`/`pay_tag`、`original_amount`/`net_amount`/`change_allocated`/`pay_amount` DECIMAL(10,2) | 组合支付明细；D-01 找零缺陷就在此表 |
| `oms_order_log` | — | `order_id`(idx_order_id_time)、`description` | 订单操作日志 |
| `oms_refund_idempotent` | — | 主键 `(req_id, biz_type)`、`tenant_id`、`create_time` | 退款防重幂等；D-012 确认单店下去掉 `tenant_id` 拆分复杂度 |
| `trade_business_document_sequence` | AUTO_INCREMENT=389 | `document_prefix`、`business_date char(8)`、`sequence_value`、`uk_trade_document_sequence(tenant_id, document_prefix, business_date)` | 交易单据日序列（单号来源）；实测 `document_prefix` 仅 `REQ` |
| `gms_inventory_doc` / `_item` | — | `doc_no` 唯一、`doc_type`（`SALE_OUT`/`RETURN`）、`change_qty`、`cost_price`、`pre_stock`/`after_stock` | 销售扣库/退款回库流水；P2.3 已建 `inventory_doc`，P3 复用不另起 |
| `gms_member_transaction` | 空表 | `type`（`RECHARGE/CONSUME/REFUND/IMPORT`）、`amount`/`balance_after` DECIMAL(10,2)、`order_no` | 会员资金流水；P3 收银写 `CONSUME`、退款写 `REFUND`，P4 充值红冲复用 |

【事实】`oms_order.status` 实测分布（只读统计）：`PAID 2209`、`REFUNDED 16`、`PARTIAL_REFUNDED 5`；`RETURN/DONE/CLOSED/UNPAID/CANCELLED/PARTIAL` 均为 0。字典 `sys_dict_detail` 中 `orderStatus`: `PARTIAL_REFUNDED=部分退货`、`REFUNDED=已退单`，另有早期两条写在 **`OrderStatus`（大写 O）** 下：`PAID=已支付`、`RETURN=已退单`——字典键大小写不一致是既有事实，须保留或确认统一。

【事实】`oms_order_pay.pay_tag` 实测全集：`NONGXIN/WECHAT/ALIPAY/ABC/WEIDIAN`；`pay_method_code` 仅 `BALANCE/AGGREGATE/CASH`；字典 `pos_payment_method` 同三项，`paySubTag` 同五项。

【事实】`oms_order_log.description` 存 JSON，实测**只有 `SETTLE_SUCCESS`**（含 `payMethods`/`finalPay`/`totalPaid`/`change`），未见退款动作日志，尽管后端退款代码有写日志分支。

【事实】备份中**未发现任何挂单/暂存/购物车数据表**（无 `hang_*` / `suspend_*` / `park_*` / `temp_*` / `cart_*` 表）。后端核查确认：购物车为前端内存状态（`WEB/views/pos/hooks/usePosStore.js:9` `cartList`），挂单为浏览器本地存储（`WEB/views/pos/index.vue:313-315,328` `localStorage["pos_suspended_orders"]`，`:399-425` 挂起/取回）。**旧版购物车与挂单均无后端持久化**。

【事实】P4/P5 权益相关表已存在但业务留后续切片：`oms_member_amount_pickup(_item)`、`oms_member_quantity_pickup(_item)`、`oms_member_target_receipt(_pay)`、`oms_member_amount_receipt(_pay)`、`oms_member_target_sale_contribution`、`oms_daily_summary`。P3 只读复用，不提前实现。

【事实】P2.4 已创建最小兼容表 `sales_order`(id/order_no/member_id/status/create_time)、`sales_order_item`(id/order_no/goods_id/goods_name/quantity/return_quantity)，仅 5/6 列。P3 必须在此结构上**扩展**为完整交易字段，不另起第二套订单口径（D-026 第 3 条）。

---

## 2. 范围与边界

| # | 旧版功能 | 新版计划 | 差异与依据 | 状态 |
| --- | --- | --- | --- | --- |
| 1 | 收银工作台购物车：加购/改数量/删除/清空（纯前端状态） | 纳入 P3（WPF 进程内购物车状态） | 后端无购物车接口；按 D-010 保持前端状态语义，300ms 防抖试算 | 已确认（D-027） |
| 2 | 统一计价 `PosCalculationEngine` | 纳入 P3 | 唯一计价入口，P4 复用，不建第二套 | 已确认（D-027） |
| 3 | 试算（不落库）/正式结算（建单） | 纳入 P3 | 均走同一计价入口 | 已确认（D-027） |
| 4 | 支付归一化与找零 | 纳入 P3 | 按 D-012 修复 D-01（找零被覆盖） | 已确认（D-027） |
| 5 | 订单主/明细/支付/日志持久化 | 纳入 P3 | 定点整数 scale=2，保留历史主键/单号入口 | 已确认（D-027） |
| 6 | 整单退/部分退 + 退款幂等 | 纳入 P3 | 按 D-012 保留 D-03 退款规则；幂等防重拒绝 | 已确认（D-027） |
| 7 | 小票打印与钱箱 | 纳入 P3 | Windows 打印队列 RAW ESC/POS；真机验收延后 | 已确认（D-027） |
| 8 | 客显副屏状态机 | 纳入 P3 | WPF 第二窗口 + 进程内状态同步（D-010） | 已确认（D-027） |
| 9 | 扫码枪防抖缓冲 | 纳入 P3 | 兼容键盘模拟输入 50ms 防抖 + Enter 结算语义（D-010） | 已确认（D-027） |
| 10 | 挂单（纯前端 `localStorage`，无后端表） | 纳入 P3（WPF 本地持久化） | 旧版为浏览器本地存储；新版落本地数据目录，行为 1:1 | 已确认（D-027） |
| 11 | 延迟提货结算（QUANTITY 权益提货） | **纳入 P4**（P3 仅留接入边界） | 旧版 `/pos/deferred-quantity/settle` 属权益域；用户裁决纳入 P4，P3 不做用例与界面 | 已确认（D-027 #8） |
| 12 | 会员资产/券/储值/权益购买与提货（QUANTITY/AMOUNT/TARGET） | 不纳入 P3，留 P4 | 正式计划边界；P3 只预留接入接口与最小兼容表 | 已确认（D-011/D-026） |
| 13 | 整单满减券、充值红冲、云同步 Outbox 发布端 | 不纳入 P3，留 P4/P5 | 正式计划边界；P3 计价引擎预留券槽位 | 已确认（D-011/D-012） |

---

## 3. 数据库表与字段映射（旧版 → 新版）

> 新版落库统一按字段精度定点整数：`decimal(10,2)` → INTEGER ×100（`PosMath`, scale=2），时间 DATETIME → TEXT；去除 `tenant_id`（D-013）；保留历史 bigint 主键入口（`Restore` 工厂，供 P6 导入）。
> 以下"新版实现"列为**计划落点**，未编码；核准后再建增量迁移。

| 旧版表.字段 | 类型/语义 | 新版计划落点 | 差异与依据 |
| --- | --- | --- | --- |
| `oms_order.order_no` | varchar(32) 唯一 | `sales_order.order_no`（扩展） | 单号 = 前缀 + `yyyyMMddHHmmss` + 4 位日序号；前缀 `REQ`（`QDP` 为权益单） |
| `oms_order.request_no` | varchar(64) 唯一 uk | `sales_order.request_no` + 唯一索引 | 结算幂等回放键；前端 reqId = `REQ` + `yyyyMMddHHmmssSSS`（17 位） |
| `oms_order.member` / `member_id` | 会员名快照 / id | 同名字段 | 会员绑定，P4 权益接入点 |
| `oms_order.vip` | tinyint vip 单 | 同名字段 | 保留 |
| `oms_order.status` | varchar(32) 状态机 | 同名字段 + 状态常量 | 枚举 `UNPAID/PAID/PARTIAL_REFUNDED/REFUNDED/CLOSED`，历史码 `RETURN`（API/constant/OrderStatusEnum.java:9-27） |
| `oms_order.cost_amount`/`total_amount`/`pay_amount`/`final_sales_amount` | DECIMAL(10,2) | INTEGER ×100 | 定点整数，AwayFromZero（D-016） |
| `oms_order.retail_amount`/`member_amount`/`privilege_amount` | 吊牌价/会员价基准/特权原值 | 同名字段 ×100 | 计价语义完整保留 |
| `oms_order.actual_coupon_deduct`/`waived_coupon_amount` | 真实核销/店铺免收 | 同名字段 ×100 | D-04 券开关一致性 |
| `oms_order.use_voucher_amount`/`manual_discount_amount` | 满减券抵扣/整单优惠 | 同名字段 ×100 | D-02 边界；D-03 保留不清零规则 |
| `oms_order.contact`/省市区/地址 | 配送信息 | 保留字段 | 旧版字段保留（即便普通收银可能不用） |
| `oms_order.payment_time`/`completion_time` | DATETIME | TEXT | 保留 |
| `oms_order_detail.*_price`/`coupon` | DECIMAL(10,2) 价格快照 | INTEGER ×100 | 逐字段 1:1；`coupon` 只写单品真实核销额 |
| `oms_order_detail.quantity`/`return_quantity` | int/int | INTEGER | 退货数量 |
| `oms_order_detail.brand_id`/`category_id`/`category_name` | 报表冗余快照 | 保留 | 报表提速用途，保留 |
| `oms_order_pay.pay_method_code`/`pay_method_name`/`pay_tag` | 支付方式 | 同名字段 + 枚举 | `CASH(true,false)`/`BALANCE(false,true)`/`AGGREGATE(false,false)`（API/constant/PayMethodEnum.java:14-32） |
| `oms_order_pay.original_amount`/`net_amount`/`change_allocated`/`pay_amount` | DECIMAL(10,2) | INTEGER ×100 | **D-01 修复重点**：净入账与找零不可被覆盖 |
| `oms_order_log` | 操作日志 | 建订单日志表 | 完整保留 |
| `oms_order` 退款原因字段 | **不存在** | 不新增（如新增须用户裁决） | 全库 `oms_order`/`oms_order_detail`/字典均无"退款原因"字段；旧版退款不采集原因（D-026 完整复刻，不自行加字段） |
| `oms_refund_idempotent(req_id,biz_type)` | 退款幂等 | 同名表，去掉 `tenant_id` | D-012 单店化；防重拒绝语义 |
| `trade_business_document_sequence` | 日序列 | 建序列表，去掉 `tenant_id` | 单号来源；单店化 |

---

## 4. 后端业务行为对比（1:1 强制项）

### 4.1 统一计价引擎 `PosCalculationEngine`

【事实】旧版 `BIZ/feature/trade/application/support/PosCalculationEngine.java`：
- `:48-58` 固定顺序：`initContext` → `calculateBasePrices` → `dispatchSettlementTrack` → `calculateMarketingDeduct` → `formatScale`；空 items 返回空 `PricingResult`。
- `:40-46` `calculate()` 强制库存校验；`calculateWithoutStockCheck()` 仅跳过 `:84-86` 库存拦截。
- `:67-72` 一次性批量取商品快照与权益快照（含 `memberBrandLevels`、`voucherRule`）。
- `:94-104` 会员价按 `brandId→levelCode` 取 `levelPrices`；配价 <0 抛"会员价配置异常"；取 `levelCoupons` 作单品券额。
- `:106-110` 会员价高于零售价强制回落为零售价（防倒挂，仅 WARN）。
- `:112-117` 小计：`subTotalRetail=原价×qty`、`subTotalMember=实时价×qty`、`subTotalPrivilege=零售-会员`、`itemTotalCost=成本价×qty`、`subTotalCoupon=单品券额×qty`。
- `:119-128` 券额封顶：`coupon ≤ privilege` 且 `≥0`；`waiveCoupon=true` 时归零。
- `:142-151` 汇总 retail/member/privilege/cost/券额；仅 `isDiscountParticipable==1` 计入 `participatingAmount`（满减门槛口径）。
- `:155-164` `actualCouponDeduct=单品券额合计`；`waivedCouponAmount=max(0, privilege-coupon)`（永不为负）。
- `:167-175` 满减：`thresholdAmount×张数 ≤ participatingAmount`，不足抛 `COUPON_NOT_ENOUGH`；抵扣 `discountAmount×张数`。
- `:178-181` 手工优惠上限 `memberAmount - voucherDeduct`，超出抛 `POS_MANUAL_DISCOUNT_EXCEED`。
- `:183-187` `finalPay = memberAmount - voucherDeduct - manualDeduct`，负数兜底 0。
- `:190-199` 8 个金额字段统一 `setScale(2, HALF_UP)`，**中间步骤不舍入**。
- 套餐：**引擎内无套餐公式**；`isCombo` 仅用于库存扣减链路（CheckoutInventoryService.java:38、GoodsStockFacade.java:54）。

| # | 旧版行为 | 新版实现 | 差异与依据 | 状态 |
| --- | --- | --- | --- | --- |
| 1 | 五步固定顺序与每项公式、空 items 处理 | `PosCalculationEngine`（Domain/Application）逐项对齐 | 无差异，禁止精简/合并 | 已确认（D-027） |
| 2 | `HALF_UP` 舍入、scale=2、中间不舍入 | C# `MidpointRounding.AwayFromZero`、定点 ×100，仅最终格式化舍入 | 技术栈必要适配，业务结果一致（D-016） | 已确认（D-027） |
| 3 | 会员价按品牌等级取价、倒挂回落、券封顶归零、免券归零 | 逐项复刻 | 无差异 | 已确认（D-027） |
| 4 | 满减门槛/线性抵扣/手工优惠上限 | 逐项复刻；D-02 边界按 D-012 修复 | D-02 修复已获许可 | 已确认（D-027） |
| 5 | 库存强校验（试算/正式）与 `calculateWithoutStockCheck` 分支 | 保留两种调用语义 | 无差异 | 已确认（D-027） |
| 6 | 券槽位、会员资产接入点 | 预留 `MemberAssetFacade` 接口，P4 复用 | 架构红线，不建第二套计价（D-013） | 已确认（D-027） |

### 4.2 结算编排与幂等 `CheckoutOrchestrator`

【事实】`BIZ/feature/trade/application/checkout/CheckoutOrchestrator.java`：
- `:41-44` `orchestrate()` 带 `@Transactional(rollbackFor=Exception.class)`；`:47` 关闭自动目标贡献；`:50-53` 延迟提货走 `orchestrateDeferredQuantity`。
- `:61-67` 幂等闸口：命中已存在订单则加载订单+支付并直接返回原快照。
- `:69-95` 正式流水线严格顺序：校验 → 计价 → 支付预处理 → 建单 → 扣库存（或授权益）→ 扣资产 → 落支付流水 → 审计日志 → 目标贡献 → 组装结果。
- `:84` 扣库存 → `:88` 扣会员资产 → `:90` 写支付流水，均在建单 `:80` 之后、同一事务内。
- `:98-111` 延迟提货不扣实物库存，逐明细授予 `QuantityGrant`，`requestNo=orderNo+"-RIGHT-"+detailId`。
- `:113-148` 审计日志含 `action=SETTLE_SUCCESS`、支付方式去重串、`totalPaid/change/net`。
- `CheckoutOrderService.java:37-51` 幂等查找先按 `request_no=reqId`，兼容回退 `order_no=reqId`（历史单）；`:58` 前缀 `reqId.startsWith("QDP")?"QDP":"REQ"`；`:64-80` `totalAmount=retailAmount`、`payAmount=finalPayAmount`、状态直接 `PAID`；`:85-99` `sum(payments.payAmount)<finalPay` 抛 `POS_PAYMENT_NOT_ENOUGH`；`:121-149` 明细写入。
- `BusinessDocumentNoGenerator.java:15-27` 单号 = `前缀 + yyyyMMddHHmmss + %04d日序号`（1–9999，越界报错）；序列表按 `(document_prefix, business_date)` 原子自增（`FOR UPDATE`）。
- 试算 `/pos/trial`（`PosController.java:173-178`）纯计算不落库；正式 `/pos/settleAccounts`（`:68-73`）→ 编排器。

| # | 旧版行为 | 新版实现 | 差异与依据 | 状态 |
| --- | --- | --- | --- | --- |
| 7 | 单号 = 前缀 + 时间戳 + 4 位日序号，原子自增 | 建日序列表 + 单号生成 | 去掉 `tenant_id`，单店化 | 已确认（D-027） |
| 8 | 结算按 `request_no` 幂等成功回放（含 `order_no` 回退兼容） | `CheckoutOrchestrator` 同等语义 | 无差异 | 已确认（D-027） |
| 9 | 扣库存 CAS、扣资产、落支付流水的同事务顺序 | 短事务 + 原子条件更新（D-016） | 技术适配，业务等价 | 已确认（D-027） |
| 10 | 重复 reqId 由 DB 唯一键兜底 | 唯一索引 + 应用捕获 | 无差异 | 已确认（D-027） |
| 11 | 审计日志 `SETTLE_SUCCESS` 含支付方式串与 totalPaid/change/net | 建订单日志表保留 | 无差异 | 已确认（D-027） |

### 4.3 支付归一化、组合支付与找零（D-01 修复）

【事实】
- `API/constant/PayMethodEnum.java:14-32` → `CASH(true,false)`、`BALANCE(false,true)`、`AGGREGATE(false,false)`；`fromCode` 大小写不敏感，未知返回 null。
- `CheckoutValidationService.java:56-79` → 未知支付方式拒绝；`AGGREGATE` 必带 `payTag`，非聚合禁带 `payTag`；资产支付必须会员；无 >0 支付项拒绝。
- **路径 A（正确找零）** `CheckoutPricingService.java:55-106`：过滤 `payAmount<=0`、按 `isAllowChange` 标记现金；`totalPaid<finalPay` 报错、非现金超额报套现风险；`change=totalPaid-finalPay`；按现金项顺序分摊找零；全部 `HALF_UP` 2 位。
- **路径 B（覆写源）** `CheckoutPaymentService.java:33-71`：支付方式 `trim().toUpperCase()`、空值落 `UNKNOWN`；每项 `net=payAmount`、`change=ZERO`；`:70` 写回 `context.paymentResult`。
- **D-01 真实行为**：`CheckoutOrchestrator.java:74` 先经路径 A 放入带找零的 `paymentResult`，`:78` 紧接 `preProcessPayments` 以全零找零结果整体覆盖；`buildFinalResult`（`:159-163`）与 `handlePayment`（`:110-137`）均用被覆盖结果 → 正式结算 `changeAmount=0`、流水 `change_allocated=0`；幂等回放从库重建也是 0。

| # | 旧版行为 | 新版实现 | 差异与依据 | 状态 |
| --- | --- | --- | --- | --- |
| 12 | 现金溢付找零被覆盖（缺陷） | 合并支付规范化与找零分摊为**单一原子步骤**，严禁覆盖找零 | **D-012 已许可修复** | 已确认（D-027） |
| 13 | 非现金超额拦截、找零仅归现金、组合支付多笔 cash/balance/aggregate | 保留拦截与分摊，找零只分配到现金行 | 无差异 | 已确认（D-027） |
| 14 | 支付方式风控（AGGREGATE 必带 payTag、资产支付必会员） | 逐项复刻 | 无差异 | 已确认（D-027） |
| 15 | 支付名称解析（paySubTag 字典 → pos_payment_method → 兜底"其他渠道(code)"） | 保留三级兜底 | 无差异 | 已确认（D-027） |

### 4.4 退款规则（D-03 保留）

【事实】`BIZ/feature/trade/application/refund/OmsOrderRefundServiceImpl.java`：
- `:48-79` 整单退：幂等键 `("FULL_REFUND")` → 状态校验 → 行级锁（`status!=REFUNDED`）→ `updateRefundStatusToFull` → 全量库存回补 → 资产回退 → 目标单标记待复核 → 日志。
- `:81-129` 部分退：幂等键 `("PARTIAL_REFUND")` → 状态校验 → 明细归属校验 → 金额推演（`:96-109`，`unitCoupon=detail.coupon/qty`，4 位 HALF_UP；免券单强制 0）→ 库存回补 → `applyPartialRefund` → 资产回退 → `:122` 检查升级全退 → 日志。
- `RefundStateGuard.java:29-47` 写 `oms_refund_idempotent`，主键冲突抛 `POS_REFUND_REPEAT`；`:52-62` 仅 `PAID`/`PARTIAL_REFUNDED` 可退。
- **D-03 真实行为**：`mapper/OmsOrderMapper.java:41-45` `checkAndUpgradeToFullRefund` 仅在 `sum(quantity)=sum(return_quantity)` 时 `SET status='REFUNDED'`，**不清零任何金额字段**；对比 `:29-39` 的整单退会清零 7 个金额字段。部分退逐笔升级为整单退后订单残留部分退后的金额。
- 退款错误码（`API/constant/BizErrorStatus.java:23-27`）：`20008 POS_REFUND_NOT_FOUND`、`20009 POS_REFUND_REPEAT`、`20010 POS_REFUND_QTY_INVALID`、`20011 POS_REFUND_STATUS_INVALID`。

| # | 旧版行为 | 新版实现 | 差异与依据 | 状态 |
| --- | --- | --- | --- | --- |
| 16 | 部分退按明细成交价扣减金额字段，`unitCoupon=detail.coupon/qty` 4 位 HALF_UP | 逐项复刻 | 无差异 | 已确认（D-027） |
| 17 | 部分退升级整单退不引入整单优惠分摊、不清零优惠字段 | 完整保留旧版规则 | **D-012 已确认保留，不改** | 已确认（D-027） |
| 18 | 退款幂等防重拒绝 + 状态守卫（仅 PAID/PARTIAL_REFUNDED 可退）+ 行级锁 | `OrderRefundService` + 幂等表 | D-012 保留退款规则；去掉 `tenant_id` | 已确认（D-027） |
| 19 | 退款错误码 20008~20011 | `BizErrorCode` 扩展同名码 | 新增 P3/P4 错误码 | 已确认（D-027） |
| 20 | 整单退资产回补含恢复满减券与余额支付并增加取消次数，部分退 `increaseCancelTimes=false` | 触发点保留，P4 接入资产 | 无差异 | 已确认（D-027） |

### 4.5 小票打印与钱箱

【事实】`BIZ/service/printer/PosPrinterService.java`：
- `:40-54` `printReceipt(orderVO, openDrawerForCashPayment)`：配置取 `sysPrintConfig.id=1`；仅入参 true 且 `openDrawer=true` 才写开箱指令；`autoPrint=false` 时只执行已写入字节并返回；重打传 false 是刻意约定（`:37-39`）。
- `:58-166` 票面：店名/头讯 → 单号时间 → 明细逐行 → 总价/件数/优惠/抹零 → 应收 → 支付行 → 找零（`:116-118`）→ 会员扣券/满减/券余额 → 门店信息/脚注。
- `:316-318` GBK 编码；`:320-326` `PrintServiceLookup.lookupDefaultPrintService()` + `BYTE_ARRAY.AUTOSENSE` 发送。
- `:174-191` 提货单（不弹钱箱）；`:193-203` 手动开钱箱；`:208-285` 交接班 58mm 小票。
- ESC/POS（`API/util/EscPosUtil.java:9-32`）：`INIT=1B 40`、对齐 `1B 61 00/01/02`、粗体 `1B 45 01/00`、字号 `1D 21 00/11`、开钱箱 `1B 70 00 3C FF`。
- 触发点：`OmsOrderController.java:93-100` 重打（false）；`:102-109` 结算后打印（`hasCashPayment` 判定）；`:111-117` 手动开箱；FinanceController.java:68-77 交接班打印；PosController.java:103-111 提货单打印。

| # | 旧版行为 | 新版实现 | 差异与依据 | 状态 |
| --- | --- | --- | --- | --- |
| 21 | 结算后自动打印小票 + 现金支付开钱箱，重打不开钱箱 | 保留自动打印/开钱箱/重打约定 | 无差异；真机验收延后 | 已确认（D-027） |
| 22 | 票面 10 段结构、找零/会员扣券/满减展示、58mm | 对齐票面结构与字段 | 无差异 | 已确认（D-027） |
| 23 | 手动开钱箱、交接班小票、提货单打印 | 保留入口（提货单随 P4） | 无差异 | 已确认（D-027） |
| 24 | GBK + Windows 默认打印队列 RAW ESC/POS | Windows 打印队列 RAW ESC/POS | 技术栈适配（D-010） | 已确认（D-027） |

---

## 5. 界面操作与布局（参考核对，非逐字验收，D-025）

> 本节仅核对操作路径与信息完整，UI 颜色/样式/文字按当前 WPF 统一风格，不逐字复刻旧版 Vue（D-025）。

已核实的旧版前端行为（两路只读核查完成）：

- **收银台页面结构**（`WEB/views/pos/index.vue`）：三栏布局——左侧分类/商品网格（`:4-31` `goods-grid`），中间购物车表格（`:34-110`，列：商品名称/条码/单价/数量/小计/会员价/券额/操作，含"整单抹零"手工优惠输入 `:68-76`），右侧 `BottomConsole`（会员/合计/应收/实付/找零/支付方式/挂单/结算）。
- **购物车**（`WEB/views/pos/hooks/usePosStore.js:9`）：加购同商品 +1（`:254-264`）、改数量降至 0 则删除（`:274-286`）、删除（`:288-292`）、清空（`:310-320`）、恢复（`:322-327`）、扫码加购（`:333-348`）；每次变更 300ms 防抖调 `/pos/trial`（`:78-134`）。
- **结算弹窗**（`WEB/views/pos/components/CheckoutModal.vue`）：组合支付列表（现金/余额/聚合扫码/银联），现金行支持"收款金额"输入并实时算找零；收银员确认后调 `/pos/settleAccounts`。
- **退款界面**（`WEB/views/order/RefundDialog.vue` 及订单管理页）：整单退/部分退切换、选择明细与退货数量、确认；**全库无退款原因字段**（见第 3 节）。
- **挂单**（`WEB/views/pos/index.vue:313-315,328,399-425`）：挂起时深拷贝购物车+会员+总额到 `localStorage["pos_suspended_orders"]` 后清空购物车；取回恢复；`SuspendModal.vue` 列表弹窗；`BottomConsole.vue:136-142` 挂单按钮与角标。
- **扫码防抖**（`WEB/views/pos/hooks/useScanner.js`）：50ms 间隔缓冲，空缓冲 Enter 触发结算语义；扫码框常驻焦点、Esc 关窗回焦。
- **小票触发**（`WEB/composables/useReceiptPrint.js`）：结算成功后自动打印、重打不开钱箱、手动开钱箱、交接班打印四条路径。
- **客显副屏**（`WEB/composables/usePosSync.js:4-8,20-26,57-86`、`WEB/views/system/customerDisplay/components/PosStateMirror.vue:34-118`）：接收侧 `IDLE→STANDBY`、`CASHIER_UPDATE/CHECKOUT_OPEN→CASHIER`、`PAY_SUCCESS→SUCCESS` 且 3 秒后自动回 `STANDBY`；STANDBY 轮播+跑马灯、CASHIER 左购物车镜像/满减门槛+右支付面板（按 `change>0 → aggregate>0 → 已付清 → 还差金额` 优先级）、SUCCESS 显示"支付成功"。
- **遗留/空占位组件**：`CheckoutModal.vue` 另有未被引用的旧版 SettleDialog、`printOrder.vue` 为空占位——按 D-026 不预先排除但无实际业务，新版不迁移这些死代码，登记备查。

新版界面计划（操作路径与信息完整即可，颜色/样式/文字按 WPF 统一风格，D-025）：
- 收银台：分类/商品网格 → 扫码或点击加购 → 购物车表格（含单价/数量/小计/会员价/券额/整单抹零）→ 300ms 防抖试算 → 结算弹窗组合支付与找零 → 确认结算 → 自动打印小票/开钱箱。
- 退款：订单查询 → 整单退/部分退 → 选择明细与退货数量 → 确认（**不采集退款原因**，与旧版一致）。
- 挂单：挂起/取回列表（WPF 本地持久化替代 `localStorage`，行为 1:1）。
- 客显副屏：STANDBY/购物车镜像/结算确认/支付成功四态 + 3 秒回待机。
- 快捷键与扫码框焦点：沿用旧版肌肉记忆（数字键、Enter 结算、Esc 关窗回焦、50ms 扫码防抖）。

---

## 6. 权限码映射

【事实】旧版 P3 权限码：`PosController.java:56,63,70,104,113,175` → `pos:cashier`（商品列表另允 `memberBenefit:operate/manage`）；`:77-165` → `memberBenefit:operate`；`:140,168` → `memberBenefit:manage`；`OmsOrderController.java:74,81` → `oms:order:return`；`:95` → `oms:order:list`。

【事实】新版 `PermissionCatalog` 已预留 `pos.cashier = "pos.cashier"`（"进入收银台"）。需在 P3 扩展 `oms.order.return`、`oms.order.list` 等码，并补入 `AllCodes` 白名单与显示名。所有 P3 业务入口在 Application 层做二次校验（界面仅控制可见性，D-018）。

---

## 7. 外设与副屏（继承边界，D-010）

| 项 | 旧版 | 新版 | 差异与依据 |
| --- | --- | --- | --- |
| 扫码枪 | 键盘模拟输入 + 50ms 防抖缓冲 + 空缓冲 Enter 结算 | 保留键盘模拟兼容与焦点管理，不强制 HID/串口 | D-010 已确认 |
| 小票/钱箱 | Windows 默认打印队列 RAW ESC/POS（GBK） | Windows 打印队列 RAW ESC/POS，不强制直连 | D-010 已确认 |
| 客显副屏 | 后端仅 WebSocket 中继（`PosSyncServer.java:16,34-39`），状态机在前端 `useDisplaySync.js:58-103`（IDLE/CASHIER_UPDATE/CHECKOUT_OPEN/PAY_SUCCESS）；接收侧 4 态 STANDBY/CASHIER/SUCCESS/IDLE，SUCCESS 3 秒回 STANDBY | WPF 第二窗口 + 进程内状态同步（`PosDisplayState` 共享实例），移除 Electron/WebSocket/本地 HTTP | D-010 已确认；骨架已存在，待接入购物车镜像/结算确认/支付成功状态 |
| 客显配置 | `GET/PUT /common/display-settings`，JSON 存 `SYSTEM_SETTING/customer_display`（welcomeText/promoThreshold/promoTemplate/paymentCodes） | 纳入 P3 配置 | 按旧版完整复制并纳入 P3（D-027 #6） |

---

## 8. 用户裁决结果（D-027，2026-12-02）

| # | 事项 | 用户裁决 | 落实要点 |
| --- | --- | --- | --- |
| 1 | 购物车与挂单持久化形态 | **确认技术适配** | WPF 进程内购物车 + 本地数据目录持久化挂单，行为 1:1，UI 不逐字复刻 |
| 2 | 订单状态机取值 | **完整枚举 + 大小写不一致保留** | `UNPAID/PAID/PARTIAL_REFUNDED/REFUNDED/CLOSED` 及历史 `RETURN` 全量复刻；字典键 `orderStatus`/`OrderStatus` 不一致作为旧版事实保留 |
| 3 | D-02 修复力度 | **按 P3 落地** | `maxAllowedManual = max(0, memberAmount - voucherDeduct)` 与满减规则 `0 < discountAmount <= thresholdAmount` 校验在 P3 实现 |
| 4 | 支付方式枚举全集 | **全量纳入** | `CASH/BALANCE/AGGREGATE` + `pay_tag` 五项 `NONGXIN/WECHAT/ALIPAY/ABC/WEIDIAN` + 名称解析三级兜底 |
| 5 | 退款原因字段 | **新增字段** | 新版新增退款原因采集与存储——获许可的产品变更，与旧版显式差异，须在验收清单标注 |
| 6 | 客显展示细节 | **按旧版完整复制并纳入 P3** | 三态展示字段、购物车镜像、满减门槛、支付优先级面板、3 秒回待机 + `customer_display` 配置四项全量纳入 |
| 7 | 订单日志与库存/资金流水 | **纳入 P3** | `SETTLE_SUCCESS` 订单日志、销售扣库/退款回库写 `inventory_doc`、收银写 `gms_member_transaction(CONSUME/REFUND)` |
| 8 | 延迟提货归属 | **纳入 P4** | 不在 P3 实现；P3 仅在 `CheckoutOrchestrator` 保留接入边界，不做延迟提货用例与界面 |
| 9 | 真机外设验收时点 | **不启动实机联调** | 小票/钱箱/扫码枪/副屏真机验收继续延后至对应业务阶段与上线前 |

---

## 9. 新版实现落点（D-027 已核准，2026-12-02 编码完成，165 项测试全绿）

- 增量迁移：在 `sales_order`/`sales_order_item` 上扩展完整交易字段，新建 `oms_order_pay`/`oms_order_log`/`oms_refund_idempotent`/`trade_business_document_sequence` 对应表；去掉 `tenant_id`；定点整数 ×100；**新增退款原因字段**（D-027 #5）。
- Domain：`PosCalculationEngine`（五步固定顺序 + D-02 修复）、`CheckoutOrchestrator`、`OrderRefundService`、支付归一/找零（D-01 修复）、完整状态机（含大小写不一致字典）、错误码扩展；预留 `MemberAssetFacade` 权益接入接口。
- Application：试算/结算/退款（含退款原因）/订单查询用例，事务与写协调边界，权限校验；支付方式全集、客显配置四项、订单日志与库存/资金流水。
- Desktop：收银台窗口、扫码/快捷键、客显副屏三态 + 3 秒回待机、小票/钱箱调用、挂单本地持久化、退款原因录入。
- 测试：计价等价、幂等回放/防重、D-01/02/03 回归、定点精度边界、数据映射与迁移保留、退款原因字段与三态客显。**已落地 165 项自动化测试全绿**（Domain 72 / Desktop 47 / Integration 46）。
- 客显配置：`customer_display_config` 表（welcomeText/promoThreshold/promoTemplate/paymentCodes 四项）由独立迁移 `20261202010113_CustomerDisplayConfig` 建立，门店配置窗口新增“客显配置”页。
- 小票/钱箱：`ReceiptBuilder` + `WindowsRawPrinterService` + `ReceiptPrintCoordinator`，开钱箱修正为旧版 `1B 70 00 3C FF`（非 PoC3 的 `19 FA`）；结算后按 autoPrint/openCashDrawer+现金判定打印、重打不开箱、手动开箱三入口，失败降级不阻断结算。
- 挂单：`SuspendedCartStore` 本地 JSON（`suspended-carts.json`）原子持久化替代旧版 localStorage，按 Id 精确取回。
- 不在 P3：延迟提货（纳入 P4，仅保留接入边界）；真机外设联调（继续延后，见 `docs/P3_ACCEPTANCE_CHECKLIST.md`）。

---

## 10. 界面布局映射（D-028，2026-12-02 用户新增规则）

| 旧版区域 / 文件 | 旧版结构事实 | 新版 WPF 落点 | 一致性说明 |
| --- | --- | --- | --- |
| 顶部导航 `HeaderBar.vue:1-49` | 64px 深色条；左 Logo/门店极速收银，中 6 项导航（销售单/交接班/新增会员/会员充值/权益办理/极速补货），右后台管理/收银员/切换/时间 | `PosCheckoutWindow.xaml` Row 0 深色导航条 + `App.xaml` 的 `NavButton` 样式 | 区域位置、顺序、信息密度贴近旧版；视觉样式按 WPF 统一；"后台管理"保留为占位入口 |
| 库存告警 `index.vue:6-14` | 中部表格上方 `el-alert`，可关闭 | `StockNoticeBar`（Row 1） + `OnDismissStockNotice` | 同为表格上方可关闭告警；文案按购物车库存实时汇总 |
| 购物车 `CartTable.vue:1-95` | 全宽表格；列：序号/条码/商品名称（含套餐/满减标签）/单价/会员价/会员券/数量/小计/库存/操作；行点击激活、数量可编辑 | `CartGrid`（Row 2） + `CartRow` 的 `RowIndex/SalePrice/Stock/Tags` | 列顺序与字段一致；行选择/数量编辑/删除按行操作；上下键与 +/- 快捷键沿用旧版盲操路径 |
| 底部会员区 `BottomConsole.vue:4-64` | 宽 24%，未绑定显示上一单应收/实收/已扣券，绑定显示姓名/电话/身份/余额/券/满减券 + 退出 | 底部 Grid 第 1 列（24*）+ `MemberPanel`/`MemberBoundPanel` | 两态信息结构一致；会员绑定改由 `MemberPickerDialog` 候选选择 |
| 底部扫码/金额区 `BottomConsole.vue:66-133` | 流水号与时间在上，扫码框在下，右侧件数/大号应收/满减总额/已省券扣 | 底部 Grid 第 2 列 + `ScanBox`/`ScanSuggestions`/`FinalPayText`/`PromoText`/`CouponText` | 位置与信息层级一致；自动补全浮层不占布局高度 |
| 底部按钮区 `BottomConsole.vue:135-161` | 宽 22%，3 列×2 行；挂单/会员/收款（跨两行）/钱箱/清空 | 底部 Grid 第 3 列 + 5 个按钮 | 网格位置、跨行关系、顺序一致；挂单角标显示挂单数 |
| 试算 `usePosStore.runTrial` | 旧版无独立试算按钮，购物车变更自动计价 | 取消 `OnTrial`/试算按钮；`ScheduleTrial` 300ms 防抖 + `CalculateTrialAsync` | 修复"新版多出试算按钮且报错"的差异；试算与结算共用 `PosCalculationEngine` |
| 结算弹窗 `CheckoutModal.vue:127-141` | 组合支付明细下方有"整单优惠"输入 | `CheckoutDialog` 增加 `ManualDeductBox`，结果写回 `TrialRequest.ManualDeduct` | 操作路径回到弹窗内；上限为当前应收金额，避免 D-02 越界 |

> 验收条目见 `docs/P3_ACCEPTANCE_CHECKLIST.md` 第 10 节；自动化测试通过 `P3PosUiTests.PosCheckout_Xaml_FollowsLegacyStructure_AndHasNoTrialButton` 锁定结构，防止回退。
