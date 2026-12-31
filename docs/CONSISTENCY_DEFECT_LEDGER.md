# NexPOS Windows 原生迁移业务一致性统一缺陷台账

> **定位**：S1–S5 全周期唯一业务一致性缺陷台账（遵循《NexPOS Windows 原生迁移业务一致性审查总体指令》及 S1-00 裁决）。
> **审查基线**：
> - 迁移前权威业务基线：`D:\20_Projects\nexpos\money-pos`（V1.0.14 / Flyway `V1.0.0`~`V1.0.29`，严格只读）
> - 迁移后当前代码基线：`d:\20_Projects\nexpos\nexpos`（分支 `dev`，HEAD `31dfebb`）
> - 权威业务规则与已批准变更：`docs/DECISIONS.md`（D-001 ~ D-041）、`docs/MIGRATION_CONTRACT.md`（冲突时以后期已批准决策为准）
> - 历史候选参照：`docs/POST_MIGRATION_FIX_CANDIDATES.md`（FIX-001 ~ FIX-008，保持原样不混编）

---

## 一、审查阶段进度总览

| 任务编号 | 业务领域 | 状态 | 结论 | 新发现缺陷 | 备注 |
| --- | --- | --- | --- | --- | --- |
| S1-00 | 审查基线确认与业务领域划分 | 已完成 | `READY_WITH_LIMITATIONS` | — | 已获用户裁决通过，拆分为 S1-01 ~ S1-12 |
| S1-01 | 商品资料、分类与品牌价格矩阵 | 已完成 | `FAIL` | `DEF-001` ~ `DEF-007`（1 P0 / 3 P1 / 3 P2） | 含编辑商品清空成本价等严重回归及 Excel 导入导出遗漏 |
| S1-02 | 库存、进销存单据与周转分析 | 已完成 | `FAIL` | `DEF-008` ~ `DEF-012`（3 P1 / 2 P2） | 周转阈值硬编码未读策略、快照 JSON 格式不兼容、报损 SCRAP/OUTBOUND 历史缺陷等 |
| S1-03 | 会员档案、画像排行与会员合并 | 已完成 | `FAIL` | `DEF-013` ~ `DEF-015`（1 P1 / 2 P2） | 累计消费排行与列表排序大小写失配失效、编辑会员静默丢失历史/未开放品牌等级等 |
| S1-04 | 会员储值充值、红冲与负向扣减 | 已完成 | `FAIL` | `DEF-016` ~ `DEF-018`（2 P1 / 1 P2） | 全类缺权限校验、历史 COUPON 单红冲扣错金额、流水 OperateType 与删除会员守卫差异 |
| S1-05 | 会员品牌权益管理（QUANTITY / AMOUNT / TARGET） | 已完成 | `FAIL` | `DEF-019` ~ `DEF-021`（2 P1 / 1 P2） | 提货/退货漏写库存单据且未展开套餐、AMOUNT 退货未退补差余额、缺 `request_no` 幂等（另关联 `DEF-016`） |
| S1-06 | 营销活动与满减券规则管理 | 已完成 | `FAIL` | `DEF-022` ~ `DEF-023`（1 P1 / 1 P2） | 全类缺权限校验、营销看板误用吊牌价 `SalePrice`、可用券未过滤停用规则与有效期 |
| S1-07 | 收银台统一计价与销售结算 | 已完成 | `FAIL` | `DEF-024` ~ `DEF-026`（3 P1） | 未配置品牌默认允许扣券违背 D-04、满减券核销不按选定规则 ID、0 元应付单被拒结算 |
| S1-08 | 订单管理与售后服务 | 已完成 | `FAIL` | `DEF-027` ~ `DEF-028`（1 P0 / 1 P1） | 部分退货公式多减一次 `unitCoupon` 导致少退现金、`QDP` 寄存单退款虚增库存且未回收权益 |
| S1-09 | 财务核算、交接班与经营决策看板 | 已完成 | `FAIL` | `DEF-029` ~ `DEF-030`（1 P1 / 1 P2） | 财务服务零权限校验、交接班储值未按收银员过滤且靠备注猜现金、权益包流入未剔除作废与余额支付 |
| S1-10 | 系统权限、基础配置与运行管理 | 已完成 | `PASS_WITH_LIMITATIONS` | `DEF-031`（1 P2） | 认证/双会话/角色/权限/字典/配置核心一致；后台周期任务骨架未全接；个人中心与省市区为合理精简/只读兼容 |
| S1-11 | 数据备份、恢复与旧版数据迁移 | 已完成 | `PASS_WITH_LIMITATIONS` | 无新增（关联 `DEF-003`、`DEF-009`） | 热备/抗中断恢复/单租户拒并/云同步禁发保护完备；真实 ZIP 专项测试在沙盒受路径只读权限限制 |
| S1-12 | 云端同步与外部接口兼容性 | 已完成 | `PASS_WITH_LIMITATIONS` | 无新增（关联 `DEF-031`） | `X-NexPOS-*` 签名、脱敏/HMAC 检索、权限校验与单元测试一致；云端 Worker 真网联调受限 |
| S2-01 | 横向：库存与成本守恒闭环 | 已完成 | `FAIL` | `DEF-032`（1 P1，关联 `DEF-001/003/004/010/019/028`） | 销量未更新、销售出库单数量为负、套餐买卖成本基数不对称、库存财报与财务库存损失打架 |
| S2-02 | 横向：会员资产与权益正逆向对称闭环 | 已完成 | `FAIL` | `DEF-033`（1 P1，关联 `DEF-017/020/024/025/027/028`） | 商品利润分摊同源误减 `unitCoupon`；核实 `ConsumeMemberCouponsAsync` 硬编码 `RuleId == 1` |
| S2-03 | 横向：资金流与财务报表全口径勾稽 | 已完成 | `FAIL` | `DEF-034` ~ `DEF-036`（1 P0 / 1 P1 / 1 P2） | 交接班/今日大屏汇总含找零 `PayAmount` 破坏 D-01、权益补差漏计、退款按原单日期归属 |
| S2-04 | 横向：权限安全、事务回滚与云同步事件闭环 | 已完成 | `FAIL` | `DEF-037`（1 P2，归并 `DEF-016/022/029` 同根因） | Outbox 全覆盖一致；3 大服务零权限校验归并；历史迁移券缺 `source_order_no` 与档位硬编码 `TARGET` |
| S3 | 缺陷汇总、根因聚类与分批整改计划 | 已完成 | `PASS` | 共 37 项（3 P0 / 20 P1 / 14 P2）归并 9 大根因簇 | 产出 Batch-1 ~ Batch-6 整改计划及 D-042 裁决项，获用户全批批准 |
| S4 | 授权整改（Batch-1 ~ Batch-6） | 已完成 | `PASS_WITH_LIMITATIONS` | 36/37 项已修复待复核（`FIXED_PENDING_VERIFY`） | 3 P0 + 20 P1 + 13 P2 已实施并通过 Release 0 警告构建与 212/212 自动化测试；`DEF-021`(P2) 留待评估 |
| S5 | 独立定向复核（第一轮） | 已完成 | `FAIL` | 24 项关闭 / 3 项部分通过 / **9 项驳回（8 P1 + 1 P2）** / 1 项未改 | 3/3 P0 全部闭环；独立源码与边界复核发现多品补差双计/多退（`DEF-020/035`）、弹窗未传 `RuleId`（`DEF-025`）、漏网未鉴权方法（`DEF-016/029`）、单品数量提货漏单据（`DEF-019`）等，需授权 S4-R2 定向补强 |
| S4-R2 | 定向补强整改（9 项驳回 + `DEF-014` 边缘） | 已完成 | `PASS_WITH_LIMITATIONS` | 全部 9 项驳回与 `DEF-014` 边缘项已补强待复核 | 37/37 + 16/16 + 7/7 权限全覆；Release 0 警告、215/215 测试通过（含 `GoodsXlsx` 往返及多品补差/跨日退款/套餐成本对称集成测试） |
| S5-R2 | 独立定向复核（第二轮 / 最终验收） | 已完成 | **`PASS_WITH_LIMITATIONS`** | **34 项关闭 / 2 项 P2 部分通过 / 1 项 P2 延后** | **P0（3/3）与 P1（20/20）100% 清零闭环**；满足正式使用准入条件（附明确受限项与 3 项非阻断 P2 说明） |

---

## 二、统一缺陷台账

### DEF-001 — 编辑商品时强制将加权平均成本价、最后采购价及图片/助记码/描述清零
- **发现阶段与领域**：S1-01 / 商品资料、分类与品牌价格矩阵
- **问题性质**：迁移回归缺陷
- **严重程度**：**P0 — 致命缺陷**
- **业务场景及触发条件**：对任意已入库、或从 V1.0.14 备份迁移的历史商品执行「编辑商品」并保存（例如仅修改商品名称、条码、售价或会员等级价矩阵）。
- **迁移前业务行为**：`GmsGoodsServiceImpl.update` 加载原 `GmsGoods` 后仅拷贝 DTO 变更字段，保留原有 `avgCostPrice`、`lastPurchasePrice`、`pic`、`description` 等字段，并重新生成 `mnemonicCode`。
- **迁移后实际行为**：
  1. `GoodsManagementService.UpdateProductAsync` 调用 `product.Update(...)` 时硬编码传入 `avgCostPrice: 0m, lastPurchasePrice: 0m, pic: null, pinyin: null, mnemonicCode: null, vipPrice: 0m, coupon: 0m`，将已落库的成本与历史字段全部清零/置空。
  2. `ProductView` 不含 `Description` 字段，`ProductEditorWindow` 打开编辑弹窗时未回填 `DescriptionBox.Text`，保存时将原有描述一并置空。
- **预期正确行为**：编辑商品基础信息与价格矩阵时，必须保留原有 `AvgCostPrice`、`LastPurchasePrice`、`Pic`、`Pinyin`、`VipPrice`、`Coupon` 及 `Description`（除非显式编辑），并同步维护 `MnemonicCode`。
- **证据与源码位置**：
  - 旧版：`D:\20_Projects\nexpos\money-pos\money-pos\qk-money-app\money-app-biz\src\main\java\com\money\feature\gms\application\product\GmsGoodsServiceImpl.java`（L149-L181）
  - 新版：`src/NexPOS.Application/Goods/GoodsManagementService.cs`（L515-L522）、`src/NexPOS.Application/Goods/GoodsDtos.cs`（L35-L50）、`src/NexPOS.Desktop/ProductEditorWindow.xaml.cs`（L64-L82）
- **业务影响与关联范围**：直接破坏商品加权平均成本（WMA）、后续销售订单成本快照、销售利润/商品利润报表、毛利审计及库存资产估值（关联 S1-02、S1-07、S1-09 与 S2 成本守恒闭环）。
- **根因**：`Product.Update` 接收全量字段且 `UpdateProductAsync` 未保留实体原值；`ProductView` 缺少 `Description`。
- **推荐整改方向**：`UpdateProductAsync` 保留原 `AvgCostPrice`、`LastPurchasePrice`、`Pic`、`VipPrice`、`Coupon`（或提供专用局部更新方法）；`ProductView` 补齐 `Description` 并在编辑窗回填；补充「入库后编辑商品不丢成本价」的集成回归测试。
- **状态**：`FIXED_PENDING_VERIFY`（S4 已整改，待 S5 定向复核）

---

### DEF-002 — 商品 Excel 模板下载、智能矩阵批量导入与全量导出功能完全缺失
- **发现阶段与领域**：S1-01 / 商品资料、分类与品牌价格矩阵
- **问题性质**：迁移遗漏缺陷
- **严重程度**：**P1 — 重大缺陷**
- **业务场景及触发条件**：门店批量新建/更新商品及会员等级价矩阵、下载含品牌/分类/状态下拉的商品导入模板、或导出全量商品资料及价格矩阵。
- **迁移前业务行为**：`GmsGoodsExcelController` 提供 `POST /gms/goods/import`、`GET /gms/goods/template`、`GET /gms/goods/export`，由 `GmsGoodsExcelManager`（动态表头脱壳、自动建档品牌/分类、双轨价券解析）与 `GmsGoodsExcelReadService`（动态会员价表头与下拉校验）实现。
- **迁移后实际行为**：全仓无商品 Excel 导入、模板下载、全量导出服务与 UI 入口；`DECISIONS.md` 中无批准移除该功能的记录。
- **预期正确行为**：按 D-022 / D-026 完整迁移商品 Excel 模板下载、含价格矩阵批量导入与全量导出能力（或由用户明确批准延后/取消）。
- **证据与源码位置**：
  - 旧版：`GmsGoodsExcelController.java`（L1-L46）、`GmsGoodsExcelManager.java`（L1-L308）、`GmsGoodsExcelReadService.java`（L1-L165）
  - 新版：`src/` 全文检索 `GoodsExcel|ProductExcel|ImportGoods|ExportGoods` 为 0 命中。
- **业务影响与关联范围**：门店大量商品建档与批量调价能力缺失，只能逐条手工录入。
- **根因**：P2.2 / R3.2 迁移切片漏迁非基础 CRUD 控制器 `GmsGoodsExcelController`。
- **推荐整改方向**：在 `NexPOS.Application.Goods` 与 `GoodsManagementPage` 补齐原生 `.xlsx` 模板下载、矩阵导入与全量导出（可复用现有会员/库存原生 xlsx 模式）。
- **状态**：`FIXED_PENDING_VERIFY`（S4 已整改，待 S5 定向复核）

