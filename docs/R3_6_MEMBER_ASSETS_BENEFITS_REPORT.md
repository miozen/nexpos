# NexPOS — R3.6 会员资产与复杂权益阶段交付报告

- **阶段状态**：`R3_6_READY_FOR_USER_ACCEPTANCE`
- **完成日期**：2026-12-23
- **适用分支**：`dev`（本地提交，待人工验收通过后推送）
- **决策依据**：`docs/R3_6_MEMBER_ASSETS_BENEFITS_MAPPING.md`、`docs/MIGRATION_CONTRACT.md` §9.11、**D-035**、**D-036**、**D-05**

---

## 一、本轮实施范围与核心交付

### 1. 领域模型与数据库增量迁移（`20261223090000_R36MemberAssetsAndBenefits`）
- **保留历史兼容表与数据**：在既有 `member_coupon`、`recharge_order`、`member_quantity_right`、`member_amount_right`、`member_target_plan` 上平滑扩展字段，零破坏升级：
  - `member_coupon` 新增 `source_order_no` 列及索引 `ix_member_coupon_source_order_no`（**D-05 精准红冲**）。
  - `member_quantity_right` / `member_amount_right` / `member_target_plan` 扩展品牌、档位/权益包、总额/余量、实付、幂等号 `request_no`、操作人与时间戳字段。
  - 新增 8 张业务表：`coupon_rule`、`brand_benefit_tier`、`brand_amount_package`、`member_quantity_right_log`、`member_quantity_pickup`、`member_amount_right_log`、`member_amount_pickup`、`member_target_progress_log`。
- **模型快照同步**：同步更新 `WanxiangDbContextModelSnapshot.cs`，通过 `WanxiangDbContext_ModelMatchesInitialCreateMigrationWithoutPendingChanges` 零挂起差异校验。

### 2. 应用层核心服务（`MemberAssetBenefitService`）
- **会员充值 / 负数扣减（D-036） / 精准红冲（D-05）**：
  - `BALANCE`：支持正数充值（可选赠会员券 `giftCoupon`）与**负数扣减**（禁止赠券、校验扣减后 `Balance >= 0`，写 `BALANCE / ADJUST` 流水）。
  - `COUPON`：支持正数直充购券与**负数扣减**（校验扣减后 `Coupon >= 0`，写 `COUPON / ADJUST` 流水）。
  - `VOUCHER`：支持按 `coupon_rule` 正数发放（写入 `source_order_no`）与**负数扣减**（校验该规则下未用张数充足后精准作废对应张数，写 `VOUCHER / ADJUST` 流水）。
  - `VoidRechargeAsync`：按 `source_order_no` 仅收回本单发放的未用满减券（已核销则拦截并提示改用负数扣减）；负数扣减单禁止再次红冲。
- **品牌配置与三类复杂权益全生命周期**：
  - `BrandBenefitTier`（数量权益 `QUANTITY` / 目标升级 `TARGET`）与 `BrandAmountPackage`（金额权益包 `AMOUNT`）完整 CRUD。
  - **数量权益 (`QUANTITY`)**：幂等购买 → 提货（原子扣减商品库存 + 写 `MEMBER_PICKUP` 库存流水）→ 退回（回补权益余量 + 回补库存 + 写 `MEMBER_PICKUP_RETURN` 流水）→ 作废。
  - **金额权益 (`AMOUNT`)**：幂等购买 → 提货（支持超额补差支付，扣减库存与权益额度）→ **仅支持整单退回**（重复退回抛 `POS_REFUND_REPEAT`）→ 作废。
  - **目标升级计划 (`TARGET`)**：开通计划 → 录入累计消费进度 → 达标后自动晋升 `member_brand_level`（`ACHIEVED`）。

