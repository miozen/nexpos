# R3.6 会员资产与复杂权益 — 1:1 迁移对比清单

- **对应阶段**：R3.6（会员资产与复杂权益，路径 B：未迁移模块，先出清单与 UI 确认，再接入真实后端）
- **核查基线**：旧版只读参考仓 `D:\20_Projects\money-pos`（`UmsMemberRechargeService.java`、`UmsRechargeOrder.java`、`RechargeDTO.java`、`MemberRechargeDialog.vue`、`RechargeOrderDetail.vue`）及 `docs/MIGRATION_CONTRACT.md`（V1.0.4~V1.0.29 品牌权益表规范与 INV-01~INV-14 / D-05）
- **当前状态**：**待用户确认（确认前不开始 R3.6 编码）**

---

## 一、模块边界与覆盖范围（对应后台「会员管理」全部剩余功能）

| 功能域 | 旧版入口 / 实现 | 新版落点（NexPOS 后台工作台） | 说明 |
| --- | --- | --- | --- |
| **1. 会员业务办理（充值/直充券/发满减券）与红冲** | `MemberRechargeDialog.vue`、`RechargeOrderDetail.vue`、`UmsMemberRechargeService.java` | 会员档案页行内/右键「业务办理」星云弹窗 + 资金流水页「充值单据审计与红冲」弹窗 | 支持 `BALANCE`（余额充值+赠券）、`COUPON`（直充会员券）、`VOUCHER`（发满减券）及整单红冲 |
| **2. 权益档位管理（`QUANTITY` / `TARGET`）** | 后台菜单「会员管理 → 权益档位管理」（`ums_brand_benefit_tier`） | 原生工作区页 `BenefitTierPage` + 星云编辑弹窗 | 按品牌配置数量权益档位（购买件数/提货规则）与消费达标升级档位（目标金额/升级目标等级） |
| **3. 金额权益包管理（`AMOUNT`）** | 后台菜单「会员管理 → 金额权益包管理」（`ums_brand_amount_package`） | 原生工作区页 `AmountPackagePage` + 星云编辑弹窗 | 按品牌配置金额权益包（售卖价/可提货面值/赠券/状态/排序） |
| **4. 会员权益中心（台账与办理）** | 后台菜单「会员管理 → 会员权益」（`ums_member_quantity_right` / `ums_member_amount_right` / `ums_member_target_plan` 及提货/收款/进度流水） | 原生工作区页 `MemberBenefitPage` + 办理/提货/退款星云弹窗 | 统一查看与办理会员三类品牌权益：购入、延迟提货、补差、退款（`AMOUNT` 仅支持整单退）、取消与完整台账 |

---

## 二、后端数据表与字段 1:1 映射（单店去 `tenant_id`，金额定点整数 ×100）

### 2.1 会员充值与红冲（增量表 + D-05 修正）

| 旧版表 / 字段 | 新版表 / 字段 | 差异与依据 |
| --- | --- | --- |
| `ums_recharge_order`（`order_no`, `member_id`, `type`, `amount`, `gift_coupon`, `real_amount`, `status`, `remark`, `create_time`） | `member_recharge_order`（保留全部业务字段，金额 `INTEGER` 定点 ×100，去除 `tenant_id`） | 1:1 复刻；单号前缀保持 `RC` + `yyyyMMddHHmmss` + 4 位随机/序列 |
| `pos_member_coupon` | 复用既有 `member_coupon` 表，**新增可空列 `source_order_no`** | **已批准修正 D-05**：充值发满减券时记录 `source_order_no = RC...`，红冲时按 `source_order_no` 校验该批券全数未核销后再作废，杜绝旧版 `LIMIT` 盲删跨单券 |
| `ums_member_log` | 复用既有 `member_log` 表（`operate_type` 补齐 `RECHARGE` / `GIFT` / `REVERSAL`） | 1:1 复刻充值、赠券、红冲审计流水 |

### 2.2 品牌复杂权益（`QUANTITY` / `AMOUNT` / `TARGET`）

| 旧版表组 | 新版核心表 | 业务规则与不变量（INV-01~INV-14） |
| --- | --- | --- |
| `ums_brand_benefit_tier` | `brand_benefit_tier` | 绑定 `brand_id`，区分 `QUANTITY`（数量权益档位）与 `TARGET`（消费达标升级档位），含 `name`、`target_qty`/`target_amount`、`sale_price`、`upgrade_level_code`、`enabled`、`sort_order` |
| `ums_brand_amount_package` | `brand_amount_package` | 绑定 `brand_id`，含 `name`、`sale_price`（实收）、`face_amount`（可提货额度）、`gift_coupon`、`enabled`、`sort_order` |
| `ums_member_quantity_right` + `_log` + `oms_member_quantity_pickup` + `_item` | `member_quantity_right`、`member_quantity_right_log`、`member_quantity_pickup`、`member_quantity_pickup_item` | 购入写入总件数与剩余可提件数；延迟提货扣减可提件数并同步扣减对应商品库存、写 `MEMBER_PICKUP` 库存流水；提货退回写 `MEMBER_PICKUP_RETURN`；按 `request_no` 幂等回放（INV-10） |
| `ums_member_amount_right` + `_log` + `oms_member_amount_receipt/_pay/_pickup/_item` | `member_amount_right`、`member_amount_right_log`、`member_amount_pickup`、`member_amount_pickup_item` | 购入写入可用额度；提货按商品价扣减额度（超额允许补差）；**严格遵循 `MIGRATION_CONTRACT.md` 约束：`AMOUNT` 权益提货退款仅支持整单退款，不支持部分退**；已退防重拒绝返回 `POS_REFUND_REPEAT` |
| `ums_member_target_plan` + `_progress_log` + `oms_member_target_sale_contribution` | `member_target_plan`、`member_target_progress_log` | 为会员开启某品牌达标升级计划；达标后自动升级该会员对应品牌等级（写入 `member_brand_level`），并预留接口给后续 R3.5 收银台自动累计消费进度 |