---

### DEF-003 — 商品状态枚举与旧版三态（`SALE` / `SOLD_OUT` / `UN_SHELVE`）不一致，导致迁移商品无法编辑保存且入库不自动恢复 `SOLD_OUT`
- **发现阶段与领域**：S1-01 / 商品资料、分类与品牌价格矩阵
- **问题性质**：迁移回归缺陷
- **严重程度**：**P1 — 重大缺陷**
- **业务场景及触发条件**：
  1. 编辑从 V1.0.14 备份迁移过来、状态为 `SOLD_OUT` 或 `UN_SHELVE` 的历史商品并点击保存；
  2. 对状态为 `SOLD_OUT` 的商品执行采购入库。
- **迁移前业务行为**：`GoodsStatus.java` 定义 `SALE`、`SOLD_OUT`、`UN_SHELVE` 三态。
- **迁移后实际行为**：
  1. `LegacyMoneyPosMigrationService.cs:601` 将历史状态原样写入 `product.status`，`SystemDictService.cs:338-339` 与 `InventoryManagementService.cs:384` 也依赖 `SOLD_OUT` / `UN_SHELVE`；
  2. 但 `Product.cs:11-12,142` 的 `SetStatus` 仅允许 `SALE` 和 `DISABLED`，对 `SOLD_OUT` / `UN_SHELVE` 直接抛出 `ValidationFailed`；`ProductEditorWindow` 编辑保存时透传 `_original.Status` 必然失败；
  3. `Product.ApplyInbound`（L171）仅在 `Status == DISABLED` 时恢复为 `SALE`，对 `SOLD_OUT` 不恢复。
- **预期正确行为**：统一商品状态枚举口径（完整兼容 `SALE`、`SOLD_OUT`、`UN_SHELVE`，若保留 `DISABLED` 需明确与 `UN_SHELVE` 的映射关系），确保迁移商品可正常编辑、启停及入库恢复在售。
- **证据与源码位置**：
  - 旧版：`GoodsStatus.java`（L1-L23）
  - 新版：`src/NexPOS.Domain/Goods/Product.cs`（L11-L12, L139-L148, L171-L174）、`src/NexPOS.Infrastructure/Migration/LegacyMoneyPosMigrationService.cs`（L601）、`src/NexPOS.Application/Inventory/InventoryManagementService.cs`（L384）、`src/NexPOS.Application/System/SystemDictService.cs`（L338-L339）
- **业务影响与关联范围**：真实备份迁移后的售罄/下架商品无法在后台正常编辑保存；影响 S1-02 入库状态流转与 S1-07 收银在售过滤。
- **根因**：P2.2 初期自创 `DISABLED` 替代 `SOLD_OUT` / `UN_SHELVE`，后续迁移器与库存/字典模块又沿用了旧版枚举。
- **推荐整改方向**：统一对齐旧版 `SALE` / `SOLD_OUT` / `UN_SHELVE` 三态（兼容处理历史 `DISABLED`），同步修正 `Product.SetStatus`、`Product.ApplyInbound` 及界面启停切换。
- **状态**：`FIXED_PENDING_VERIFY`（S4 已整改，待 S5 定向复核）

---

### DEF-004 — 套餐商品编辑缺少旧版防降级护城河，允许将已有子品的套餐静默降级为普通商品
- **发现阶段与领域**：S1-01 / 商品资料、分类与品牌价格矩阵
- **问题性质**：迁移回归缺陷
- **严重程度**：**P1 — 重大缺陷**
- **业务场景及触发条件**：编辑一个已配置 `product_combo` 子品明细的套餐商品时取消勾选「组合套餐」并保存。
- **迁移前业务行为**：`GmsGoodsServiceImpl.update`（L163-L175）强制锁死：若原商品 `isCombo == 1`，无视入参强制保持 `isCombo = 1`（“曾经是套餐，永远是套餐”），防止套餐幽灵降级。另删除套餐本身时，旧版仅拦截被其他套餐作为子品引用的商品（`hasReferencedSubGoodsOutside`），删除套餐自身时级联清理其 `gms_goods_combo`。
- **迁移后实际行为**：`GoodsManagementService.UpdateProductAsync` 直接用 `request.IsCombo` 覆盖 `product.IsCombo`，可将套餐改为普通商品且残留 `product_combo` 脏记录；另 `RemoveProductAsync`（L560）拦截 `c.ComboGoodsId == id || c.SubGoodsId == id`，导致有子品的套餐无法直接删除。
- **预期正确行为**：保留旧版套餐防降级约束（已有套餐身份禁止静默改为非套餐）；明确套餐删除级联规则与子品引用保护一致。
- **证据与源码位置**：
  - 旧版：`GmsGoodsServiceImpl.java`（L163-L175, L208-L216）、`GmsGoodsComboService.java`（L65-L72）
  - 新版：`src/NexPOS.Application/Goods/GoodsManagementService.cs`（L515-L522, L559-L563）
- **业务影响与关联范围**：套餐被降级后在收银结算与退款时将不再走套餐子品扣库/回库逻辑，造成库存错账（关联 S1-02、S1-07、S1-08）。
- **根因**：`UpdateProductAsync` 未复刻旧版 `originalIsCombo == 1` 守卫。
- **推荐整改方向**：在 `UpdateProductAsync` 锁定已为套餐的商品不可降级为普通商品（UI 编辑窗亦禁用勾选变更）；对齐删除守卫仅阻止被其他套餐引用的子品。
- **状态**：`FIXED_PENDING_VERIFY`（S4 已整改，待 S5 定向复核）

---

### DEF-005 — 商品分类缺少重名校验，且按父分类筛选商品未包含子分类商品
- **发现阶段与领域**：S1-01 / 商品资料、分类与品牌价格矩阵
- **问题性质**：迁移回归缺陷
- **严重程度**：**P2 — 一般缺陷**
- **业务场景及触发条件**：
  1. 新增或编辑商品分类时输入已存在的分类名称；
  2. 在商品档案页左侧点击包含子分类的父分类节点。
- **迁移前业务行为**：`GmsGoodsCategoryServiceImpl.add/update` 校验分类名称唯一（重复抛 `"商品类别已存在"`）；`GmsGoodsServiceImpl.list` 调用 `gmsGoodsCategoryService.getAllSubId(categoryId)`，按父分类查询包含全部子孙分类商品。
- **迁移后实际行为**：`GoodsManagementService.AddCategoryAsync/UpdateCategoryAsync` 无重名校验、`product_category` 无名称唯一索引；`GoodsManagementPage.xaml.cs:206-209` 仅做 `x.CategoryId == _selectedCategoryId.Value` 精确匹配，父分类下无法看到子分类商品。
- **预期正确行为**：分类新增/编辑拒绝重名；按父分类筛选包含该分类及其全部下级子分类商品。
- **证据与源码位置**：
  - 旧版：`GmsGoodsCategoryServiceImpl.java`（L46-L49, L73-L76, L197-L220）、`GmsGoodsServiceImpl.java`（L53-L56）
  - 新版：`src/NexPOS.Application/Goods/GoodsManagementService.cs`（L390-L430）、`src/NexPOS.Desktop/Admin/Pages/GoodsManagementPage.xaml.cs`（L206-L209）
- **业务影响与关联范围**：易产生同名重复分类；多级分类场景下商品检索遗漏。
- **根因**：迁移分类 CRUD 与前端过滤逻辑时漏做重名检查与子树展开。
- **推荐整改方向**：补充分类名称查重（兼容已有历史数据）与 `GoodsManagementPage` 子分类 ID 集合递归筛选。
- **状态**：`FIXED_PENDING_VERIFY`（S4 已整改，待 S5 定向复核）

---

### DEF-006 — 商品助记码（`mnemonic_code`）未自动生成，且品牌/分类/商品媒体上传至 `assets/` 的交互闭环缺失
- **发现阶段与领域**：S1-01 / 商品资料、分类与品牌价格矩阵
- **问题性质**：迁移遗漏缺陷
- **严重程度**：**P2 — 一般缺陷**
- **业务场景及触发条件**：
  1. 新增或修改商品名称后，在后台或收银台按拼音首字母助记码检索商品；
  2. 为品牌/分类/商品上传图片并按 D-020 保存至独立数据目录 `assets/`。
- **迁移前业务行为**：`GmsGoodsServiceImpl.add/update` 自动通过 `PinyinUtil.getFirstLetter(name)` 生成 `mnemonicCode`；品牌与分类支持上传图片并由 `localOSS` 管理生命周期（含事务回滚清理与提交后删旧图）。
- **迁移后实际行为**：`Product.Create` / `UpdateProductAsync` 始终传入 `pinyin: null, mnemonicCode: null, pic: null`；`BrandEditorWindow` / `CategoryEditorWindow` 仅提供纯文本路径框，无选择文件并拷贝至 `assets/` 的闭环；`ProductEditorWindow` 无图片字段。
- **预期正确行为**：新增/编辑商品自动生成拼音首字母 `MnemonicCode`；按 D-020 提供品牌/分类/商品图片选择上传至 `assets/` 并保存相对路径的能力（或明确确认是否仅保留只读兼容）。
- **证据与源码位置**：
  - 旧版：`GmsGoodsServiceImpl.java`（L131, L179）、`GmsBrandServiceImpl.java`（L60-L135）、`GmsGoodsCategoryServiceImpl.java`（L53-L148）
  - 新版：`src/NexPOS.Domain/Goods/Product.cs`（L57-L60）、`src/NexPOS.Application/Goods/GoodsManagementService.cs`（L515-L522）、`src/NexPOS.Desktop/BrandEditorWindow.xaml.cs`（L44-L46）、`src/NexPOS.Desktop/CategoryEditorWindow.xaml.cs`（L24-L26）
- **业务影响与关联范围**：新录入商品无法通过拼音首字母快速搜索（影响收银台效率）；品牌/分类/商品无法通过 UI 正常上传图片。
- **根因**：迁移时未引入拼音首字母生成逻辑及通用 `assets/` 文件上传服务。
- **推荐整改方向**：补充商品拼音首字母 `MnemonicCode` 自动生成；补齐图片选择→写入 `assets/`→相对路径落库能力。
- **状态**：`FIXED_PENDING_VERIFY`（S4 已整改，待 S5 定向复核）

---

### DEF-007 — 套餐子品配置弹窗需手工输入商品 ID，且未拦截将套餐作为子品的嵌套配置
- **发现阶段与领域**：S1-01 / 商品资料、分类与品牌价格矩阵
- **问题性质**：新增实现缺陷
- **严重程度**：**P2 — 一般缺陷**
- **业务场景及触发条件**：在后台「套餐管理 → 配置子品」中为套餐添加子商品。
- **迁移前业务行为**：旧版前端通过商品搜索选择器选取非套餐子商品并设置数量。
- **迁移后实际行为**：
  1. `ComboEditorWindow.xaml.cs:34` 要求手工输入 `SubGoodsId` 数据库整数 ID，无商品检索选择控件；
  2. `GoodsManagementService.AddComboItemAsync` 仅校验 `subProduct` 存在且非自身，未拦截 `subProduct.IsCombo == true`（允许套餐嵌套套餐，与收银单层套餐扣库假设冲突）。
- **预期正确行为**：通过商品搜索选择器选取子商品；后端禁止将组合套餐作为子商品添加到另一套餐中。
- **证据与源码位置**：
  - 新版：`src/NexPOS.Desktop/ComboEditorWindow.xaml.cs`（L32-L49）、`src/NexPOS.Application/Goods/GoodsManagementService.cs`（L594-L608）
- **业务影响与关联范围**：门店日常无法直接通过商品名称/条码配置套餐子品；若误配嵌套套餐将导致收银扣库不展开内层子品。
- **根因**：P2.2 初期简易弹窗未在 R3.2 升级为 `SmartGoodsSelector`；后端缺少 `!subProduct.IsCombo` 校验。
- **推荐整改方向**：后端 `AddComboItemAsync` 拒绝 `subProduct.IsCombo`；前端 `ComboEditorWindow` 替换为商品搜索选择组件。
- **状态**：`FIXED_PENDING_VERIFY`（S4 已整改，待 S5 定向复核）

---

### DEF-008 — 周转预警阈值硬编码（3/14/60 天），未读取 `BusinessStrategy` 门店策略配置且今日快照不刷新
- **发现阶段与领域**：S1-02 / 库存、进销存单据与周转分析
- **问题性质**：迁移回归缺陷
- **严重程度**：**P1 — 重大缺陷**
- **业务场景及触发条件**：管理员在「系统管理 → 门店策略」修改采购提前期（`TurnoverLeadTime`）、目标备货天数（`TurnoverTargetDays`）或滞销天数（`DeadStockDays`）后查看周转预警；或当日发生销售/入库后重新查看周转预警趋势。
- **迁移前业务行为**：`GmsTurnoverServiceImpl.java`（L36-L46）动态读取 `sys_strategy` 中的三个周转参数；`GmsTurnoverSnapshotRefreshTask.java` 在启动及每 5 分钟刷新当日快照。
- **迁移后实际行为**：
  1. 尽管 R3.9 已在 `business_strategy` 表新增三项周转参数，但 `InventoryManagementService.ComputeWarningsAsync`（L404, L413, L417）仍硬编码 `60`、`3m`、`14m`，策略配置完全不生效；
  2. `GetTurnoverWarningsAsync`（L343）仅在当日尚无快照时插入一次，之后全天不再更新当日快照，且未接入 `BackgroundSchedulerService` 定时刷新。