### 3. 星云蓝紫后台 UI（严格遵循 C-01～C-15 全局契约）
- **会员档案页**：行内操作区与右键菜单新增「充值 / 扣减」入口 → 弹出三页签 `MemberRechargeWindow`（自动识别负数输入并切换负数扣减提示与禁用赠券/实收）。
- **资金流水页**：对 `RC...` 充值/扣减单号支持双击与右键「充值单据审计 / 红冲」→ 弹出 `RechargeOrderDetailWindow`。
- **3 个全新后台管理工作区页面**：
  - 「会员管理 → 会员权益」（`MemberBenefitPage`）：三页签工作台（数量权益 + 提货记录 / 金额权益 + 提货记录 / 目标升级计划）+ 统一业务弹窗 `MemberBenefitActionWindow`。
  - 「会员管理 → 权益档位管理」（`BenefitTierPage` + `BenefitTierEditorWindow`）：单行紧凑工具栏、品牌/类型筛选、双击/右键编辑与删除。
  - 「会员管理 → 金额权益包管理」（`AmountPackagePage` + `AmountPackageEditorWindow`）：单行紧凑工具栏、品牌筛选、双击/右键编辑与删除。

---

## 二、验证与实机截图结果

- **Release 全量构建**：`dotnet build NexPOS.sln -c Release -m:1 --no-restore` → **0 警告 / 0 错误**。
- **自动化测试**：`dotnet test NexPOS.sln -c Release --no-build --filter "Category!=RealBackup"` → **185/185 全部通过**（Domain 72 / Desktop 58 / Integration 55，含新增 5 项 `R36MemberAssetsAndBenefitsTests` 全覆盖 D-036 / D-05 / 三类复杂权益 / `POS_REFUND_REPEAT` / 自动晋升）。
- **自包含发布与持久演示库平滑升级**：
  - 发布至 `D:\30_Data\WanxiangPOS-Dev\test\nexpos-publish\NexPOS.exe`。
  - 在持久 UAT 目录 `D:\30_Data\WanxiangPOS-Dev\test\nexpos-uat` 执行 `--seed-uat` 冒烟（ExitCode=0）：自动完成迁移前热备、平滑升级至 `20261223090000_R36MemberAssetsAndBenefits`，并幂等预置满减券规则、权益档位、金额权益包与示例充值/权益记录。
- **实机视觉核验**：通过 `--capture-r30` 实机抓取并人工查验 `03-admin-member-profile.png`、`17-admin-member-benefits.png`、`18-admin-benefit-tiers.png`、`19-admin-amount-packages.png`，布局对齐、圆角控件与星云风格均正常。

---

## 三、R3.6 人工验收清单（待用户实测签字）

启动命令：
```powershell
D:\30_Data\WanxiangPOS-Dev\test\nexpos-publish\NexPOS.exe --data-dir "D:\30_Data\WanxiangPOS-Dev\test\nexpos-uat"
```
（账号 `admin`，密码 `123`）

- [ ] **会员正向充值**：在「会员档案」点击「林清韵」行内「充值」，分别测试余额充值（含赠券）、会员券直充、满减券发放，余额/券/满减券数量实时增加并写入「资金流水」。
- [ ] **D-036 负数扣减**：在「充值」弹窗中分别输入负余额（如 `-50`）、负会员券（如 `-20`）、负满减券张数（如 `-1`），确认界面提示进入负数扣减模式、扣减成功且留存流水；尝试超额扣减时被正确拦截。
- [ ] **D-05 精准红冲**：在「资金流水」中双击或右键某笔正向 `RC...` 充值单进入「充值单据审计与红冲」，点击「确认红冲」，核对资产原路收回且不影响其他单据发放的满减券；负数扣减单显示不可红冲。
- [ ] **权益档位与金额权益包配置**：在「权益档位管理」与「金额权益包管理」中新增、双击编辑、右键删除档位/权益包，确认字段与状态正常。
- [ ] **会员数量权益（QUANTITY）**：在「会员权益 → 数量权益」办理新卡、执行「提货」（核对「库存流水」写入 `MEMBER_PICKUP` 并扣减商品库存），再对提货记录点击「退回」（核对余量与商品库存同步回补）。
- [ ] **会员金额权益（AMOUNT）**：在「会员权益 → 金额权益」执行提货（可测试超额补差），对提货记录点击「整单退回」，确认权益额度与库存回补，再次点击退回被拦截。
- [ ] **目标升级计划（TARGET）**：在「会员权益 → 目标升级计划」对「周明轩」点击「录进度」录入足够金额达标，确认状态变为「已达标晋升」，回到「会员档案」核对品牌身份已自动更新为「宛伊钻石」。