---

## 三、核心业务规则 1:1 核对

1. **余额充值（`BALANCE`）**：
   - `balance += amount`（写 `BALANCE / RECHARGE` 流水，记 `real_amount`）；
   - 若 `gift_coupon > 0`，同事务 `coupon += gift_coupon`（写 `COUPON / GIFT` 流水，`real_amount = 0`，备注「充值赠送券额」）。
2. **直充会员券（`COUPON`）**：
   - 财务口径 1:1 对齐旧版：`order.amount = actualCash`、`order.real_amount = actualCash`、`order.gift_coupon = couponValue`；
   - `coupon += couponValue`（写 `COUPON / RECHARGE` 流水）。
3. **发放满减券（`VOUCHER`）**：
   - 按 `rule_id` + `quantity` 循环写入 `member_coupon`（状态 `UNUSED`，`source_order_no = order_no`），写 `VOUCHER / RECHARGE` 流水（`amount = quantity`、`after_amount = 当前未用总数`）。
   - *注*：满减券规则管理页面在 R3.7，R3.6 直接读取现有 `coupon_rule` 表（若尚无规则，提示在 R3.7 配置或通过 UAT 种子预置 2 条标准满减规则供实测）。
4. **充值红冲（`voidRecharge`）**：
   - 校验单据存在且状态为 `PAID`；
   - `BALANCE`：CAS 校验 `balance >= amount`（及 `coupon >= gift_coupon`）才扣回并写 `REVERSAL` 流水；
   - `COUPON`：CAS 校验 `coupon >= couponToDeduct` 才扣回并写 `REVERSAL` 流水；
   - `VOUCHER`：按 **D-05** 校验 `source_order_no == orderNo` 的所有券均为 `UNUSED` 后精准作废并写 `REVERSAL` 流水；
   - 更新充值单状态为 `VOID` 并追加撤销原因。

---

## 四、界面布局与全局契约对齐（C-01～C-15）

- **会员档案页**：在行内操作与右键菜单新增 **「业务办理」**（`MemberRechargeWindow`：余额充值 / 直充会员券 / 发放满减券，星云双列紧凑 34 DIP 表单），并在「资金流水」页支持点击 `RC...` 单号打开 **「充值单据审计与红冲」** 弹窗（`RechargeOrderDetailWindow`）。
- **权益档位管理页（`BenefitTierPage`）**：单行工具栏（统一模糊搜索 + 品牌下拉 + 类型下拉 `数量档位/达标升级` + 「新增」「刷新」）+ 表格（双击编辑 + 右键菜单 + 智能显隐分页）。
- **金额权益包管理页（`AmountPackagePage`）**：单行工具栏（统一模糊搜索 + 品牌下拉 + 状态下拉 + 「新增」「刷新」）+ 表格（双击编辑 + 右键菜单 + 智能显隐分页）。
- **会员权益中心（`MemberBenefitPage`）**：顶部统一搜索会员 + 品牌筛选 + 三页签（`NebulaTabItem`：数量权益 / 金额权益包 / 达标升级计划）+ 对应购入、提货、整单退款、取消与台账查询弹窗。

---

## 五、需要用户确认的 2 项事项（确认后开始 R3.6 编码）

1. **R3.6 分两小步或一次交付**：
   - **A（推荐，一次性完整交付 R3.6）**：在一个 R3.6 增量迁移内同时落地「会员充值/红冲（含 D-05 修正）+ 权益档位管理 + 金额权益包管理 + 会员权益中心（三类权益购入/提货/退款/台账）」，并补充 UAT 种子演示数据（预置 2 条满减券规则、2 个权益档位、2 个金额权益包与初始会员余额/券额），一次构建验收；
   - **B（拆两轮）**：先做 R3.6a（会员充值/红冲 + 审计弹窗），验收后再做 R3.6b（三类复杂权益与档位/包管理）。
2. **D-05 满减券红冲修正**：确认按 `MIGRATION_CONTRACT.md` 已记录的 **D-05** 为 `member_coupon` 增加 `source_order_no` 列实现精准红冲（禁止旧版跨单盲删）。