- **预期正确行为**：周转预警实时读取 `BusinessStrategy` 中的 `TurnoverLeadTime` / `TurnoverTargetDays` / `DeadStockDays`（缺省时回退 3 / 14 / 60）；当日快照支持按策略/业务变化更新。
- **证据与源码位置**：
  - 旧版：`GmsTurnoverServiceImpl.java`（L36-L46）、`GmsTurnoverSnapshotRefreshTask.java`（L1-L46）
  - 新版：`src/NexPOS.Application/Inventory/InventoryManagementService.cs`（L340-L351, L404-L420）
- **业务影响与关联范围**：门店策略中的周转算法参数成为无效配置；当日预警趋势快照过时（关联 S1-10 策略配置与后台调度）。
- **根因**：P2.3 阶段先硬编码实现周转算法，R3.9 补齐策略字段后未回接至 `InventoryManagementService`。
- **推荐整改方向**：在 `ComputeWarningsAsync` 读取 `BusinessStrategy` 三参数；`GetTurnoverWarningsAsync` 及后台调度支持更新当日既有快照记录。
- **状态**：`FIXED_PENDING_VERIFY`（S4 已整改，待 S5 定向复核）

---

### DEF-009 — 周转预警快照的高频商品字段格式与旧版/迁移数据不兼容（JSON vs 分号分隔）
- **发现阶段与领域**：S1-02 / 库存、进销存单据与周转分析
- **问题性质**：迁移回归缺陷
- **严重程度**：**P1 — 重大缺陷**
- **业务场景及触发条件**：从 V1.0.14 真实备份迁移历史 `gms_turnover_warning_snapshot` 数据后，打开「决策看板 → 周转预警」查看近 30 天趋势与高频黑榜。
- **迁移前业务行为**：`gms_turnover_warning_snapshot` 的 `top_replenish_goods_json` / `top_dead_stock_goods_json` 存储 `WarningItemVO` JSON 数组，读取时用 `JSONUtil.toList(...)` 解析 `goodsName`。
- **迁移后实际行为**：`LegacyMoneyPosMigrationService.cs`（L704-L705）将旧版 JSON 原样写入 `top_replenish_goods` / `top_dead_stock_goods`（空时写 `"[]"`）；但 `InventoryManagementService`（L345-L346, L431-L434）写入时用 `string.Join(';', ...)`，读取时仅用 `Split(';')`，导致历史迁移快照的整段 JSON 或 `"[]"` 被直接当作商品名计入高频黑榜。
- **预期正确行为**：统一快照高频商品存储与解析格式（同时兼容旧版 JSON 数组与分号分隔文本），确保迁移后高频黑榜准确统计商品名称。
- **证据与源码位置**：
  - 旧版：`GmsTurnoverServiceImpl.java`（L110-L122）
  - 新版：`src/NexPOS.Infrastructure/Migration/LegacyMoneyPosMigrationService.cs`（L704-L705）、`src/NexPOS.Application/Inventory/InventoryManagementService.cs`（L345-L346, L431-L434）
- **业务影响与关联范围**：真实备份迁移后周转预警高频补货/滞销黑榜展示乱码，失去决策参考价值（关联 S1-11 历史迁移）。
- **根因**：P2.3 简化存储格式为分号串，R4.1 迁移器直接导入了旧版 JSON 字段。
- **推荐整改方向**：`SplitNames` 兼容识别 JSON 数组（提取 `goodsName`）与分号分隔格式，或统一回退为标准 JSON 存储。
- **状态**：`FIXED_PENDING_VERIFY`（S4 已整改，待 S5 定向复核）

---

### DEF-010 — 进销存财报报损列聚合 `SCRAP` 而报损单实际写入 `OUTBOUND`，导致报损数据恒为 0
- **发现阶段与领域**：S1-02 / 库存、进销存单据与周转分析
- **问题性质**：历史遗留缺陷
- **严重程度**：**P1 — 重大缺陷**
- **业务场景及触发条件**：执行报损出库单后，在「库存管理 → 进销报表」查询该时间段进销存财报。
- **迁移前业务行为**：旧版 `GmsInventoryDocServiceImpl.executeDoc` 报损流水写入 `type = "OUTBOUND"`，而 `GmsStockAnalysisServiceImpl` 统计报损列时按 `type = 'SCRAP'` 聚合，旧版已存在口径错位。
- **迁移后实际行为**：新版 1:1 继承了该行为——`InventoryManagementService.ExecuteDocAsync` 报损流水写入 `Type = "OUTBOUND"`，`GetStockAnalysisReportAsync`（L314）仍按 `x.Type == "SCRAP"` 聚合，导致所有报损出库均未计入 `ScrapQty` 与 `LossAmount`。
- **预期正确行为**：客观登记该历史缺陷，待 S3 汇总阶段由用户裁决保持 1:1 兼容还是统一将 `OUTBOUND` 与 `SCRAP` 合并计入报损列。
- **证据与源码位置**：
  - 旧版：`GmsInventoryDocServiceImpl.java`（L153）、`GmsStockAnalysisServiceImpl.java`（L38）
  - 新版：`src/NexPOS.Application/Inventory/InventoryManagementService.cs`（L165, L314）
- **业务影响与关联范围**：报损出库的件数与金额在进销存财报中全部丢失（仅体现在总净变动 `NetChangeQty` 中）。
- **根因**：旧版单据写入与财报查询使用的类型枚举未统一。
- **推荐整改方向**：待用户确认后，在 `GetStockAnalysisReportAsync` 中同时纳入 `OUTBOUND` 与 `SCRAP`。
- **状态**：`NEED_CONFIRM`

---

### DEF-011 — 报损单同商品重复行存在跟踪库存陈旧风险，且库存写服务缺少套餐商品服务端守卫
- **发现阶段与领域**：S1-02 / 库存、进销存单据与周转分析
- **问题性质**：迁移回归缺陷
- **严重程度**：**P2 — 一般缺陷**
- **业务场景及触发条件**：
  1. 同一张报损单（`OUTBOUND`）包含同一商品的多条明细行；
  2. 通过服务端接口对组合套餐商品执行入库/盘点/报损或手工改库存。
- **迁移前业务行为**：旧版 `GmsInventoryDocServiceImpl` 报损 CAS 扣减后重新 `selectById` 回读真实库存计算 `afterStock` 与 `preStock`；`GmsGoodsStockService.updateStock` 针对套餐商品穿透原子更新子品库存。
- **迁移后实际行为**：
  1. `InventoryManagementService.ExecuteDocAsync`（L129-L144）在 `OUTBOUND` 分支执行 `DeductStockAtomicallyAsync`（原始 SQL 绕过 EF 跟踪）后未更新或重读 `product.Stock`，同单重复 `GoodsId` 会基于旧 `preStockTrunc` 校验库存并算出错误的 `preStock`/`afterStock` 快照；
  2. `ExecuteDocAsync` 与 `ManualAdjustAsync` 均未在服务端校验或穿透处理 `product.IsCombo`。
- **预期正确行为**：报损 CAS 后同步扣减/重读实时库存（或同单合并/拦截重复商品）；服务端明确拦截对套餐直接做入库/盘点/报损，手工改库存按旧版穿透子品或显式禁止。
- **证据与源码位置**：
  - 旧版：`GmsInventoryDocServiceImpl.java`（L123-L128）、`GmsGoodsStockService.java`（L43-L77）
  - 新版：`src/NexPOS.Application/Inventory/InventoryManagementService.cs`（L129-L144, L201-L227）
- **业务影响与关联范围**：同单重复报损行会写出错误的库存变动前后快照；误调套餐库存接口会导致套餐配额与子品实物库存脱节。
- **根因**：EF `ExecuteUpdateAsync` 未刷新已跟踪实体；服务端仅依赖前端 `SearchGoodsAsync` 过滤套餐。
- **推荐整改方向**：报损单对同商品行先合并或 CAS 后显式刷新内存库存；服务端对 `product.IsCombo` 增加显式守卫。
- **状态**：`FIXED_PENDING_VERIFY`（S4 已整改，待 S5 定向复核）

---

### DEF-012 — 库存单号与呆滞天数混用 UTC 与本地时间，且手工调整单号 `SG` 无防冲突后缀
- **发现阶段与领域**：S1-02 / 库存、进销存单据与周转分析
- **问题性质**：迁移回归缺陷
- **严重程度**：**P2 — 一般缺陷**
- **业务场景及触发条件**：门店在本地时间 00:00–08:00（UTC 跨日窗口）提交入库/盘点/报损/手工调库存单，或计算商品呆滞天数；或在 1 秒内连续两次手工改库存。
- **迁移前业务行为**：单号时间戳采用门店本地时间 `LocalDateTime.now()` + 4 位随机数；呆滞天数按本地日期计算。
- **迁移后实际行为**：`BuildDocNo`（L446）与 `ManualAdjustAsync`（L214）均使用 `DateTime.UtcNow`（比东八区晚 8 小时，导致夜间单号日期错日）；`SG` 单号无随机后缀，同秒连续手工调整单号重复；`ComputeWarningsAsync`（L403）用本地 `DateTime.Today` 减去 UTC `lastSale.Value.Date`，跨午夜偏差 1 天。
- **预期正确行为**：单号时间戳与营业日/呆滞天数按门店本地时间统一计算（符合 `MIGRATION_CONTRACT.md` 3.5），手工调库存单号增加随机/序号后缀防重。
- **证据与源码位置**：
  - 旧版：`GmsInventoryDocServiceImpl.java`（L44, L51）、`GmsTurnoverServiceImpl.java`（L51）
  - 新版：`src/NexPOS.Application/Inventory/InventoryManagementService.cs`（L214, L403, L446）
- **业务影响与关联范围**：00:00–08:00 单据编号日期与营业日不符；同秒手工调库存日志单号碰撞。
- **根因**：直接格式化 `DateTime.UtcNow` 构造面向用户的单号与日期差。
- **推荐整改方向**：单号与日期差统一转换为 `DateTime.Now` / `ToLocalTime().Date`，`SG` 单号追加 4 位随机数。
- **状态**：`FIXED_PENDING_VERIFY`（S4 已整改，待 S5 定向复核）

---

### DEF-013 — 会员「累计消费 Top50」排行与列表多维排序因大小写失配全部退化失效
- **发现阶段与领域**：S1-03 / 会员档案、画像排行与会员合并
- **问题性质**：迁移回归缺陷
- **严重程度**：**P1 — 重大缺陷**
- **业务场景及触发条件**：
  1. 在「会员管理 → 会员排行」查看「累计消费 Top50」（`GetRanksAsync("consumeAmount")`）；
  2. 在「会员管理 → 会员档案」按累计消费（`consumeAmount`）、消费次数（`consumeTimes`）或退单次数（`cancelTimes`）排序。
- **迁移前业务行为**：`UmsMemberController` 提供独立的 `/rank/consume`（按 `consume_amount` 降序）、`/rank/balance`、`/rank/frequency` 排行；会员列表按用户指定字段排序。
- **迁移后实际行为**：
  1. `MemberManagementService.GetRanksAsync`（L155-L165）对 `kind.ToLowerInvariant()` 做 `switch`，但分支标签写作驼峰 `"consumeAmount"`（永不命中 `"consumeamount"`），导致累计消费 Top50 恒落入 `_` 分支，按 `ConsumeTimes`（频次）排序；
  2. `NormalizeSortField`（L793-L796）返回全小写字符串，而 `ListMembersAsync`（L81-L87）匹配驼峰 `"consumeAmount"` / `"consumeTimes"` / `"cancelTimes"`，导致三种排序全部落入 `_` 分支按 `UpdateTime` 排序。
- **预期正确行为**：累计消费排行严格按 `ConsumeAmount` 降序取 Top50；会员列表排序准确响应 `consumeAmount` / `consumeTimes` / `cancelTimes` / `updateTime` 及升降序。
- **证据与源码位置**：
  - 旧版：`UmsMemberController.java`（L102-L120）、`UmsMemberProfileService.java`（L108-L112）
  - 新版：`src/NexPOS.Application/Members/MemberManagementService.cs`（L79-L88, L155-L165, L793-L796）
- **业务影响与关联范围**：高价值消费会员排行榜结果错误，会员档案分析排序失效。
- **根因**：`ToLowerInvariant()` 转换后与驼峰字面量比对。
- **推荐整改方向**：将 `switch` 分支标签统一改为全小写（`"consumeamount"` / `"consumetimes"` / `"canceltimes"`）并补充排序与消费排行断言测试。
- **状态**：`FIXED_PENDING_VERIFY`（S4 已整改，待 S5 定向复核）

---

### DEF-014 — 编辑会员保存时可能静默丢失字典外历史等级码或未开放品牌的既有等级
- **发现阶段与领域**：S1-03 / 会员档案、画像排行与会员合并
- **问题性质**：迁移回归缺陷
- **严重程度**：**P2 — 一般缺陷**
- **业务场景及触发条件**：编辑从 V1.0.14 迁移的会员档案，该会员持有 `member_level` 字典外历史等级码（如 `HJ_VIP` / `BJ_VIP`，见 FIX-006），或持有某品牌等级但该品牌当前未配置开放等级。
- **迁移前业务行为**：编辑保存保留未修改的既有品牌等级码，不因字典缺项或展示过滤丢失原始 code。
- **迁移后实际行为**：`MemberEditorWindow.xaml.cs`（L123-L137）在 `!row.HasOptions` 或按 `DisplayName` 未在 `_catalog.Levels` 中找到匹配项时直接 `continue` 跳过；后端 `SaveBrandLevelsAsync` 执行全删全增，导致原有 `member_brand_level` 被静默清除。
- **预期正确行为**：未修改或无法从中文名反查的既有品牌等级码应原样回传原 `existingCode`，不得静默清空。
- **证据与源码位置**：
  - 新版：`src/NexPOS.Desktop/Members/MemberEditorWindow.xaml.cs`（L47-L95, L121-L137）、`src/NexPOS.Application/Members/MemberManagementService.cs`（L723-L744）
- **业务影响与关联范围**：历史迁移会员被修改姓名/备注后，其历史品牌会员等级可能静默丢失，进而导致收银台无法享受会员价（关联 S1-07）。
- **根因**：前端以 `DisplayName` 字符串反查 `_catalog.Levels` 且跳过 `!row.HasOptions`。
- **推荐整改方向**：前端行模型保留 `OriginalCode` 并按 `(Code, DisplayName)` 绑定选项；未变更或 `!HasOptions` 时保留原等级码。
- **状态**：`FIXED_PENDING_VERIFY`（S4 已整改，待 S5 定向复核）

---

### DEF-015 — 老会员批量导入在存在同名等级显示名时直接抛异常中断
- **发现阶段与领域**：S1-03 / 会员档案、画像排行与会员合并
- **问题性质**：新增实现缺陷
- **严重程度**：**P2 — 一般缺陷**
- **业务场景及触发条件**：`member_level` 字典中存在两个不同 `LevelCode` 共享相同 `DisplayName` 时执行老会员 Excel 导入。
- **迁移前业务行为**：`UmsMemberImportService.java`（L78-L80）使用循环 `dictReverseMap.put(val, key)` 容错覆盖，不抛异常。
- **迁移后实际行为**：`MemberManagementService.cs`（L368）使用 `levels.ToDictionary(x => x.DisplayName, x => x.LevelCode)`，遇到重复 `DisplayName` 直接抛出 `ArgumentException` 并回滚整批导入。
- **预期正确行为**：使用分组/循环容错构建反查映射，避免因字典显示名重复导致导入崩溃。
- **证据与源码位置**：
  - 旧版：`UmsMemberImportService.java`（L78-L80）
  - 新版：`src/NexPOS.Application/Members/MemberManagementService.cs`（L368）
- **业务影响与关联范围**：多品牌存在同名等级名称（如均叫「VIP」）时，老会员批量导入直接失败。
- **根因**：LINQ `ToDictionary` 未处理重复键。
- **推荐整改方向**：改为按 `SortOrder` 排序后使用 `TryAdd` 或字典赋值构建反查表。
- **状态**：`FIXED_PENDING_VERIFY`（S4 已整改，待 S5 定向复核）

---

### DEF-016 — `MemberAssetBenefitService` 全服务缺失 Application 层权限校验
- **发现阶段与领域**：S1-04 & S1-05 / 会员储值充值与会员品牌权益管理
- **问题性质**：迁移回归缺陷
- **严重程度**：**P1 — 重大缺陷**
- **业务场景及触发条件**：任意无充值/红冲/权益管理权限的账号（如仅拥有商品查看权限）调用 `MemberAssetBenefitService` 的充值、红冲、权益档位/权益包 CRUD、权益购买/提货/退货/取消升级计划等方法。
- **迁移前业务行为**：`UmsMemberAssetController`、`UmsMemberBenefitController` 全部端点均标注 `@PreAuthorize`（`umsMember:recharge`、`umsMember:void`、`memberBenefit:tier`、`memberBenefit:operate/manage` 等）。
- **迁移后实际行为**：`MemberAssetBenefitService.cs`（2,121 行）仅用 `_session` 解析操作人用户名，全程 **0 次**调用 `EnsurePermission`，违反 D-018 / D-022“所有业务入口须在 Application 层二次校验权限”。
- **预期正确行为**：按对应业务权限在 Application 层显式校验（充值、红冲、权益配置、权益办理分权拦截）。
- **证据与源码位置**：`src/NexPOS.Application/Members/MemberAssetBenefitService.cs`（全文件检索 `EnsurePermission` 为 0 命中）vs 旧版 `UmsMemberAssetController.java`、`UmsMemberBenefitController.java`。
- **推荐整改方向**：按操作类别补齐 Application 层权限守卫与越权拒绝集成测试。
- **状态**：`FIXED_PENDING_VERIFY`（S4 已整改，待 S5 定向复核）

---

### DEF-017 — `COUPON` 会员券充值红冲未读取 `GiftCoupon` 导致历史迁移单扣错券额，且红冲流水类型变为 `VOID`
- **发现阶段与领域**：S1-04 / 会员储值充值、红冲与负向扣减
- **问题性质**：迁移回归缺陷
- **严重程度**：**P1 — 重大缺陷**
- **业务场景及触发条件**：红冲一张从 V1.0.14 迁移的 `COUPON` 类型充值单（旧版 `amount` 存实收现金、`gift_coupon` 存发放券面额），或按旧版 `REVERSAL` 筛选红冲流水。
- **迁移前业务行为**：`UmsMemberRechargeService.java`（L56-L62, L152-L153, L136/146/160/197）红冲 `COUPON` 时按 `giftCoupon > 0 ? giftCoupon : amount` 扣回券额，且所有红冲流水 `operateType = "REVERSAL"`。
- **迁移后实际行为**：`MemberAssetBenefitService.cs`（L393）直接按 `-order.Amount` 扣减会员券，忽略 `order.GiftCoupon`；红冲流水 `OperateType` 写入 `"VOID"`（与历史 `"REVERSAL"` 割裂）。
- **预期正确行为**：`COUPON` 红冲优先取 `order.GiftCoupon > 0 ? order.GiftCoupon : order.Amount` 兼容历史迁移单；统一红冲流水 `OperateType` 口径（`REVERSAL` 或查询双兼容）。
- **证据与源码位置**：`src/NexPOS.Application/Members/MemberAssetBenefitService.cs`（L186-L191, L374-L418）vs 旧版 `UmsMemberRechargeService.java`（L56-L62, L152-L160）。
- **推荐整改方向**：红冲 `COUPON` 改为扣减 `order.GiftCoupon > 0m ? order.GiftCoupon : order.Amount`，并统一流水操作码。
- **状态**：`FIXED_PENDING_VERIFY`（S4 已整改，待 S5 定向复核）

---

### DEF-018 — 充值红冲未校验会员已删除/已合并状态，且未强制红冲原因非空
- **发现阶段与领域**：S1-04 / 会员储值充值、红冲与负向扣减
- **问题性质**：迁移回归缺陷
- **严重程度**：**P2 — 一般缺陷**
- **业务场景及触发条件**：对已删除或已合并会员的历史充值单执行红冲，或红冲时不填原因。
- **迁移前业务行为**：`UmsMemberAssetController.java:68` 强制 `reason` 非空；`UmsMemberRechargeService.java:123` 使用 `selectActiveByIdForUpdate` 拒绝已删除/已合并会员。
- **迁移后实际行为**：`MemberAssetBenefitService.VoidRechargeAsync`（L344-L368）允许空 `reason`，且未校验 `member.Deleted`。
- **预期正确行为**：红冲前校验 `reason` 非空且会员未删除/未合并。
- **证据与源码位置**：`src/NexPOS.Application/Members/MemberAssetBenefitService.cs`（L344-L368）。
- **推荐整改方向**：补齐 `string.IsNullOrWhiteSpace(reason)` 与 `member.Deleted` 拦截。
- **状态**：`FIXED_PENDING_VERIFY`（S4 已整改，待 S5 定向复核）

---

### DEF-019 — 会员权益提货与提货退货漏写库存单据（`inventory_doc`），且未展开组合套餐子品库存
- **发现阶段与领域**：S1-05 / 会员品牌权益管理
- **问题性质**：迁移回归缺陷
- **严重程度**：**P1 — 重大缺陷**
- **业务场景及触发条件**：会员办理商品寄存（`QUANTITY`）提货、金额权益（`AMOUNT`）提货或提货退货，尤其是提货商品为组合套餐时。
- **迁移前业务行为**：旧版统一经 `GmsStockCommandService`（`MP-` / `MPR-`）扣/回库，既写 `gms_stock_log` 也写 `gms_inventory_doc` / `_item`，并自动展开组合套餐扣减/回补子品实物库存。
- **迁移后实际行为**：`MemberAssetBenefitService`（L1028-L1035, L1085-L1090, L1412-L1425, L1536-L1546）仅写 `stock_log`，完全不写 `inventory_doc`/`inventory_doc_item`，且直接对 `goods.Id` 扣/回库，不展开套餐子品。
- **预期正确行为**：权益提货与退货统一复用库存单据与套餐子品扣/回库逻辑，确保库存单据审计与实物库存守恒。
- **证据与源码位置**：旧版 `GmsStockCommandService.java`（L48-L185）vs 新版 `src/NexPOS.Application/Members/MemberAssetBenefitService.cs`（L1028-L1090, L1412-L1546）。
- **推荐整改方向**：抽取共享库存扣/回库协调器供收银与权益提货共用。
- **状态**：`FIXED_PENDING_VERIFY`（S4 已整改，待 S5 定向复核）

---

### DEF-020 — `AMOUNT` 金额权益提货退货未返还补差支付（含会员余额），且按明细行而非整张提货单退款
- **发现阶段与领域**：S1-05 / 会员品牌权益管理
- **问题性质**：迁移回归缺陷
- **严重程度**：**P1 — 重大缺陷**
- **业务场景及触发条件**：会员使用金额权益包提货发生超额补差（特别是用会员余额 `BALANCE` 补差）或一单多品提货后执行提货退货。
- **迁移前业务行为**：D-010 明确 `AMOUNT` 权益提货仅支持整单退款，退货须按整张提货单原子回滚权益抵扣、库存与余额补差资金。
- **迁移后实际行为**：`BatchPickupAmountRightAsync`（L1498-L1515）已真实扣减会员余额补差并将多品拆分为多条 `MemberAmountPickup`；但 `RefundAmountPickupAsync`（L1065-L1108）仅按单条 `pickupId` 返还 `DeductedRightAmount` 与库存，未退回补差余额（`BALANCE`）且允许拆行退回。
- **预期正确行为**：按整张 `batchPickupNo` 整单退回全部明细、库存、权益抵扣额及补差余额支付，并写完整退款流水。
- **证据与源码位置**：`src/NexPOS.Application/Members/MemberAssetBenefitService.cs`（L1065-L1108, L1498-L1560）。
- **推荐整改方向**：改造为按提货单号整单退回，同步回补 `BALANCE` 补差支付与 `MemberTransaction` / `MemberLog`。
- **状态**：`FIXED_PENDING_VERIFY`（S4 已整改，待 S5 定向复核）

---

### DEF-021 — 权益购买、提货及升级计划创建/取消缺少 `request_no` 幂等保护
- **发现阶段与领域**：S1-05 / 会员品牌权益管理
- **问题性质**：迁移遗漏缺陷
- **严重程度**：**P2 — 一般缺陷**
- **业务场景及触发条件**：权益办理、批量提货或创建/取消升级计划发生重复提交/重试。
- **迁移前业务行为**：旧版 `MemberTargetPlanApplicationService`（L24, L33）及权益写命令均要求 `reqId`/`requestNo` 做幂等回放或防重（`INV-10`）。
- **迁移后实际行为**：`CreateTargetPlanAsync`、`BatchPickupQuantityRightsAsync`、`BatchPickupAmountRightAsync`、`RecordTargetContributionAsync` 均无 `requestNo` 幂等校验。
- **预期正确行为**：核心权益写用例支持 `request_no` 幂等防重。
- **证据与源码位置**：旧版 `MemberTargetPlanApplicationService.java`（L20-L35）vs 新版 `MemberAssetBenefitService.cs`。
- **推荐整改方向**：为权益购买、提货、创建/取消计划补齐 `request_no` 唯一键/幂等检查。
- **状态**：`OPEN`（注：`PurchaseAmountRightRequest` 已有 `RequestNo` 幂等；其余权益写用例涉及数据库表新增 `request_no` 唯一列，S4 未擅自变更 Schema，留待 S5/后续迭代确认）

---

### DEF-022 — `MarketingCouponService` 全类缺失权限校验，且营销看板销售额误用吊牌价 `SalePrice`
- **发现阶段与领域**：S1-06 / 营销活动与满减券规则管理
- **问题性质**：迁移回归缺陷
- **严重程度**：**P1 — 重大缺陷**
- **业务场景及触发条件**：
  1. 无权限账号调用满减券规则 CRUD 或批量发券；
  2. 查看「营销管理 → 营销看板」的品类销售额与 Top50 爆品销售额。
- **迁移前业务行为**：批量发券校验 `umsMember:edit`；销售统计以实际成交单价核算。
- **迁移后实际行为**：
  1. `MarketingCouponService` 全类 0 次调用 `EnsurePermission`；
  2. `GetMarketingBoardAsync`（L255）使用 `i.SalePrice * netQty`（吊牌价）而非 `i.GoodsPrice * netQty`（实际成交单价），高估会员价商品销售额（与 D-041 财务重构修正前同类问题）。
- **预期正确行为**：补齐 Application 层权限校验；营销看板统一按实际成交单价 `GoodsPrice`（或明确口径）统计。
- **证据与源码位置**：`src/NexPOS.Application/Marketing/MarketingCouponService.cs`（L34-L265）。
- **推荐整改方向**：补齐 `EnsurePermission` 并将 L255 改为 `i.GoodsPrice * netQty`。
- **状态**：`FIXED_PENDING_VERIFY`（S4 已整改，待 S5 定向复核）

---

### DEF-023 — 会员可用满减券卡包未过滤停用规则，且 `ValidDays` 有效期未生效
- **发现阶段与领域**：S1-06 / 营销活动与满减券规则管理
- **问题性质**：迁移回归缺陷
- **严重程度**：**P2 — 一般缺陷**
- **业务场景及触发条件**：停用某满减券规则或券超过 `ValidDays` 后，在收银台查询会员可用满减券。
- **迁移后实际行为**：`MarketingCouponService.GetMemberAvailableCouponsAsync`（L203-L215）未过滤 `!r.Enabled`，亦未按 `ValidDays` 校验过期。
- **预期正确行为**：明确停用规则与有效期对已发放未核销券的约束口径并在查询/核销两侧一致生效。
- **证据与源码位置**：`src/NexPOS.Application/Marketing/MarketingCouponService.cs`（L193-L220）。
- **推荐整改方向**：过滤停用规则（或由用户确认已发券是否允许继续核销）并在 `ValidDays > 0` 时校验 `GetTime.AddDays(ValidDays) >= now`。
- **状态**：`NEED_CONFIRM`

---

### DEF-024 — 收银计价对无品牌/未配置品牌商品默认允许扣券，违背 D-04 契约
- **发现阶段与领域**：S1-07 / 收银台统一计价与销售结算
- **问题性质**：迁移回归缺陷
- **严重程度**：**P1 — 重大缺陷**
- **业务场景及触发条件**：收银台结算无品牌商品或品牌未配置双轨开关的商品（且传入或历史存在单品券额）。
- **迁移前业务行为 / 已确认规则**：D-04 与 `MIGRATION_CONTRACT.md` 1.3 明确规定：统一遵循品牌 `coupon_enabled`，**关闭或未配置时单品券额归零**（`GoodsManagementService.IsBrandCouponEnabledAsync` 已按此返回 `false`）。
- **迁移后实际行为**：`PosCashierService.BuildTrialAsync`（L344-L347）写作 `!effectiveBrandId.HasValue || !brandCouponMap.TryGetValue(effectiveBrandId.Value, out var ce) || ce`，无品牌或未查到品牌时反而返回 `true`（允许扣券）。
- **预期正确行为**：`effectiveBrandId.HasValue && brandCouponMap.TryGetValue(effectiveBrandId.Value, out var ce) && ce`。
- **证据与源码位置**：`src/NexPOS.Application/Pos/PosCashierService.cs`（L344-L347）vs `src/NexPOS.Application/Goods/GoodsManagementService.cs`（L743-L751）。
- **推荐整改方向**：修正布尔表达式为仅在品牌存在且 `CouponEnabled == true` 时允许扣券。
- **状态**：`FIXED_PENDING_VERIFY`（S4 已整改，待 S5 定向复核）

---

### DEF-025 — 收银满减券核销不按选定规则 ID 扣券，且计价直接信任客户端传入的满减规则金额
- **发现阶段与领域**：S1-07 / 收银台统一计价与销售结算
- **问题性质**：迁移回归缺陷
- **严重程度**：**P1 — 重大缺陷**
- **业务场景及触发条件**：会员同时持有多种不同满减券规则（如规则 1「满 100 减 10」与规则 2「满 500 减 80」），在收银台选择某规则核销。
- **迁移前业务行为**：服务端按选定 `ruleId` 从数据库读取有效规则门槛与减免额，并仅核销该 `ruleId` 下的 `UNUSED` 券。
- **迁移后实际行为**：`PosCashierService.cs`（L224-L237）调用 `ConsumeMemberCouponsAsync(memberId, orderNo, count, ...)` 未传 `ruleId`（跨规则任意扣券），日志硬编码 `DefaultVoucherRuleId = 1`；且 `BuildTrialAsync`（L381-L385）直接使用客户端传入的 `request.VoucherRule` 门槛与金额，未回查数据库 `coupon_rule`。
- **预期正确行为**：`TrialRequest` 传入 `VoucherRuleId`，服务端回查数据库 `CouponRule` 校验启用状态与金额，核销时按 `memberId + ruleId` 精准扣券。
- **证据与源码位置**：`src/NexPOS.Application/Pos/PosCashierService.cs`（L224-L237, L381-L385）；**S2-02 补充证据**：`src/NexPOS.Infrastructure/Persistence/EfPersistenceSession.cs`（L568 硬编码 `&& x.RuleId == 1`，导致营销与充值模块发放的任意非 1 号满减券在收银台均无法核销）。
- **推荐整改方向**：扩展 `ConsumeMemberCouponsAsync` 支持 `ruleId` 过滤并在 `BuildTrialAsync` 从 DB 加载规则。
- **状态**：`FIXED_PENDING_VERIFY`（S4 已整改，待 S5 定向复核）

---

### DEF-026 — 0 元应付订单被 `PaymentNormalizer` 拒绝结算
- **发现阶段与领域**：S1-07 / 收银台统一计价与销售结算
- **问题性质**：迁移回归缺陷
- **严重程度**：**P1 — 重大缺陷**
- **业务场景及触发条件**：满减券或手工整单优惠全额抵扣商品金额，使 `FinalPayAmount == 0.00` 时执行结算。
- **迁移前业务行为**：0 元实付单允许正常完成结算落单。
- **迁移后实际行为**：`PaymentNormalizer.Normalize`（L65-L69）过滤 `OriginalAmount > 0m` 后若无正支付行直接抛出 `"支付方式不能为空或无有效支付金额"`，且非现金超额拦截阻止传正数，导致 0 元单无法正常结算。
- **预期正确行为**：当 `finalPay == 0m` 时允许零支付直接结算（仅在传入非法负支付或非现金超额时拦截）。
- **证据与源码位置**：`src/NexPOS.Domain/Pos/PaymentNormalizer.cs`（L65-L69）、`src/NexPOS.Domain/Pos/PosCalculationEngine.cs`（L219）。
- **推荐整改方向**：在 `PaymentNormalizer.Normalize` 中为 `finalPay == 0m` 且无支付项增加合法零元结算分支并补单元测试。
- **状态**：`FIXED_PENDING_VERIFY`（S4 已整改，待 S5 定向复核）

---

### DEF-027 — 部分退货退款金额公式多减一次 `unitCoupon`，导致含会员券商品少退现金与财务错账
- **发现阶段与领域**：S1-08 / 订单管理与售后服务
- **问题性质**：迁移回归缺陷
- **严重程度**：**P0 — 致命缺陷**
- **业务场景及触发条件**：对包含单品会员券（如绿叶双轨模式：吊牌价 100、会员价 70、用券 30）的已支付订单执行**部分退货**。
- **迁移前业务行为**：旧版 `OmsOrderRefundServiceImpl.returnGoods`（L107）按 `refundSales = detail.goodsPrice * returnQty`（即 70×1 = 70 元）退还实收金额，并另行返还 `unitCoupon * returnQty`（30 元）会员券，合计等价 100 元。
- **迁移后实际行为**：`OrderRefundService.ApplyPartialRefundAsync`（L154）错误写为 `refundAmount += PosMath.RoundHalfUp((detail.GoodsPrice - unitCoupon) * line.ReturnQty)`，即 `(70 - 30) * 1 = 40 元`！重复扣减了一次 `unitCoupon`，直接少退顾客 30 元现金，且导致 `order.FinalSalesAmount`、`member.ConsumeAmount` 与财务毛利报表全部虚高 30 元！
- **预期正确行为**：严格对齐旧版 `refundAmount += PosMath.RoundHalfUp(detail.GoodsPrice * line.ReturnQty)`（同时核查 `PosCashierService.cs:175,492` 中 `GoodsPrice * Qty - Coupon` 是否同样误减了已扣除券额的 `GoodsPrice`）。
- **证据与源码位置**：
  - 旧版：`OmsOrderRefundServiceImpl.java`（L107）
  - 新版：`src/NexPOS.Application/Pos/OrderRefundService.cs`（L154）；关联线索：`src/NexPOS.Application/Pos/PosCashierService.cs`（L175, L492）
- **业务影响与关联范围**：所有双轨价券商品部分退货均发生真金白银少退与财务虚增（关联 S1-07、S1-09 与 S2 资金/会员资产闭环）。
- **根因**：混淆 `GoodsPrice`（已扣券后的实付会员单价）与 `SalePrice`（吊牌价）。
- **推荐整改方向**：立即将 L154 修正为 `detail.GoodsPrice * line.ReturnQty`，并复核 `PosCashierService` L175 / L492 口径；补充绿叶双轨部分退货金额断言集成测试。
- **状态**：`FIXED_PENDING_VERIFY`（S4 已整改，待 S5 定向复核）

---

### DEF-028 — `QDP` 商品寄存单退款错误回补未扣减的实体库存且未校验/回收寄存权益；部分退后再整单退存在余额超退风险
- **发现阶段与领域**：S1-08 / 订单管理与售后服务
- **问题性质**：迁移回归缺陷
- **严重程度**：**P1 — 重大缺陷**
- **业务场景及触发条件**：
  1. 对 `CheckoutDeferredQuantityAsync` 生成的 `QDP` 寄存单执行退款；
  2. 对先做过部分退货、再做整单退货的混合支付（余额 + 现金）订单执行退款。
- **迁移前业务行为**：`QDP` 寄存单未扣减实体库存，退款不得凭空增加实体库存且须联动校验/取消对应寄存权益；余额退款不得超过订单剩余可退金额。
- **迁移后实际行为**：
  1. `OrderRefundService` 未区分 `QDP` 订单，退款时直接调用 `RestoreRefundInventoryAsync` 凭空增加实体库存，且完全不检查/作废已授予的 `MemberQuantityRight`（导致顾客既拿到退款又保留寄存提货权！）；
  2. `RestoreFullOrderAssetsAsync`（L322-L326）无条件按原始 `pays.Where(BALANCE).Sum(NetAmount)` 全额退回余额，未以剩余可退 `order.FinalSalesAmount` 为上限。
- **预期正确行为**：`QDP` 订单退款禁止回补实体库存，并校验对应寄存权益尚未提货后原子作废；余额退款上限不超过本次剩余可退金额。
- **证据与源码位置**：`src/NexPOS.Application/Pos/OrderRefundService.cs`（L109-L127, L322-L337）、`src/NexPOS.Application/Pos/PosCashierService.cs`（L161-L185）。
- **推荐整改方向**：识别 `QDP` 单据走寄存权益退单校验分支；余额退回按 `Math.Min(balancePaid, order.FinalSalesAmount)` 封顶。
- **状态**：`FIXED_PENDING_VERIFY`（S4 已整改，待 S5 定向复核）

---

### DEF-029 — `FinanceAnalyticsService` 全类缺失权限校验，且交接班储值收款未按收银员过滤、现金充值靠备注字符串猜测
- **发现阶段与领域**：S1-09 / 财务核算、交接班与经营决策看板
- **问题性质**：迁移回归缺陷
- **严重程度**：**P1 — 重大缺陷**
- **业务场景及触发条件**：
  1. 无财务/订单查看权限的账号调用财务分析接口；
  2. 按指定收银员查看交接班对账单，或门店发生未在备注中写“现金”字样的现金储值充值。
- **迁移后实际行为**：
  1. `FinanceAnalyticsService` 未注入 `CurrentUserSession`，全部 15+ 报表/审计/交接班方法 0 权限校验；
  2. `GetShiftHandoverAsync`（L210-L214, L237-L241）在按 `cashierName` 过滤时未过滤 `shiftRecharges` 操作人，且仅通过 `r.Remark.Contains("现金"/"CASH")` 判断现金充值，导致「应结存现金 `expectedCashDrawer`」与「扫码充值」严重失真。
- **预期正确行为**：财务查询补齐 `EnsurePermission(OrderList)`；储值单记录操作人与支付方式（或明确交接班过滤口径），准确核算当班现金应结存。
- **证据与源码位置**：`src/NexPOS.Application/Finance/FinanceAnalyticsService.cs`（L16-L23, L204-L266）。
- **推荐整改方向**：注入 `CurrentUserSession` 做权限校验；为 `RechargeOrder` 补充 `OperatorName` / `PayMethod`（或在交接班明确关联 `MemberLog.CreateBy`）。
- **状态**：`FIXED_PENDING_VERIFY`（S4 已整改，待 S5 定向复核）

---

### DEF-030 — 财务总览「品牌权益包售卖收款」未排除已作废权益包且未剔除余额支付部分
- **发现阶段与领域**：S1-09 / 财务核算、交接班与经营决策看板
- **问题性质**：新增实现缺陷
- **严重程度**：**P2 — 一般缺陷**
- **业务场景及触发条件**：会员使用会员余额购买品牌金额权益包，或作废已购金额权益包后查看「财务总览 → 外部资金流入」。
- **迁移后实际行为**：`FinanceAnalyticsService.GetFinanceOverviewAsync`（L710-L713）汇总 `amountRights.Where(r => r.PayAmount > 0m)` 直接计入 `externalInflow`，既未排除 `Status == CANCELLED`，也未解析 `PaymentsJson` 剔除内部 `BALANCE` 余额支付。
- **预期正确行为**：仅统计有效（非 `CANCELLED`）权益包的外部资金实收（剔除 `BALANCE` 内部余额消费）。
- **证据与源码位置**：`src/NexPOS.Application/Finance/FinanceAnalyticsService.cs`（L710-L718）。
- **推荐整改方向**：过滤 `r.Status != MemberAmountRight.StatusCancelled` 并基于 `PaymentsJson` 剔除 `BALANCE` 金额。
- **状态**：`FIXED_PENDING_VERIFY`（S4 已整改，待 S5 定向复核）

---

### DEF-031 — 后台周期调度器（`BackgroundSchedulerService`）未完整接入周转快照、云同步 Outbox 与每日定时热备任务
- **发现阶段与领域**：S1-10 / 系统权限、基础配置与运行管理（关联 S1-02、S1-11、S1-12）
- **问题性质**：迁移遗漏缺陷
- **严重程度**：**P2 — 一般缺陷**
- **业务场景及触发条件**：系统长时运行期间依赖后台自动执行 5 分钟周转快照刷新、云同步 Outbox 周期推送与 `DailyBackupTime` 每日自动热备。
- **迁移前业务行为**：旧版由 Spring `@Scheduled` 独立驱动周转快照 5 分钟刷新、云同步定时分发与每日定时备份。
- **迁移后实际行为**：`BackgroundSchedulerService` 具备完整 `PeriodicTimer` 生命周期骨架，但在业务层尚未将周转快照刷新（见 `DEF-008`）等周期任务完整接入调度回调。
- **预期正确行为**：按 `BusinessStrategy` 中的 `SnapshotRefreshMinutes`、`DailyBackupTime` 与 `CloudSyncEnabled` 统一驱动后台周期任务并可观测。
- **证据与源码位置**：`src/NexPOS.Desktop/Scheduling/BackgroundSchedulerService.cs`、`src/NexPOS.Application/Inventory/InventoryManagementService.cs`（L340-L351）。
- **推荐整改方向**：在调度回调中按策略周期接入周转快照更新、Outbox 派发与每日热备检查（含单次防重入保护）。
- **状态**：`FIXED_PENDING_VERIFY`（S4 已整改，待 S5 定向复核）

---

### DEF-032 — 跨模块库存与成本口径不对称：销量未维护、销售出库单数量为负、套餐买卖成本基数分裂、报损口径跨模块冲突
- **发现阶段与领域**：S2-01 / 横向：库存与成本守恒闭环
- **问题性质**：迁移回归缺陷
- **严重程度**：**P1 — 重大缺陷**
- **业务场景及触发条件**：
  1. 商品发生正常收银销售或退货后查看 `product.sales` 销量；
  2. 核对 `inventory_doc`（`XS-` vs `TH`/`RK`/`PD`/`BS`）数量与套餐销售/退货成本；
  3. 对比「库存管理 → 进销报表」的报损金额与「财务总览/经营利润」的库存净损失。
- **迁移前业务行为**：各单据数量口径统一；套餐销售与退货成本可相互勾稽；库存损失口径统一。
- **迁移后实际行为**：
  1. `Product.Sales` 全仓仅在 `Product.Restore` 赋值，收银结算与退款从未增减商品销量；
  2. `PosCashierService.cs:640,649` 将 `XS-` 单据 `TotalQty` 记为负数（`-intQty`），而入库/盘点/报损/退货均记正数；
  3. 套餐销售 `XS-` 单据明细仅记套餐头（用套餐自身 `AvgCostPrice`/`PurchasePrice`），退货 `TH` 单据明细却记套餐头（成本 0）+ 子品（用子品 `AvgCostPrice`），买卖成本基数不对称；
  4. `InventoryManagementService` 进销存财报因 `DEF-010` 报损金额为 0，而 `FinanceAnalyticsService.ComputeInventoryNetLoss`（L1173）同时计入 `OUTBOUND`/`SCRAP`/`CHECK`，两张报表对同一笔报损单结果互相矛盾；且进销存财报 `NetChangeQty` 包含 `OUTBOUND`/`MEMBER_PICKUP`/`MANUAL`，导致列合计不等于净变动。
- **预期正确行为**：销售/退货同步维护 `Product.Sales`；统一 `InventoryDoc.TotalQty` 为非负总件数；统一套餐买卖成本核算基数；统一进销存财报与财务经营利润的库存损失口径。
- **证据与源码位置**：`src/NexPOS.Application/Pos/PosCashierService.cs`（L633-L649）、`src/NexPOS.Application/Pos/OrderRefundService.cs`（L203-L250）、`src/NexPOS.Application/Inventory/InventoryManagementService.cs`（L311-L319）、`src/NexPOS.Application/Finance/FinanceAnalyticsService.cs`（L1170-L1185）。
- **关联范围**：关联 `DEF-001`、`DEF-010`、`DEF-019`、`DEF-028`。
- **推荐整改方向**：统一库存单据/销量更新服务，对齐套餐买卖成本与两处报损统计口径。
- **状态**：`FIXED_PENDING_VERIFY`（S4 已整改，待 S5 定向复核）

---

### DEF-033 — 商品利润报表整单优惠分摊公式重复扣减 `unitCoupon`，导致绿叶双轨商品收入与毛利严重失真
- **发现阶段与领域**：S2-02 & S2-03 / 横向：会员资产与财务报表勾稽（与 `DEF-027` 同源）
- **问题性质**：新增实现缺陷
- **严重程度**：**P1 — 重大缺陷**
- **业务场景及触发条件**：包含绿叶双轨商品（吊牌价 100、会员价 `GoodsPrice=70`、券额 `Coupon=30`）与其他商品的混合订单，在「财务管理 → 商品利润 / 商品毛利排行」按明细净额比例分摊整单实付 `FinalSalesAmount`。
- **迁移前业务行为 / 业务口径**：`GoodsPrice` 已是扣券后的会员实付单价（70 元），明细实付净额权重应为 `GoodsPrice * netQty`（70 元），而非 `(GoodsPrice - unitCoupon) * netQty`（40 元）。
- **迁移后实际行为**：`FinanceAnalyticsService.ApportionEffectiveOrderItems`（L1110）写为 `rawNet = Math.Max(0m, PosMath.RoundHalfUp((i.GoodsPrice - unitCoupon) * netQty))`，重复扣除一次 `unitCoupon`；当券额 `>=` 会员价时该商品权重归零（分摊收入 0 元），把本属该商品的实收转嫁给同单其他商品（甚至使其他商品分摊收入高于吊牌价）。
- **预期正确行为**：权重改用 `i.GoodsPrice * netQty`（因为 `order.FinalSalesAmount` 本身等于 `Sum(GoodsPrice * netQty) - VoucherDeduct - ManualDeduct`，不含单品券额）。
- **证据与源码位置**：`src/NexPOS.Application/Finance/FinanceAnalyticsService.cs`（L1108-L1112）；对照 `src/NexPOS.Application/Pos/PosCashierService.cs`（L142）与 `DEF-027`。
- **关联范围**：与 `DEF-027` 同根因（混淆 `GoodsPrice` 与 `SalePrice`）。
- **推荐整改方向**：将 L1110 修正为 `PosMath.RoundHalfUp(i.GoodsPrice * netQty)`，并补充绿叶双轨+普通商品混合单的商品利润分摊测试。
- **状态**：`FIXED_PENDING_VERIFY`（S4 已整改，待 S5 定向复核）

---

### DEF-034 — 交接班对账、今日财务大屏与每日趋势汇总含找零的 `SalesOrderPay.PayAmount` 而非 `NetAmount`，导致 D-01 修复在财务下游失效
- **发现阶段与领域**：S2-03 / 横向：资金流与财务报表全口径勾稽
- **问题性质**：迁移回归缺陷
- **严重程度**：**P0 — 致命缺陷**
- **业务场景及触发条件**：门店发生任意存在现金找零的收银订单（例如应收 35 元，顾客付现金 100 元，找零 65 元），随后查看「财务管理 → 交班对账」「今日财务大屏」「每日资金趋势」。
- **迁移前业务行为 / 已确认规则**：D-01（D-012 批准）要求持久化扣除找零后的真实净入账 `NetAmount`（35 元），确保交接班与日报现金净额准确，不被找零金额污染。
- **迁移后实际行为**：
  1. `SalesOrderPay.Create`（`PosRecords.cs:36`）将 `PayAmount` 设为找零前原实收 `originalAmount`（100 元），仅 `NetAmount` 为净入账（35 元）；
  2. `FinanceAnalyticsService` 的 `GetShiftHandoverAsync`（L219, L249）、`GetFinanceTodayAsync`（L176）、`BuildDailyPoints`（L1373）及 `BuildPayChannelBreakdown`（L1425）全部汇总 `p.PayAmount`（100 元），而非 `p.NetAmount`（35 元）；
  3. 具体后果：应收 35 / 付 100 / 找零 65 的单据在交接班中显示 `CashPay = 100`、`GrossReceived = 100`、`NetIncome = 35`、`RefundAmount = 100 - 35 = 65`（**将 65 元找零误判为 65 元退款**），且 `ExpectedCashDrawer`（应结存现金）高估 65 元！同时与汇总 `NetAmount` 的「财务总览」「资金流水分析」结果直接冲突。
- **预期正确行为**：所有财务汇总、交接班对账、渠道占比与趋势图统一以 `SalesOrderPay.NetAmount` 核算现金与各渠道净入账。
- **证据与源码位置**：`src/NexPOS.Domain/Pos/PosRecords.cs`（L25-L37）、`src/NexPOS.Application/Finance/FinanceAnalyticsService.cs`（L176, L219-L256, L702, L781, L1372-L1373, L1425）。
- **业务影响与关联范围**：每笔现金找零交易都会直接导致收银员交接班长短款误报与日报外部现金虚增，阻断门店正式营业使用。
- **根因**：`SalesOrderPay` 同时保留 `PayAmount`（等于 `OriginalAmount`）与 `NetAmount`，财务代码前半部误用 `PayAmount`，后半部（FM-03）改用 `NetAmount`。
- **推荐整改方向**：全面替换 `FinanceAnalyticsService` 中所有 `p.PayAmount` 为 `p.NetAmount`（并核查 `SalesOrderPay.PayAmount` 语义），补充「现金溢付找零后交接班现金应结存 === 净实收且退款 === 0」跨模块集成测试。
- **状态**：`FIXED_PENDING_VERIFY`（S4 已整改，待 S5 定向复核）

---

### DEF-035 — 金额权益提货超额补差收款（`MemberAmountPickup.MakeupPayAmount`）在财务总览、资金流水与交接班中全线漏计
- **发现阶段与领域**：S2-03 / 横向：资金流与财务报表全口径勾稽
- **问题性质**：迁移遗漏缺陷
- **严重程度**：**P1 — 重大缺陷**
- **业务场景及触发条件**：会员使用金额权益包提货，商品总额超出权益余额并以现金/微信/支付宝补差（例如商品 200 元、抵扣权益 150 元、现金/扫码补差 50 元）。
- **迁移后实际行为**：`FinanceAnalyticsService` 全类未读取 `MemberAmountPickup`（`ListMemberAmountPickupsAsync` 0 调用），导致所有权益提货外部补差实收在「财务总览」「资金流水分析」「交接班对账」中完全遗漏，现金钱箱实盘与系统应结存不平。
- **预期正确行为**：将有效（非 `REFUNDED`）金额权益提货的外部补差实收（剔除 `BALANCE` 内部余额补差）纳入外部资金流水与交接班现金/扫码核算。
- **证据与源码位置**：`src/NexPOS.Application/Members/MemberAssetBenefitService.cs`（L1498-L1560）、`src/NexPOS.Application/Finance/FinanceAnalyticsService.cs`（全文未引用 `MemberAmountPickup`）。
- **推荐整改方向**：在财务总览、资金流水与交接班中纳入 `MemberAmountPickup` 外部补差收款（解析 `PaymentsJson` 区分现金/扫码/余额）。
- **状态**：`FIXED_PENDING_VERIFY`（S4 已整改，待 S5 定向复核）

---

### DEF-036 — 财务与交接班退款扣减按原订单下单时间而非退款时间归属，导致跨日退款污染历史账单且不计入当班现金
- **发现阶段与领域**：S2-03 / 横向：资金流与财务报表全口径勾稽
- **问题性质**：新增实现缺陷
- **严重程度**：**P2 — 一般缺陷**
- **业务场景及触发条件**：昨日（或上一班次）购买的订单在今日（或当前班次）办理现金/外部退款。
- **迁移后实际行为**：`GetShiftHandoverAsync`（L243-L256）、`GetFinanceOverviewAsync`（L716）与 `GetFundFlowAnalysisAsync`（L774）仅遍历 `PaymentTime` 落在查询区间内的订单推算退款，导致跨日退款不扣减退款当班的「应结存现金」，反而回溯篡改历史已结账单。
- **预期正确行为**：区分「营业销售归属」与「资金收付/交接班发生时点」，或至少在交接班现金退款与外部资金流出中记录并按实际退款发生时间归集。
- **证据与源码位置**：`src/NexPOS.Application/Finance/FinanceAnalyticsService.cs`（L204-L256, L716, L1185-L1205）。
- **推荐整改方向**：为退款建立明确时间记录（或从 `OrderLog`/退款流水取退款时间），交接班与资金流水按实际退款发生时间扣减外部流出与现金结存。
- **状态**：`FIXED_PENDING_VERIFY`（S4 已整改，待 S5 定向复核）

---

### DEF-037 — 历史迁移数据下游兼容断层：迁移满减券无 `source_order_no` 导致无法红冲，且品牌权益档位类型被硬编码为 `TARGET`
- **发现阶段与领域**：S2-04 / 横向：历史迁移数据下游兼容性
- **问题性质**：新增实现缺陷
- **严重程度**：**P2 — 一般缺陷**
- **业务场景及触发条件**：
  1. 导入 V1.0.14 真实备份后，对历史未核销的满减券充值单执行红冲；
  2. V1.0.14 备份的 `ums_brand_benefit_tier` 中若含非 `TARGET` 档位（如 `QUANTITY`）时执行迁移。
- **迁移后实际行为**：
  1. 旧版 `pos_member_coupon` 无 `source_order_no` 列，迁移后该字段恒为 `NULL`；`VoidRechargeAsync`（L402）强依赖 `source_order_no`，导致所有历史迁移满减券充值单红冲必报错；
  2. `LegacyMoneyPosMigrationService.cs:844` 插入 `brand_benefit_tier` 时硬编码 `'TARGET'`，未读取源表 `benefit_type`（若源表含 `QUANTITY` 档位将被错迁为 `TARGET`）。
- **预期正确行为**：迁移器读取源表 `benefit_type`（缺省回退 `'TARGET'`）；`VoidRechargeAsync` 对历史无 `source_order_no` 迁移单给出清晰引导（如改用 D-036 负数扣减）或兼容回退处理。
- **证据与源码位置**：`src/NexPOS.Infrastructure/Migration/LegacyMoneyPosMigrationService.cs`（L844）、`src/NexPOS.Application/Members/MemberAssetBenefitService.cs`（L400-L407）。
- **推荐整改方向**：迁移器按列读取 `benefit_type` 并保留默认回退；历史满减券单红冲提示明确兼容指引。
- **状态**：`FIXED_PENDING_VERIFY`（S4 已整改，待 S5 定向复核）

---

## 三、S3 缺陷汇总、根因聚类与 S4 分批整改建议

### 3.1 去重统计与严重程度分布（已核验无重复条目）

| 严重程度 | 数量 | 缺陷编号清单 | 正式使用准入要求 |
| --- | --- | --- | --- |
| **P0 — 致命缺陷** | **3** | `DEF-001`、`DEF-027`、`DEF-034` | **必须全部整改并通过 S5 复核，阻断正式使用** |
| **P1 — 重大缺陷** | **20** | `DEF-002`、`DEF-003`、`DEF-004`、`DEF-008`、`DEF-009`、`DEF-010`(待裁决)、`DEF-013`、`DEF-016`、`DEF-017`、`DEF-019`、`DEF-020`、`DEF-022`、`DEF-024`、`DEF-025`、`DEF-026`、`DEF-028`、`DEF-029`、`DEF-032`、`DEF-033`、`DEF-035` | **全部必须整改或经用户明确裁决后通过 S5 复核** |
| **P2 — 一般缺陷** | **14** | `DEF-005`、`DEF-006`、`DEF-007`、`DEF-011`、`DEF-012`、`DEF-014`、`DEF-015`、`DEF-018`、`DEF-021`、`DEF-023`(待裁决)、`DEF-030`、`DEF-031`、`DEF-036`、`DEF-037` | 9 项建议随关联批次一并修复；4 项（`DEF-006` 图片上传、`DEF-007` 选择器 UI、`DEF-021`、`DEF-036`）可排入末尾批次或经用户确认延后 |
| **历史候选参照** | **8** | `FIX-001` ~ `FIX-008`（独立保留于 `POST_MIGRATION_FIX_CANDIDATES.md`） | 按 D-026 保持旧版行为，不纳入本轮迁移一致性整改 |

### 3.2 九大根因聚类（关联归并，避免重复整改）

| 根因簇 | 核心根因描述 | 归并缺陷编号 |
| --- | --- | --- |
| **RC-1** | 价格/券额/找零字段语义混用（`GoodsPrice` 已扣券实付价误再减 `unitCoupon`、`SalePrice` 与 `GoodsPrice` 混用、`SalesOrderPay.PayAmount` 原实收含找零与 `NetAmount` 净入账混用） | `DEF-027`(P0)、`DEF-034`(P0)、`DEF-033`(P1)、`DEF-022`(看板部分) |
| **RC-2** | 编辑路径全量覆写保留字段与商品状态枚举分裂（丢成本/描述/图片/套餐身份/历史等级；自创 `DISABLED` 与历史 `SOLD_OUT`/`UN_SHELVE` 冲突） | `DEF-001`(P0)、`DEF-003`(P1)、`DEF-004`(P1)、`DEF-014`(P2) |
| **RC-3** | R3.6–R3.8 新建三大核心 Application 服务集中缺失权限二次校验 | `DEF-016`(P1)、`DEF-022`(权限部分)、`DEF-029`(权限部分) |
| **RC-4** | 收银计价、满减规则核销与零元结算边界缺陷（D-04 判反、`ConsumeMemberCouponsAsync` 硬编码 `RuleId==1` 且信任前端规则、`PaymentNormalizer` 拒 0 元单） | `DEF-024`(P1)、`DEF-025`(P1)、`DEF-026`(P1)、`DEF-023`(P2, 待裁决) |
| **RC-5** | 权益与订单逆向退款、库存联动缺乏统一共享编排（提货漏单据/不展开套餐、`AMOUNT` 退货不退补差余额且拆行退、`QDP` 退单虚增库存不回收权益、销量/单据数量/套餐成本不对称、缺幂等键） | `DEF-019`(P1)、`DEF-020`(P1)、`DEF-028`(P1)、`DEF-032`(P1)、`DEF-011`(P2)、`DEF-021`(P2) |
| **RC-6** | 财务外部资金流与交接班核算口径漏项/时间错配（储值未按收银员过滤且靠备注猜现金、权益提货补差漏计、权益包未剔作废与余额、退款按原单时间归属） | `DEF-029`(交接班部分)、`DEF-035`(P1)、`DEF-030`(P2)、`DEF-036`(P2) |
| **RC-7** | 历史 V1.0.14 备份迁移数据与下游读写契约断层（周转快照 JSON、`COUPON` 充值单 `GiftCoupon`、`benefit_type` 硬编码、历史券缺 `source_order_no`） | `DEF-009`(P1)、`DEF-017`(P1)、`DEF-037`(P2) |
| **RC-8** | 策略配置与后台定时调度未接通、UTC/本地时间混用及旧版 `OUTBOUND`/`SCRAP` 历史错位 | `DEF-008`(P1)、`DEF-010`(P1, 待裁决)、`DEF-031`(P2)、`DEF-012`(P2) |
| **RC-9** | 局部功能遗漏与编码/防错缺陷（商品 Excel 矩阵导入导出缺失、会员排行/排序 `ToLowerInvariant` 大小写失配、分类查重/子树筛选、助记码与媒体上传、套餐弹窗 ID 手输、重名等级字典崩溃、红冲缺原因/已删守卫） | `DEF-002`(P1)、`DEF-013`(P1)、`DEF-005`(P2)、`DEF-006`(P2)、`DEF-007`(P2)、`DEF-015`(P2)、`DEF-018`(P2) |

### 3.3 S4 推荐分批整改实施计划（待用户确认后授权启动）

| 批次 | 优先级 | 涵盖缺陷 | 依赖前置 | 核心验收标准 |
| --- | --- | --- | --- | --- |
| **Batch-1（P0 止血）** | 最高 | `DEF-001`、`DEF-027`、`DEF-034`、`DEF-033`、`DEF-022`(看板价差) | 无 | 编辑商品保留成本/图/描述；绿叶部分退现金=`GoodsPrice*qty`；现金找零单交接班 `CashPay==NetAmount` 且 `Refund==0`；混合单商品利润分摊与销售毛利零偏差 |
| **Batch-2（交易核销）** | 高 | `DEF-024`、`DEF-025`、`DEF-026`、`DEF-028`、`DEF-023`(按裁决) | Batch-1 | 无/未配品牌单品券归零；满减券按 `ruleId` 查 DB 规则并精准核销；0 元单正常结算；`QDP` 退单不加库存且回收未提权益；余额退回封顶剩余可退 |
| **Batch-3（商品库存会员）** | 高 | `DEF-003`、`DEF-004`、`DEF-008`、`DEF-009`、`DEF-010`(按裁决)、`DEF-013`、`DEF-032`、`DEF-005/007/011/012/014/015` | Batch-1 | 商品三态兼容且入库恢复 `SOLD_OUT`；套餐防降级与禁嵌套；周转读 `BusinessStrategy` 且兼容 JSON 快照；销量/单据/报损统一；消费 Top50 与列表排序准确 |
| **Batch-4（储值与权益）** | 高 | `DEF-017`、`DEF-019`、`DEF-020`、`DEF-018`、`DEF-021`、`DEF-037` | Batch-3 | 历史 `COUPON` 单红冲按 `GiftCoupon` 扣回且流水码统一；权益提货/退货写 `MP-`/`MPR-` 单据并展开套餐；`AMOUNT` 整单退并返还补差余额；迁移器保留 `benefit_type` |
| **Batch-5（权限与财务完整）** | 高 | `DEF-016`、`DEF-022`(权限)、`DEF-029`、`DEF-035`、`DEF-030`、`DEF-031`、`DEF-036` | Batch-1/4 | 全部 16 个核心业务服务越权拒绝；交接班精准核算收银员储值现金与权益补差；财务总览剔除作废权益包与内部余额；后台周期调度接通 |
| **Batch-6（功能补齐与测试收口）** | 中 | `DEF-002`、`DEF-006` + 既有 3 项 Desktop STA 测试资源字典修复 | Batch-3 | 商品原生 `.xlsx` 模板/矩阵导入/全量导出往返无损；商品拼音助记码自动生成及媒体上传至 `assets/`；全量测试 100% 通过 |

### 3.4 进入 S4 前需用户确认的裁决事项

1. **`DEF-010`（P1，历史遗留）**：是否批准修复进销存财报报损列同时统计 `OUTBOUND` 与 `SCRAP`（推荐：**批准修复**，消除与财务经营利润「库存净损失」的直接矛盾）。
2. **`DEF-023`（P2，满减券规则停用与有效期）**：停用规则或超期 `ValidDays` 的已发未用满减券是否禁止收银台核销（推荐：**停用规则仅禁新发、已发券按 `ValidDays` 过期拦截**；或统一停用即禁核销，请定夺）。
3. **`DEF-002`（P1，商品 Excel 矩阵导入导出）与可选 P2 项范围**：确认是否全部纳入 S4（Batch-1 ~ Batch-6），或指定先完成 Batch-1 ~ Batch-5、将 Batch-6 / `DEF-006` 图片上传 UI / `DEF-021` / `DEF-036` 延后至上线后迭代。

---

## 四、S4 整改实施与自测验证记录（待 S5 独立定向复核）

- **授权范围**：用户批准执行 Batch-1 ~ Batch-6 全量整改，并采纳 D-042 裁决（`DEF-010` 统一汇总 `OUTBOUND + SCRAP`；`DEF-023` 停用规则仅禁新发、已发券按 `ValidDays` 过期拦截）。
- **整改完成度**：36/37 项（全部 **3/3 P0**、**20/20 P1** 及 **13/14 P2**）已落地代码修复并标为 `FIXED_PENDING_VERIFY`；1 项 P2（`DEF-021` 其余权益写用例 `request_no` 持久化列）因涉及数据库表结构变更未擅自修改 Schema，保留 `OPEN` 待确认；`DEF-006` 后端 `ImportMediaImage` 与拼音助记码已实现、`DEF-007` 后端禁止嵌套套餐已实现，两项局部弹窗按钮/下拉选择器 UI 可按需在后续优化。
- **核心验证结果（2026-12-31）**：
  - Release 全量构建（`dotnet build NexPOS.sln -c Release --no-restore --nologo -m:1 -p:UseSharedCompilation=false`）：**0 警告、0 错误**。
  - 全量自动化测试（`dotnet test NexPOS.sln -c Release --no-build --nologo -m:1 --filter "Category!=RealBackup"`）：**212/212 全部通过**（`NexPOS.Domain.Tests` 72/72、`NexPOS.IntegrationTests` 80/80 含新增 `S4RemediationRegressionTests` 5 项、`NexPOS.Desktop.Tests` 60/60 含原 3 项 STA 测试全部转绿）。
  - 受限未执行项：`R41RealBackupMigrationTests`（`Category=RealBackup`，沙盒无法读取工作区外真实备份 ZIP）及真实外设/云端 Worker 真网联调。
- **当前关口**：S4 已完成，未执行 `git commit` / `push`；等待用户授权进入 **S5（定向复核）**。

---

## 五、S5 独立定向复核结论（第一轮）

- **复核结论**：**`FAIL`（暂不满足正式使用准入条件）**
- **总体分布（37 项）**：
  - **`VERIFIED_CLOSED`（24 项）**：
    - **P0（3/3 全部通过）**：`DEF-001`、`DEF-027`、`DEF-034`
    - **P1（12/20 通过）**：`DEF-003`、`DEF-004`、`DEF-008`、`DEF-009`、`DEF-010`、`DEF-013`、`DEF-017`、`DEF-022`、`DEF-024`、`DEF-026`、`DEF-028`、`DEF-033`
    - **P2（9/14 通过）**：`DEF-005`、`DEF-011`、`DEF-012`、`DEF-015`、`DEF-018`、`DEF-023`、`DEF-030`、`DEF-031`、`DEF-037`
  - **`VERIFIED_PARTIAL`（3 项 P2，非阻断）**：
    - `DEF-006`（后端拼音助记码与 `ImportMediaImage` 已闭环；品牌/分类/商品弹窗缺选图按钮 UI）
    - `DEF-007`（后端禁止嵌套套餐已闭环；套餐子品弹窗仍为手工输入 ID）
    - `DEF-014`（品牌无开放等级时保留原码已闭环；但品牌有开放等级且会员历史等级码不在开放列表时，`MemberEditorWindow.xaml.cs:96,135` 回退默认项仍会在保存时丢弃 `OriginalCode`）
  - **`OPEN`（1 项 P2，未实施）**：`DEF-021`（其余权益写用例 `request_no` 持久化列涉及 Schema 变更，待确认）
  - **`REOPENED`（9 项驳回：8 P1 + 1 P2，必须补强整改）**：

| 缺陷编号 | 严重程度 | S5 复核驳回实证（源码位置与影响） | 建议补强方向 |
| --- | --- | --- | --- |
| `DEF-020` | **P1** | `MemberAssetBenefitService.cs:1121-1138` 多品金额权益提货退货按行遍历，第 1 行从 `PaymentsJson` 读出整单补差余额，第 2..N 行因 `PaymentsJson == null` 落入 `MakeupPayAmount` 分支再次累加，**重复返还会员余额** | 按整张 `batchPickups` 统一优先读取首个非空 `PaymentsJson`（整单只计一次）；无 `PaymentsJson` 时再汇总各行 `MakeupPayAmount` |
| `DEF-035` | **P1** | `FinanceAnalyticsService.cs:1589-1620` `ExtractExternalMakeupPay` 同根因逐行遍历，多品提货单外部补差现金/扫码在财务总览、资金流水与交接班中**重复统计虚增** | 按 `ExtractBasePickupNo(PickupNo)` 分组，每组优先读取首个非空 `PaymentsJson`（整单只计一次），否则按行汇总 |
| `DEF-025` | **P1** | `CheckoutDialog.xaml.cs:155` 构造 `new VoucherRuleRequest(c.ThresholdAmount, c.DiscountAmount)` **未传入 `c.RuleId`**，导致前台实操选任意非 1 号满减券仍回退核销 `RuleId=1` | 改为 `new VoucherRuleRequest(c.ThresholdAmount, c.DiscountAmount, c.RuleId)` 并补充多规则核销回归测试 |
| `DEF-016` | **P1** | `MemberAssetBenefitService.cs` 全部 37 个公开方法中仍有 **25 个无权限校验**，含高危写接口 `PurchaseAmountRightAsync`（L911）、`Save/DeleteBenefitTierAsync`、`Save/DeleteAmountPackageAsync`、`Purchase/Pickup/Return/CancelQuantityRightAsync`、`CancelTargetPlanAsync` 及全部查询/凭证直查接口 | 为剩余 25 个公开方法补齐精确 `EnsureAnyPermission` / `_session.EnsurePermission` |
| `DEF-029` | **P1** | `FinanceAnalyticsService.cs` 仍有 3 个独立公开方法遗漏 `EnsureFinancePermission()`：`ListOrdersInPeriodAsync`（L602）、`GetTrafficAnalysisAsync`（L627）、`GetTideAnalysisAsync`（L665） | 为 3 个方法补齐 `EnsureFinancePermission()` |
| `DEF-019` | **P1** | `PickupQuantityRightAsync`（L728-785）与 `ReturnQuantityPickupAsync`（L795-840）漏改，仍只写 `StockLog` 不写 `MP-`/`MPR-` 库存单据且不展开套餐子品；另 `BatchPickupQuantityRightsAsync`（L1641）在 `SaveChangesAsync` 前取 `pickup.Id` 导致返回 `Id == 0` | 接入 `DeductBenefitPickupStockAsync` / `RestoreBenefitPickupStockAsync` 与 `MP-`/`MPR-` 单据，并延后到 `SaveChangesAsync` 后构造返回 DTO |
| `DEF-002` | **P1** | `GoodsManagementService.cs:1162` `ImportGoodsAsync` 更新已有商品且 Excel 未填 `BrandName` 时，`brand` 为 `null` 导致 `couponAllowed` 误判为 `false` 而**静默清零会员券额**；且 `GoodsXlsx` 读写未执行自动化往返测试 | 通过 `product.BrandId` 反查有效品牌判断 `CouponEnabled`；补充 `GoodsXlsx.Write` + `ReadImportRows` 端到端测试 |
| `DEF-032` | **P1** | `PosCashierService.cs:662` 销售套餐时 `InventoryDoc` 成本使用套餐主品 `AvgCostPrice`，而 `OrderRefundService.cs:288-315` 退货回库按子品成本累加且主品记 `0`，套餐买卖单据成本不对称残留 | 统一套餐销售与退货 `InventoryDoc` 成本按子品实际成本累加核算 |
| `DEF-036` | **P2** | `FinanceAnalyticsService.cs:312` 交接班用 `(payLocal in shift) \|\| (updLocal in shift)` 导致跨日退款在原下单班次和退款班次**双重扣减现金**，且交接班 `RefundAmount` 及财务总览/资金流水仍按 `PaymentTime` 归属 | 退款时间统一按退款发生时间（`UpdateTime`）归属当班/当期外部退款，不再同时归属原下单班次 |

- **S5 停止关口**：复核过程严格只读未修改正式业务代码；建议授权启动 **S4-R2（定向补强整改，解决上述 8 P1 + 1 P2 + `DEF-014` 边缘项）**，完成后执行 **S5-R2 快速复核**。

---

## 六、S4-R2 定向补强整改记录（待 S5-R2 快速复核）

- **授权范围**：严格限定修复第一轮 S5 驳回的 **8 项 P1**（`DEF-020`、`DEF-035`、`DEF-025`、`DEF-016`、`DEF-029`、`DEF-019`、`DEF-002`、`DEF-032`）+ **1 项 P2**（`DEF-036`）+ **`DEF-014` 历史等级边缘项**。
- **核心补强内容**：
  1. `DEF-020` / `DEF-035`：`RefundAmountPickupAsync` 与 `FinanceAnalyticsService.ExtractExternalMakeupPay` 统一按 `basePickupNo` 批次去重解析首个非空 `PaymentsJson`（且财务查询不再预过滤 `MakeupPayAmount > 0`，防止多品首行 `MakeupPayAmount=0` 但携整单 `PaymentsJson` 被丢弃），彻底消除余额双退与现金/扫码漏计/双计。
  2. `DEF-025`：`CheckoutDialog.xaml.cs:156` 传入 `c.RuleId` 至 `VoucherRuleRequest`，前台选券→后端按 DB 权威规则校验→精准核销全链路闭环。
  3. `DEF-016` / `DEF-029`：`MemberAssetBenefitService`（37/37 公开方法）与 `FinanceAnalyticsService`（16/16 公开方法）权限校验 100% 覆盖。
  4. `DEF-019`：`PickupQuantityRightAsync` 与 `ReturnQuantityPickupAsync` 接入 `DeductBenefitPickupStockAsync`/`RestoreBenefitPickupStockAsync` 及 `MP-`/`MPR` 单据（采用 `NextDocumentSequenceAsync("MPR")` 防超 32 字符）；`BatchPickupQuantityRightsAsync` 延后到 `SaveChangesAsync` 后返回真实主键 ID。
  5. `DEF-002`：`GoodsManagementService.ImportGoodsAsync` 通过 `brandById` 反查现有商品有效品牌判断 `CouponEnabled`，不因表格留空品牌列误清零券额；新增 `GoodsXlsx.Write` + `ReadImportRows` 动态矩阵列往返测试。
  6. `DEF-032`：`PosCashierService.DeductSaleInventoryAsync` 套餐销售单据成本改为按子品累加且主品记 `0`，与 `OrderRefundService` 退货回库成本完全对称。
  7. `DEF-036`：交接班、财务总览与资金流水外部退款严格按退款发生时间（`UpdateTime`）归属当班/当期，不再双重扣减或污染历史已结班次。
  8. `DEF-014`：`MemberEditorWindow.xaml.cs` 对不在开放列表的历史等级码以 `{code}（历史保留）` 呈现并默认回选，保存时不再回退空选项误删。
- **验证结果（2026-12-31）**：
  - Release 全量构建（`dotnet build NexPOS.sln -c Release --no-restore --nologo -m:1 -p:UseSharedCompilation=false`）：**0 警告、0 错误**。
  - 全量自动化测试（`Category!=RealBackup`）：**215 / 215 全部通过**（`Domain` 72/72、`Integration` 82/82、`Desktop` 61/61）。
- **当前关口**：未执行 `git commit` / `push`，等待用户授权启动 **S5-R2（快速定向复核与最终验收裁决）**。

---

## 七、S5-R2 独立定向复核与最终验收结论

- **最终审查结论**：**`PASS_WITH_LIMITATIONS`（满足正式使用准入条件）**
- **第二轮定向复核明细（10 / 10 全部闭环）**：
  - `DEF-020`（P1）→ **`VERIFIED_CLOSED`**：`RefundAmountPickupAsync` 按批次首个非空 `PaymentsJson` 去重解析补差余额，经 2 品混合补差（余额 60 + 现金 40）整单退回实测余额精确回补 60、无双退。
  - `DEF-035`（P1）→ **`VERIFIED_CLOSED`**：`ExtractExternalMakeupPay` 按 `basePickupNo` 分组去重且三处财务查询取消 `MakeupPayAmount > 0` 预过滤，多品首行 `MakeupPayAmount=0` 场景下交接班现金钱箱（40）与财务总览外部流入（240）完全准确。
  - `DEF-025`（P1）→ **`VERIFIED_CLOSED`**：`CheckoutDialog.xaml.cs:156` → `PosCheckoutWindow.xaml.cs:1364` → `PosCashierService` → `EfPersistenceSession` 全链路贯通 `RuleId`，经多规则防篡改测试验证精准核销选定规则。
  - `DEF-016`（P1）→ **`VERIFIED_CLOSED`**：`MemberAssetBenefitService` 37/37 公开方法 100% 鉴权覆盖，经静态盘点与未登录异常测试验证。
  - `DEF-029`（P1）→ **`VERIFIED_CLOSED`**：`FinanceAnalyticsService` 16/16 公开方法 100% 鉴权覆盖，交接班储值按操作员过滤。
  - `DEF-019`（P1）→ **`VERIFIED_CLOSED`**：单品/批量数量与金额提货/退货全部写入 `MP-`/`MPR` 库存单据并展开套餐子品，退回单号使用序列防超 32 字符，批量提货返回真实主键 ID。
  - `DEF-002`（P1）→ **`VERIFIED_CLOSED`**：导入更新未填品牌列时经 `brandById` 继承原品牌 `CouponEnabled` 开关；`GoodsXlsx.Write` + `ReadImportRows` 动态矩阵列往返测试通过。
  - `DEF-032`（P1）→ **`VERIFIED_CLOSED`**：套餐销售与退货 `InventoryDoc` 成本均按子品实际成本累加（主品记 `0`），买卖单据成本（`-80.00` vs `+80.00`）完全对称，销量增减闭环。
  - `DEF-036`（P2）→ **`VERIFIED_CLOSED`**：交接班、财务总览与资金流水外部退款严格按退款发生时间（`UpdateTime`）归属，跨日退款不再双重扣减或污染历史班次。
  - `DEF-014`（P2）→ **`VERIFIED_CLOSED`**：`MemberEditorWindow.xaml.cs` 对不在开放列表的历史等级码以 `{code}（历史保留）` 呈现并保留原值。
- **全周期缺陷终态统计（37 项）**：
  - **P0（3 项）**：**3 / 3 `VERIFIED_CLOSED`**（100%）
  - **P1（20 项）**：**20 / 20 `VERIFIED_CLOSED`**（100%）
  - **P2（14 项）**：**11 / 14 `VERIFIED_CLOSED`**、**2 / 14 `VERIFIED_PARTIAL`**（`DEF-006`/`DEF-007` 后端规则均已闭环，仅留局部弹窗选图/选品 UI 优化项）、**1 / 14 `OPEN`**（`DEF-021` 涉数据库 Schema 新增 `request_no` 唯一列，留待用户确认延后或单独立项）。
- **验证限制（Limitations）**：
  1. `R41RealBackupMigrationTests`（`Category=RealBackup`）因沙盒无权读取工作区外历史备份 ZIP 未在本次沙盒中执行，需在本地宿主机命令行直接运行一次验证；
  2. 实体外设（扫码枪/小票打印机/客显副屏）与真实云端 Worker 公网联调需人工实机验收。
- **Git 状态**：所有 S4 / S4-R2 改动及台账更新保留在 `dev` 工作区，未提交、未合并、未推送，待用户确认后续提交/实机验收指令。

