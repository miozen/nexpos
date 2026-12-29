# MIGRATION_CONTRACT.md — 万象收银系统（Wanxiang POS）正式迁移契约

> 状态：P0.4 正式迁移契约（待 P0.4 审核确认；具体表结构随 P1~P5 纵向切片按本契约落地）
> 依据：`docs/DECISIONS.md`（D-001 ~ D-014）、`docs/MIGRATION_REVIEW.md`、`docs/TECHNICAL_VALIDATION.md`、`docs/ARCHITECTURE.md`
> 参考旧版基线：`money-pos` `main@af946b899dfb7546b9cf836fd9b4aab0dde02081`（全程只读）

---

## 1. 功能继承范围与业务等价标准

### 1.1 功能继承范围

| 类别 | 包含范围 | 等价标准与迁移约束 |
| --- | --- | --- |
| **完全继承** | 登录认证/角色/动态菜单、商品/品牌/分类/规格/等级价矩阵、套餐销售与子品扣库、库存盘点/出入库/流水/周转快照、收银台统一计价与结算、整单/部分退款、挂单、会员档案/双等级/充值/红冲/合并、整单满减券/会员券、QUANTITY/AMOUNT/TARGET 三类权益及凭证、财务看板/瀑布流/交接班/利润审计、打印配置与小票/钱箱、客显副屏、云同步 Outbox 发布端（+ 保留 `omnia-cloud` Worker/D1/Web/Telegram） | 在相同输入与初始状态下，新版每笔交易的**应收、扣券、让利、满减、找零、库存变化、会员余额/券/权益变化及财务报表统计**必须与旧版（在 D-01/D-02/D-04/D-05 明确修正范围外）精确到分/千分之一等价。 |
| **原生重构（能力等价）** | 本地文件与图片存储、定时调度（`PeriodicTimer` 替代 `@Scheduled`）、本地 SQLite 热备与格式校验、Windows 打印队列 RAW ESC/POS、WPF 第二窗口客显 | 替换运行机制但保持用户操作路径、快捷键习惯（`Esc`、`↑/↓`、`+/-`、`空格`、50ms 扫码缓冲）、打印小票版面及客显状态机一致。 |
| **显式移除** | 多租户管理/租户切换/`tenant_id` 隔离、`SysTenant` 业务语义、Electron/Vue/Java/Embedded MariaDB 运行时、WebSocket 客显、SSE 票据、Redis、七牛 OSS、`xxl-job-admin` | 不在新版工程与数据库中保留任何多租户或废弃基础设施代码。 |

### 1.2 核心业务规则与不变量（契约红线）

- 完整继承 `docs/MIGRATION_REVIEW.md` 第 3.1~3.3 节 **INV-01 ~ INV-14**（含 P0.2 修正后的 **INV-10** 幂等语义拆分：结算/权益购买提货回放结果，账本按 `request_no` 跳过，订单退款与已退 `AMOUNT` 提货防重拒绝如返回 `POS_REFUND_REPEAT`）。
- **明确保留的业务约束**：
  1. `AMOUNT` 权益提货退款仅支持整单退款，不支持部分退；
  2. `TARGET` 会员等级只升不降，订单退款仅记录 `REFUND_REVIEW_REQUIRED` 审计，不自动降级；
  3. **D-03 保留旧版退款规则**：部分退款按明细成交价 `goods_price * qty` 冲减，全部退清升级 `REFUNDED` 时保持旧版状态流转，**不引入整单优惠（满减/手工优惠）分摊，不改变现有退款计算及资产回补行为**。

### 1.3 已确认的缺陷修复范围（仅限四项，禁止擅改其他既有行为）

| 编号 | 缺陷项 | 新版契约要求 |
| --- | --- | --- |
| **D-01** | 支付找零归一化结果被覆盖 | 合并支付方式码规范化与找零分摊为单一原子步骤，严禁后续覆盖；真实持久化 `original_amount`、`net_amount` 与 `change_allocated`（找零仅归现金），确保交接班与日报现金净额准确。 |
| **D-02** | 满减金额超过会员金额边界 | 计价引擎中 `maxAllowedManual = max(0, memberAmount - voucherDeduct)`，避免合法 0 元手工优惠被误拦；满减规则配置侧校验 `0 < discountAmount <= thresholdAmount`。 |
| **D-04** | 品牌券开关与计价不一致 | 统一商品查询与计价引擎口径，统一遵循 `sys_brand_config.coupon_enabled`（关闭或未配置时单品券额归零）。 |
| **D-05** | 充值发券红冲 `voidRecharge` 盲删 | 为新版会员满减券明细增加 `source_order_no`；充值红冲按 `source_order_no`（及 `rule_id`）校验整批未核销后再作废，禁止跨单/跨规则盲删。 |

---

## 2. 版本基线与真实备份 37 张表差异核对

### 2.1 旧版参考基线、真实备份与实际使用版本核查

| 维度 | 事实核查结果 | 说明与契约要求 |
| --- | --- | --- |
| **参考源码基线** | `money-pos` `main@af946b899dfb7546b9cf836fd9b4aab0dde02081`（2026-10-26，tag `v1.0.14`） | 含 Flyway `V1.0.0` ~ `V1.0.29`（30 个脚本，共定义 **66** 张表）；含 `2026-10-13` 提交 `7726b87` 确立的 SemVer 版本契约。 |
| **真实备份样本** | `MoneyPOS_备份_1791803272356.zip`（`backupTime = 2026-10-12 19:07:49`，`appVersion = 2.2.0`） | 内部 `flyway_schema_history` 仅执行到 **`V1.0.3`**（2026-04-11）；`appVersion = 2.2.0` 为 `7726b87` 统一版本契约之前的旧版硬编码版本号。该包包含 **43** 张 `CREATE TABLE`、**37** 张有 `INSERT` 数据的表，总计 **39,238** 行记录及 `assets/`（4 个图片）。 |
| **门店基线确认** | **正式业务与迁移基线为 `v1.0.14`（`V1.0.29` Schema）** | 用户已确认门店实际收银机运行 **`v1.0.14`**，当前 `2026-10-12` 备份（`V1.0.3` Schema）为早期版本备份。以 `v1.0.14` 作为正式业务及数据迁移基线，后续补充 `v1.0.14` 真实备份用于完整迁移验证（不阻塞 P1）。 |
| **兼容要求** | **以 `v1.0.14` 为主线并保留 `V1.0.3` 早期备份兼容** | 不擅自切换旧版分支。新版旧备份导入器必须以 `v1.0.14`（`V1.0.29`）全量业务表为主契约，同时保留 `V1.0.3` 早期备份兼容能力（缺失表按空表/默认配置补齐，并校验多租户归属不得混并）。 |

### 2.2 真实备份 37 张有数据表 vs 43 张建表 vs 66 张源码全量表的精确差异

| 分类 | 数量 | 涉及表清单 | 差异原因与新版迁移处理 |
| --- | --- | --- | --- |
| **1. 真实备份有数据表** | **37 张** | `flyway_schema_history`、`gms_brand`、`gms_goods`、`gms_goods_category`、`gms_goods_combo`、`gms_inventory_doc`、`gms_inventory_doc_item`、`gms_inventory_order`、`gms_inventory_order_detail`、`gms_stock_log`、`gms_turnover_warning_snapshot`、`oms_daily_summary`、`oms_order`、`oms_order_detail`、`oms_order_log`、`oms_order_pay`、`oms_refund_idempotent`、`pos_coupon_rule`、`pos_member_coupon`、`pos_sku_level_price`、`provinces`、`sys_app_signature`、`sys_brand_config`、`sys_dict`、`sys_dict_detail`、`sys_permission`、`sys_print_config`、`sys_role`、`sys_role_permission_relation`、`sys_strategy`、`sys_tenant`、`sys_user`、`sys_user_role_relation`、`ums_member`、`ums_member_brand_level`、`ums_member_log`、`ums_recharge_order` | 构成当前实际门店运营主数据。除 `flyway_schema_history`（仅作版本识别不入业务表）、`sys_tenant`（单店去租户验证归属后剥离）及需映射为新版菜单/权限标识的 `sys_permission` 外，其余核心业务表完整迁移。 |
| **2. 真实备份仅建表无数据（空表）** | **6 张** | `gms_member_transaction`、`gms_promotion`、`gms_promotion_goods`、`pos_member_level`、`rpt_asset_daily_summary`、`rpt_member_asset_source` | `V1.0.0` 初始化遗留或未启用功能表：`rpt_asset_daily_summary` 与 `gms_promotion*` 全仓无业务写入方（历史废弃）；`pos_member_level` 为空表示当前未使用全局默认会员等级表而主要使用 `ums_member_brand_level`。新版若源码仍有读取（如 `pos_member_level`）则建空表，历史废弃零调用表（`rpt_*`、`gms_promotion*`）**不迁移**。 |
| **3. 源码基线 `V1.0.4~V1.0.29` 新增、当前备份未含表** | **23 张** | ① 会员品牌权益（17 张：`ums_brand_benefit_tier`、`ums_brand_amount_package`、`ums_member_quantity_right/_log`、`ums_member_amount_right/_log`、`ums_member_target_plan/_progress_log`、`oms_member_quantity_pickup/_item`、`oms_member_amount_receipt/_pay/_pickup/_item`、`oms_member_target_sale_contribution/_receipt/_pay`）；<br>② 单号序列与用户名保留（2 张：`trade_business_document_sequence`、`sys_username_reservation`）；<br>③ 会员合并审计（1 张：`ums_member_merge`）；<br>④ 云同步（3 张：`cloud_member_sync_outbox`、`cloud_member_sync_bootstrap`、`cloud_member_sync_config`） | 因当前备份停留在 `V1.0.3`（2026-04-11 Schema），该 23 张表在备份后于 2026-09~10 期间新增。导入早期 `V1.0.3` 备份时按空表初始化（并可从已有订单初始化单号序列游标）；导入 `V1.0.29` 备份时全部迁移。 |

---

## 3. 历史数据迁移与精度契约（不预写全部正式表结构）

1. **主键与业务编号保留**：
   - 完整保留历史 `bigint` 主键（雪花 ID 与自增 ID，确保云端 `memberId`、订单明细及 `assets/` 图片路径关联不断裂）与历史业务单号（`REQ...`、`QDP...`、`XS-...`、`TH...`、`RC...` 等）。
2. **精度与定点整数契约**：
   - C# 领域计算全部使用 `decimal`，舍入统一 `MidpointRounding.AwayFromZero`（Java `HALF_UP`）；
   - SQLite 持久化**按字段原始精度映射为 `INTEGER`**：金额列 `decimal(10,2)` / `(12,2)` / `(15,2)` 乘 `100`（分）；数量/库存列 `decimal(10,3)`（如 `gms_goods.stock`、`gms_stock_log.quantity`/`after_quantity`）乘 `1000`（千分之一）。
3. **关联关系与完整性检查**：
   - 旧库无物理外键（`FOREIGN KEY` 为 0）；新版建库可按需添加外键或严格引用检查，迁移导入前必须执行孤儿记录扫描（如无主订单明细、缺失商品引用、重复用户名、重复订单号），发现异常明确输出对账告警/拦截规则，不静默吞掉。
4. **租户字段移除与归属验证**：
   - 新版所有业务表不设 `tenant_id` 列；
   - 导入旧版备份时先扫描所有含 `tenant_id` 列的表，校验租户集合唯一（如仅含 `0`）；**若检测到多个不同业务租户混杂，立即中止导入，严禁自动合并**。
5. **时间与排序语义**：
   - 业务时间保留门店本地时间语义（ISO-8601 字符串精确保存），日汇总/交接班按本地营业日分桶；用户名、订单号、条码等唯一键显式约定大小写规范（如 `NOCASE` 或统一标准化）。

---

## 4. 备份导入、对账、切换及新版备份规范

### 4.1 旧版备份兼容导入（方案 A：无 MariaDB 直接解析）

- **唯一官方方案**：内置状态机 SQL 解析器（[PoC-2 已验证](file:///D:/20_Projects/wanxiang-pos/wanxiang-pos/docs/TECHNICAL_VALIDATION.md#三poc-2真实旧版备份兼容解析验证详录)），新版**不安装、不捆绑、不依赖 MariaDB**；严禁使用简单正则替换 SQL 方言。
- **产品边界与安全防护**：
  1. **完整数据迁移，非业务合并**：导入操作替换目标数据库与 `assets/` 完整恢复单元，不做双库记录合并；不复现 MariaDB 影子库机制。
  2. **兼容外层包裹与解压防护**：兼容根目录直放及单层包裹目录（如 `temp_<uuid>/`）；校验 `backup-manifest.json`（`appName=MoneyPOS`、`dbName=money_pos`，兼容无 manifest 旧包并标记兼容模式）；严格拦截 Zip Slip 路径穿越与 Zip Bomb 资源耗尽。
  3. **隔离导入 + 按映射规则精确对账 + 失败保护**：解压与转换仅在隔离临时目录与临时 SQLite 库中执行；**按明确表映射关系执行对账：直接迁移表必须核对行数 100% 一致且关键金额/数量汇总误差为 `0`，转换表、排除表（如废弃表/纯历史表/去租户表）及初始化补齐表（如 `V1.0.3` 缺失表）必须具备明确条文依据并记录计数，同时校验关键主键/单号与 `assets/` 文件完整**。任一校验失败直接丢弃临时目标，绝不触碰新版现库。
  4. **切换前备份与云同步禁发**：切换前必须先对新版当前数据库与 `assets/` 执行一次在线热备保存至回退目录；导入与切换全过程**禁止触发生产云同步**。

### 4.2 新版备份格式与恢复机制

- **命名规范**：`WanxiangPOS_Backup_yyyyMMdd_HHmmss.zip`（严禁沿用 `VanaPOS_` 或 `MoneyPOS_`）。
- **容器结构**：`manifest.json`（含 `formatVersion`、`appName="WanxiangPOS"`、`appVersion`、`dbMigrationVersion`、`backupTime`、以及逐文件 `SHA-256` 校验清单，暂不默认引入数字签名体系）+ `wanxiang.db`（通过 SQLite `BackupDatabase` 在线热备生成并经 `PRAGMA integrity_check == "ok"` 校验）+ `assets/`。
- **恢复机制**：验证清单与全量 SHA-256 → 在隔离临时目录校验备份 DB 完整性 → 在单实例写锁保护下先生成新版当前库与 `assets/` 的 `PreRestore` 安全备份并写入恢复状态标记 → 释放全部连接池（`ClearAllPools`）后分阶段替换数据库与 `assets/`（**不假定多文件替换天然原子**） → 若替换异常或启动检测到未完成恢复标记，自动或一键安全回退至 `PreRestore`。

---

## 5. 云端同步协议与历史云端数据兼容要求

- **全链路保留**：本地 Outbox → 后台调度发布（`PeriodicTimer`）→ HTTPS + HMAC-SHA256 → Cloudflare Worker（`omnia-cloud`）→ D1 数据库 → 网页会员查询 + Telegram 查询。
- **协议与历史数据兼容红线**：
  1. 继续保留 `POST /internal/v1/member-snapshots:batch` 与 `:test`，保留 `storeId`（默认 `store-01`）单店分区字段；
  2. 继续保留 `X-Omnia-Timestamp`（±5 分钟）、`X-Omnia-Nonce`、`X-Omnia-Body-SHA256`、`X-Omnia-Signature` 签名头；
  3. 严禁上传明文手机号，仅上传 `phoneHmac`、`phoneLast4Hmac`、`phoneMasked`、`nameNormalized` 及十进制字符串 `memberId` / `version`；
  4. 保留历史 `memberId` 主键与 `snapshot_version` 单调递增逻辑；云端快照版本连续性、历史 Outbox、签名密钥及恢复冲突处理将在 **P5/P6 专项验证** 中落地闭环（导入/切换期禁止擅自触发生产云同步，后续结合 `v1.0.14` 真实数据与签名配置验证 `bootstrap` / `beginRepair` / 冲突保护）。

---

## 6. 测试与验收体系契约

| 测试层级 | 覆盖范围 | 执行与隔离规范 |
| --- | --- | --- |
| **领域单元测试** | `PosMath`（正负边界 `AwayFromZero`）、计价顺序、支付找零归一化、业务不变量 `INV-01~14` | `dotnet test` 常规必跑，纯内存零 I/O。 |
| **SQLite 集成测试** | EF Core 10 迁移升级/回滚、短生命周期并发原子扣减、幂等回放与拒重、热备完整性 | `dotnet test` 常规必跑，使用临时库。 |
| **新旧业务等价测试** | 参考旧版 103 个测试输入与期望（计价/优惠/退款/套餐/权益/报表），随 P2~P5 逐模块落地 | 常规必跑，验证业务等价与 D-01/02/04/05 修复 + D-03 保留。 |
| **真实备份专项测试** | 读取 `WANXIANG_DATA_ROOT\migration` 真实脱敏/本地备份执行全量解析与对账 | **与常规自动化测试及 CI 隔离**（专用 Trait / 环境变量门控，无真实数据时跳过，真实数据绝不入库）。 |
| **Windows 真机验收** | 物理双屏定位与热插拔、实体键盘模拟扫码枪、58mm RAW 打印与钱箱弹开、断网云同步重试、热备/恢复演练 | 在对应业务阶段（尤其 P1/P3/P6/P7）按人工验收清单实机签字，**上线前必须全部完成**。 |

---

## 7. P2.1 账号、权限与门店配置映射（业务等价性记录）

### 7.1 旧版到新版字段映射

| 旧版表 / 字段 | 新版表 / 字段 | 转换规则与业务等价性 |
| --- | --- | --- |
| `sys_user.id` / `username` / `real_name` | `app_user.id` / `username` / `display_name` | 保留历史主键；登录账号统一 `Trim + ToLowerInvariant`；旧版重复用户名按 P6 对账规则拦截，不自动改名。 |
| `sys_user.password` | `app_user.password_hash` | 旧版 BCrypt 哈希原样保留并以 `$2a$` / `$2b$` / `$2y$` 识别；新版账号使用 PBKDF2-SHA256；旧哈希账号必须管理员重置后登录。 |
| `sys_user.status` / `enabled` | `app_user.enabled` | 停用语义等价；内置 `admin` 不允许停用。 |
| `sys_user.password_change_required`（新版初始化） | `app_user.must_change_password` | 新建库初始管理员及密码重置后的账号强制改密。 |
| `sys_role.id` / `role_code` / `role_name` / `description` | `role.id` / `role_code` / `role_name` / `description` | 仅保留一个内置 `ADMIN` 角色；旧版 `SUPER_ADMIN`、`level` 与 `ROLE_SUPER_ADMIN` 多套口径移除，统一映射为 `ADMIN`。 |
| `sys_role.is_builtin` / `is_admin` | `role.is_builtin` / `role.is_admin` | 内置角色拥有全部权限，不依赖 `role_permission` 行；不可改名、停用或删除。 |
| `sys_user_role.user_id` / `role_id` | `user_role.user_id` / `role_id` | 保留关联；旧版管理员角色统一映射到内置 `ADMIN`；单店去租户后不做 `tenant_id` 分区。 |
| `sys_permission.permission` | `role_permission.permission_code` | 仅映射 `PermissionCatalog` 白名单权限码；目录外旧权限不继承，P6 导入时输出排除清单。 |
| `sys_user_role` + `sys_role` + `sys_permission` | `CurrentUserSession.Permissions` | 登录时展开为权限快照；管理员角色按全部已知权限处理；Application 层逐次校验，界面仅控制显示。 |
| `sys_store.id` / `store_name` / `cash_float` / `low_stock_threshold` | `store_profile.id` / `store_name` / `cash_float_amount` / `default_low_stock_threshold` | P1 已建单店档案；金额与数量继续按 `scale=2/3` 定点整数存储；P2.1 新增字段不覆盖旧值。 |
| `sys_store.logo` / `icon` / `remark` / `contact_phone` / `address` | `store_profile.logo_path` / `icon_path` / `remark` / `contact_phone` / `address` | 资源路径保持相对路径语义；`assets/` 随新版备份一同迁移；空串归一为 `NULL`。 |
| `sys_print_config` | `print_config` | 单店 singleton 主键固定为 `1`；抬头、电话、地址、欢迎语、页脚、自动打印与钱箱开关逐项对应。 |
| `sys_brand_config` | `brand_config` | 品牌编码、名称与券启用标记逐项对应；品牌编码唯一且统一大写；价格矩阵与完整券规则留待 P4。 |
| `sys_strategy` | `business_strategy` | 单店 singleton 主键固定为 `1`；低库存预警、每日备份时间、快照刷新分钟与云同步开关逐项对应；云同步实际发布端留待 P5。 |

### 7.2 业务等价性边界

1. 旧版权限的菜单隐藏逻辑改为“菜单可见性 + Application 层权限校验”双层控制，**实际权限校验不再仅依赖界面**。
2. 旧版多租户、租户切换及多套管理员角色口径在 P2.1 不继承；保留员工、角色、权限与单店标识。
3. 旧版密码哈希不在本阶段实现 BCrypt 验证，避免在未引入第三方实现时误判密码正确；兼容入口以“识别 + 强制重置”落地，P6 正式导入时按本表输出待重置账号清单。
4. `store_profile` 增量迁移通过 `20261130110000_P21IdentityAndStoreConfig` 追加列，不重建 P1 表、不覆盖门店档案；已验证从 `20261130101500_InitialCreate` 升级保留原门店名称、备用金与库存阈值。

---

## 8. P2.2 商品资料域映射（业务等价性记录）

### 8.1 旧版到新版字段映射

| 旧版表 / 字段 | 新版表 / 字段 | 转换规则与业务等价性 |
| --- | --- | --- |
| `gms_brand.id` / `name` / `logo` / `description` | `product_brand.id` / `name` / `logo` / `description` | 保留历史主键；品牌名去首尾空格且唯一（`Trim`）；名称超过 16 字符按 validation 拒绝。 |
| `sys_brand_config.brand` / `coupon_enabled` / `level_codes` | `product_brand.id` / `coupon_enabled` / `level_codes` | 旧版 `sys_brand_config.brand` 实际保存 `gms_brand.id`（按品牌 ID 绑定，非品牌名/编码）；`coupon_enabled`（价+券双轨开关）与 `level_codes`（该品牌开放的会员等级码，逗号分隔、大写去重）随品牌一起迁移到 `product_brand`，供商品编辑弹窗动态生成矩阵；未配置的品牌按 `coupon_enabled=0`、`level_codes=''` 处理。P2.1 门店 `brand_config` 保留其门店配置用途，但不再作为等级价券额生效依据。 |
| `gms_goods_category.id` / `pid` / `name` / `icon` | `product_category.id` / `parent_id` / `name` / `icon` | 保留历史主键；`pid=0` 映射为一级分类；删除前校验无子分类与无商品引用，防止孤儿树。 |
| `gms_goods.id` / `brand_id` / `category_id` / `barcode` / `name` / `unit` / `size` / `description` | `product.id` / `brand_id` / `category_id` / `barcode` / `name` / `unit` / `size` / `description` | 保留历史主键；条码唯一；品牌/分类引用存在性校验；停用语义 `status` 取值 `SALE`/`DISABLED`。 |
| `gms_goods.purchase_price` / `sale_price` / `vip_price` / `coupon` / `avg_cost_price` / `last_purchase_price` | `product.purchase_price` / `sale_price` / `vip_price` / `coupon` / `avg_cost_price` / `last_purchase_price` | 金额 `decimal(10,2)` → `INTEGER`（×100，`MidpointRounding.AwayFromZero`）；`vip_price`/`coupon` 旧版历史字段保留供 P6 对账，实际等级价以 `sku_level_price` 为准。 |
| `gms_goods.stock` | `product.stock` | 数量 `decimal(10,3)` → `INTEGER`（×1000）；P2.2 建档初始库存为 0，库存变动业务留后续库存切片。 |
| `gms_goods.pinyin` / `mnemonic_code` / `is_discount_participable` / `is_combo` | `product.pinyin` / `mnemonic_code` / `is_discount_participable` / `is_combo` | 拼音/助记码保留用于搜索；满减参与标记与套餐标记逐项对应。 |
| `gms_goods_combo.id` / `combo_goods_id` / `sub_goods_id` / `sub_goods_qty` | `product_combo.id` / `combo_goods_id` / `sub_goods_id` / `sub_goods_qty` | 保留历史主键；禁止套餐含自身、数量必须为正、同一子品不重复；删除商品前校验无套餐引用。 |
| `pos_sku_level_price.id` / `sku_id` / `level_id` / `member_price` / `member_coupon` | `sku_level_price.id` / `sku_id` / `level_code` / `member_price` / `member_coupon` | 保留历史主键；`level_id` 经等级字典解析为 `level_code` 并统一大写；`(sku_id, level_code)` 唯一；金额 ×100 定点存储；仅写入所属品牌 `level_codes` 开放的等级，非双轨品牌券额归零、券额钳制不超过商品售价；券额是否生效遵 D-04 由所属商品品牌 `product_brand.coupon_enabled` 决定，未配置品牌按关闭处理。 |
| `sys_dict_detail`（`type=memberType`）的 `code` / `name` / `sort` / `enabled` | `member_level.level_code` / `display_name` / `sort_order` / `enabled` | 会员等级字典独立建档；等级码统一大写且唯一，沿用旧版语义（如 `LY_HG` / `WY_TS` / `AM_VIP`）；已被品牌 `level_codes` 开放或已有 `sku_level_price` 引用时禁止删除，防止矩阵残缺。 |
| 商品图片 `gms_goods.pic` / 品牌 `gms_brand.logo` / 旧备份 `assets/` | `product.pic` / `product_brand.logo` + 新版 `assets/` | 数据库仅存相对路径；媒体文件保存到独立数据目录 `WanxiangStorageOptions.AssetsDirectory`，随备份纳入 SHA-256 清单，不进源码仓库。 |

### 8.2 业务等价性边界

1. 增量迁移 `20261201000917_P22GoodsCatalog` 创建 5 张商品表，不重建 P1/P2.1 表、不覆盖门店档案与账号数据；已验证从 `20261130110000_P21IdentityAndStoreConfig` 升级保留身份数据并应用新迁移。
2. P2.2 返工（D-021）追加增量迁移 `20261201004809_P22BrandPriceMatrix`：仅向 `product_brand` 追加 `coupon_enabled` / `level_codes` 两列并创建 `member_level` 表（唯一索引 `uk_member_level_code`），不重建已有商品表、不覆盖门店档案与账号数据；验证从 `20261130110000_P21IdentityAndStoreConfig` 升级后当前迁移版本为 `20261201004809_P22BrandPriceMatrix`。
3. 单店去租户：所有商品表不设 `tenant_id`；P6 导入含 `tenant_id` 旧表时仍须校验租户集合唯一，多租户混杂立即中止。
4. D-04 口径在本切片落地为"等级价券额有效性查询"（`LevelPriceView.CouponEffective`），券双轨开关归属商品品牌 `product_brand.coupon_enabled`（旧版 `sys_brand_config` 按品牌 ID 绑定）；真正的计价并入 P3 统一计价引擎，本切片不实现收银计价。
5. 矩阵操作口径与旧版对齐：商品编辑弹窗按品牌开放等级动态生成矩阵，绿叶模式 `售价 = 会员价 + 券额` 双向联动钳制，非双轨券额归零；后端按差量写入 `sku_level_price` 并拒绝非开放等级，防止绕过界面写入脏数据。
6. 商品媒体资源（图片/视频）物理存放于独立数据目录 `assets/`，与源码仓库隔离，防止误删除与误提交。

---

## 9. 迁移对比清单（强制规则）

> 依据 D-022 / D-025 / D-028 与 `AGENTS.md` 第二节：**后端业务功能先 1:1 复刻，后允许变更；UI 风格按当前 WPF 统一（颜色/样式/字体不逐字复刻旧版 Vue），但布局结构必须尽可能贴近旧版（D-028 修正 D-025 的宽松表述）。**

### 9.1 强制流程
1. 每个旧版功能迁移前，先只读核查旧版源码与 v1.0.14 真实备份，逐项列出旧版行为（字段、校验、事务、状态机、界面操作路径、边界与异常）。其中 1:1 强制项为后端业务行为；界面仅核对操作路径，不核对颜色/样式/文字。
2. 产出对比清单后再编码；清单未获用户确认前不得开始该功能实现。
3. 清单中每一项必须落到三列：**旧版行为 → 新版实现 → 差异与依据**。差异只允许两类：① 已获用户明确许可的产品变更（注明决策号）；② 技术栈必要适配（注明原因，且不改变业务结果）。除此之外一律标为"待确认"，不得自行实现。
4. 实现完成后按清单逐项验收，未通过项不得声称等价。

### 9.2 清单模板
| # | 旧版功能/行为 | 新版实现 | 差异与依据 | 状态 |
| --- | --- | --- | --- | --- |
| 1 | （旧版源码/备份中的具体行为） | （新版对应实现，未实现写"待实现"） | 无差异 / D-0xx 已许可 / 技术适配说明 / 待确认 | 待确认 / 已实现 / 已验收 |

### 9.3 已获许可的既有差异（无需重复确认）
- D-017：单店去租户、内置单 `ADMIN` 角色、新建库单一 admin 账号与首登强制改密。
- D-019：自用桌面端密码策略简化为任意字符 1–128 位（禁空/全空白）。
- D-020：商品媒体资源存独立数据目录 `assets/`，DB 仅存相对路径。
- D-025：1:1 复刻范围限定后端业务功能；UI 颜色、样式、文字按当前 WPF 统一风格，不逐字复刻旧版 Vue。
- D-028（修正 D-025 表述边界）：UI 风格自由仅限于视觉层（配色/字体/圆角/控件样式）；**布局结构层必须尽可能贴近旧版**——信息架构、区域划分、字段列、操作路径按旧版界面复刻，不得自行另起一套布局。收银台按旧版“顶部导航 + 中部全宽购物车表格 + 底部三区控制台”实现；无“试算”按钮（自动防抖试算）。后续每个前端切片的对比清单须单列"界面布局映射"小节。

### 9.4 P2.2 价格矩阵返工记录（反面案例）
初版曾把旧版 `SKU × 会员等级` 品牌价格矩阵简化为普通等级价维护，被用户指出后按 D-021 返工才对齐。后续切片禁止再以"简化版"先行实现。

### 9.5 P2.3 对比清单
P2.3 库存/盘点/流水的逐项对比清单见 `docs/P23_INVENTORY_MAPPING.md`，覆盖数据映射、后端行为、界面操作与布局、权限菜单。7 项待确认事项已由用户按 D-024 全部裁决（"手工改库存要写流水，其余全部按旧版复刻"），清单已获确认并完成编码。

### 9.6 P2.3 实现落点
- 增量迁移：`20261201014327_P23InventoryStock`（`inventory_doc` / `inventory_doc_item` / `stock_log`）、`20261201014839_P23TurnoverSnapshot`（`turnover_warning_snapshot`）。
- Application 用例：`InventoryManagementService` 覆盖入库/WMA、盘点/int 截断、报损/CAS、手工改库存写 `MANUAL` 流水、流水查询（无权限校验）、进销存财报、周转预警与 30 天快照趋势。
- WPF 界面：主窗口独立"进销存管理"菜单，内含入库/盘点/报损/库存流水/进销存财报/周转预警/手工改库存 7 个页面；按当前 WPF 统一风格组织，操作路径与信息完整即可，颜色/样式/文字不要求逐字复刻（D-025）。Excel 导出 Sheet 名与列名按旧版保留。
- 唯一获许可的行为变更：手工改库存写 `MANUAL` 流水（D-024），其余按旧版复刻。

### 9.7 P2.4 会员档案对比清单（已确认 / 已实现）
P2.4 会员档案的逐项对比清单见 `docs/P24_MEMBER_PROFILE_MAPPING.md`，覆盖 `ums_member` / `ums_member_brand_level` / `ums_member_log` / `ums_member_merge` 字段映射、真实备份等级码核对、CRUD/删除守卫/导入导出/合并/沉睡/排行/Top20/权限/界面操作路径及 P3/P4 边界。8 项待裁决事项已由用户按 D-026 全部确认，核心原则为“先完整迁移旧版已有功能，调整与疑似缺陷修正另立清单”。

### 9.8 P2.4 实现落点
- 增量迁移：`20261201111500_P24MemberProfile`，只创建会员主档/品牌等级/流水/合并审计与 P3/P4 最小兼容表，不改动 P1/P2.1/P2.2/P2.3 既有表、不覆盖门店档案与账号数据。
- Application 用例：`MemberManagementService` 覆盖列表/详情、新增/编辑/逻辑删除、删除守卫、按手机号导入累加与复活、模板/资产导出、沉睡会员、排行榜、Top20、原始日志查询、合并预览/幂等执行；所有入口在 Application 层校验 `member.view/add/edit/delete`。
- WPF 界面：主窗口新增“会员档案”按钮并按会员权限码联动；`MemberManagementWindow` 含会员档案/资产流水/沉睡与排行/会员合并 4 页，另有会员编辑、品牌等级下拉、全景画像与 Top20 弹窗；按当前 WPF 统一风格组织，操作路径与信息项完整即可。
- 完整迁移边界：充值/红冲、权益中心与聚合资产权益历史仍留 P4/P5，但不是“不做”；相关最小兼容表已在本切片创建以保证删除守卫、导入发券、合并与 Top20 可完整复刻。
- 快速定位（用户两次反馈后按 D-022 逐行核对旧版修正）：`SearchMembersAsync` 对齐旧版 `PosServiceImpl.listMember`，仅按 `name`/`phone` 模糊匹配，不查卡号、不排序、不截断；`MemberQuickSearchPolicy` 复刻旧版前端“纯数字少于 4 位不发请求”与上下键到头停止；WPF 复刻 `el-select remote` 交互——输入即搜（300ms 防抖）、**锚定输入框的浮层下拉（与输入框同宽、不参与布局、浮在档案列表之上）**、上下键导航、回车选当前项（未高亮时选第一条）、点击项后才按该会员 `code` 过滤表格，不再固定取第一条。
- 疑似缺陷与风险：手机号后端校验、卡号 DB 唯一约束、编辑写回券额、导入幂等、导出含已删会员、字典外等级码、删除守卫“非 0”判断、已删会员详情行为统一登记在 `docs/POST_MIGRATION_FIX_CANDIDATES.md`，迁移阶段不自行修正。

### 9.9 P3 普通收银交易闭环对比清单（已裁决 D-027）
- 2026-12-02 用户确认 P2 收口并授权启动 P3；按 D-022 先做旧版只读核查并产出对比清单，清单已获用户逐项裁决（D-027），进入编码阶段。
- 逐项对比清单见 `docs/P3_POS_CHECKOUT_MAPPING.md`，覆盖 `oms_order`/`oms_order_detail`/`oms_order_pay`/`oms_order_log`/`oms_refund_idempotent`/`trade_business_document_sequence` 字段映射、统一计价引擎五步顺序、结算编排与幂等、支付归一与找零（D-01）、退款规则（D-03 保留）、小票/钱箱、挂单、客显副屏、扫码防抖、权限码。
- 9 项裁决（D-027）：购物车/挂单持久化确认技术适配；订单状态机完整枚举 + 大小写不一致保留；D-02 按 P3 落地；支付方式全集全量纳入；**退款原因字段新增（获许可的产品变更/与旧版差异）**；客显按旧版完整复制纳入 P3；订单日志与库存/资金流水纳入 P3；延迟提货纳入 P4（P3 仅留接入边界）；真机联调不启动。
- 关键事实：旧版购物车为前端内存、挂单为 `localStorage`，均无后端表；退款原因字段全库不存在（新版新增，D-027 #5）；P2.4 已建 5/6 列最小 `sales_order`/`sales_order_item`，P3 在其上扩展，不另起第二套订单口径。

### 9.10 P3 实现落点与验证（2026-12-02）
- **状态**：P3 编码完成，Release 编译 0 警告 0 错误，全量自动化测试 **165/165 通过**（Domain 72 / Desktop 47 / Integration 46，`Category!=RealBackup`），待人工验收。
- **迁移**：`20261202002759_P3PosCheckout`（销售订单/明细扩展，支付/日志/幂等/日序列/会员资金流水表，退款原因字段，去 tenant_id）+ `20261202010113_CustomerDisplayConfig`（客显配置四项表）。最新迁移为后者。
- **统一计价红线落地**：试算与正式结算共用 `PosCalculationEngine`，无第二套计价体系；P4 权益接入复用同一引擎。金额 DECIMAL 中间不舍入、最终 HALF_UP(2)，持久化定点整数 ×100/×1000。
- **决策落实**：D-01 找零单一原子步骤；D-02 手工优惠上限 `max(0, member−voucher)`；D-03 部分退升级整单退只改状态不清零优惠字段；D-027 #5 退款原因新增字段（与旧版显式差异）；#6 客显三态 + 四项配置；#9 真机外设联调延后（小票/钱箱/扫码枪/副屏仅验软件路径与降级）。
- **新增字段声明**：`refund_reason`（D-027 #5 获许可的产品变更）；`customer_display_config` 四项配置（旧版 JSON 存 SYSTEM_SETTING，新版独立表）。除此之外 P3 未新增旧版不存在的业务字段。
- **人工验收**：清单见 `docs/P3_ACCEPTANCE_CHECKLIST.md`（9 节，含明确差异与延后项）。

### 9.11 R3.6 会员资产与复杂权益对比清单（已验收通过，2026-12-24）
- 依据 D-035 先完备后台模块（R3.6～R3.9）再回归 R3.5 前台终极收口，已完成旧版 `UmsMemberRechargeService` / `UmsRechargeOrder` / `MemberRechargeDialog.vue` / `RechargeOrderDetail.vue` 只读核查及三类复杂权益（`QUANTITY` / `AMOUNT` / `TARGET`）契约整理。
- 逐项对比清单见 `docs/R3_6_MEMBER_ASSETS_BENEFITS_MAPPING.md`，覆盖余额充值/赠券、直充会员券、发满减券、D-036 负数扣减、充值红冲（含 D-05 `source_order_no` 精准撤销修正）、权益档位管理、金额权益包管理与会员权益中心全生命周期；**已于 2026-12-24 完成开发、验证并获用户人工验收通过**。

### 9.12 R3.7 营销与满减券规则对比清单（已验收通过，2026-12-24）
- 依据 D-035 顺序进入 R3.7，已完成旧版 `PosCouponRule` / `PosCouponRuleController` / `BatchIssueVoucherDTO` 与 `oms/analysis/marketing.vue` 只读核查。
- 逐项对比清单见 `docs/R3_7_MARKETING_AND_COUPONS_MAPPING.md`，覆盖满减券规则 CRUD（D-02 校验与删除守卫）、批量发券召回（`BatchIssueVoucherDTO`）、收银台可用卡包聚合（`getMemberCoupons`）与营销作战看板（品类占比、Top 50 爆品榜、品类创收榜与单品多日动销折线对比）；**已于 2026-12-24 完成开发、验证并获用户人工验收通过**。

### 9.13 R3.8 财务、交接班与决策看板对比清单（待用户确认，2026-12-24）
- 依据 D-035 顺序进入 R3.8，已完成旧版 `finance/*`、`oms/analysis/*`、`oms/report/index.vue`、`oms/audit/index.vue` 与 `OmsSalesAnalysisController` 只读核查。
- 逐项对比清单见 `docs/R3_8_FINANCE_SHIFT_DASHBOARD_MAPPING.md`，覆盖首页仪表盘、今日财务大屏（资金瀑布等式）、交接班对账单、利润暴击榜、毛利快照审计、支付渠道占比分析、收银风控雷达、销售大盘、经营业绩汇总报表（日/周/月）与客流价值/潮汐趋势分析共 11 个页面（**已获用户确认验收通过并推送 `origin/dev`**）。

### 9.14 R3.9 系统管理、备份与恢复对比清单

- 逐项对比清单见 `docs/R3_9_SYSTEM_BACKUP_MAPPING.md`，覆盖权限目录、字典管理（含品牌会员等级双向联动）、客显配置（含三态模拟预览）、小票打印配置（含 58mm 实时预览与测试打印）、经营策略与门店配置（含旧版 7 项决策算法参数）及数据备份与恢复（一键热备、归档校验/导出、PreRestore 保护灾难恢复与执行控制台）共 6 个工作区页面（**已获用户确认验收通过并推送 `origin/dev`**）。

### 9.15 R3.5 前台 POS 收银台 1:1 终极收口对比清单

- 逐项对比清单见 `docs/R3_5_POS_CHECKOUT_FINAL_MAPPING.md`，覆盖收款崩溃与性能修复、底部高度压缩与一键挂单、购物篮加减与库存不足极速补货、会员价格矩阵与价券双轨实时试算、1:1 混合收银工作站（空格直达/满减券/TARGET 升级计划/动态支付子标签/整单优惠/免券开关）、销售单查询与审计中心、顶部 5 大快捷入口全贯通及客显实时结构化联动。

### 9.16 V1.0.14 会员权益与混合收银台升级计划 1:1 补齐（P0 对比清单，2026-12-28）

> 唯一只读对照基线：`D:\20_Projects\nexpos\money-pos`（万象收银 V1.0.14，见 D-038）。

| # | 旧版 V1.0.14 行为 | 新版 NexPOS P0 实现 | 差异与依据 |
| --- | --- | --- | --- |
| 1 | `CheckoutModal.vue` 按购物车商品品牌调用 `target-plan-options`，逐条展示 `[☑ 计入] 目标名 本单计入￥X`（`max(0, subTotalMember - actualSubTotalCoupon)`，整单优惠与满减券不扣减进度） | `CheckoutDialog` 加载 `ListCheckoutTargetPlanOptionsAsync`，默认每品牌勾选 1 个计划（同品牌互斥）、可逐条关闭，切换「免收会员券」时实时重算本单计入额 | 无业务差异；UI 按星云蓝紫风格（D-025/D-028） |
| 2 | `CheckoutOrchestrator` + `AutomaticTargetContributionService` 在结算同事务内校验所选计划有效性及同品牌单选守卫，按已落库订单明细净额累计进度并写入 `SALE_CONTRIBUTION` 流水；达标后按 `activateTierIfHigher` 执行等级「只升不降」自动晋升 | `PosCashierService.CheckoutAsync` 同事务调用 `ApplySelectedTargetPlansAsync` + `MemberTierPromotionHelper.ActivateTierIfHigherAsync`，幂等键 `{orderNo}-TARGET-{planId}` | 增量迁移 `20261228100000_R35TargetProgressActionAndAudit` 为 `member_target_progress_log` 补充 `action` 与 `request_no` |
| 3 | `OmsOrderRefundServiceImpl` 整单/部分退款调用 `markRefundReviewRequired`，仅记录 `REFUND_REVIEW_REQUIRED` 复核审计日志，不扣减计划进度、不自动降级会员等级 | `OrderRefundService.RefundAsync` 整单/部分退款同事务按 `ref_order_no` 写入 `REFUND_REVIEW_REQUIRED` 审计流水（幂等键 `{reqId}-TARGET-{planId}`），保留 D-010 不自动降级规则 | 无差异 |
| 4 | `BenefitOperationHistory.vue` 在三类权益专板底部展示办理流水（10/20 条切换），点击关联单据号直查 `ORDER` / `QUANTITY_PICKUP` / `AMOUNT_PICKUP` / `AMOUNT_RECEIPT` / `TARGET_RECEIPT` 详情（凭证含 `paySubTag` 字典中文） | 新增 `BenefitOperationHistoryControl`、`BenefitPickupReceiptWindow`、`BenefitReceiptDetailWindow` 并复用 `OrderDetailWindow`，支持 10/20 条切换与 5 类单据直查 | 无业务差异；星云蓝紫弹窗支持 `Esc` 关闭（D-037） |
| 5 | `MemberBenefitWorkspace.vue` 前后台统一工作区：顶部独立选会员（不干扰 POS 销售会员）→ 三张大卡片首页（商品寄存 / 品牌权益包 / 会员升级计划）→ 各专板内嵌办理流水 | 重构 `MemberBenefitPage` 为前后台统一三卡片工作区；引入 `useCashierSession` 参数修复前台收银员会话权限（`MemberBenefitPage` 与 `MemberBenefitActionWindow` 同步修复） | 无业务差异 |
| 6 | `QuantityBenefitPanel.vue` + `CheckoutOrchestrator.orchestrateDeferredQuantity`：独立多商品清单 + 统一计价试算 + 整单优惠 + 组合支付，确认收入但不扣实体库存并生成 `QDP` 正式订单；一单多品提货预览与原子出库 | 新增 `PosCashierService.CheckoutDeferredQuantityAsync`、`MemberAssetBenefitService.PreviewQuantityPickupAsync` / `BatchPickupQuantityRightsAsync` 与 `QuantityDepositConfirmWindow` / `QuantityPickupPreviewWindow`，办理流水点击 `QDP` 单号直查订单、点击 `QP` 单号聚合展示多品提货单 | 无业务差异 |
| 7 | `AmountBenefitPanel.vue` + `BenefitPaymentEditor.vue`：组合支付购包并生成权益凭证；选包 + 扫码/搜索同品牌多品 → 预览金额（商品金额/权益抵扣/补差/余额后）→ 有补差走组合支付确认提货 | 新增 `BenefitPaymentEditorControl`、`AmountPaymentConfirmWindow` 与 `PreviewAmountPickupAsync` / `BatchPickupAmountRightAsync`；增量迁移 `20261228110000_R35BenefitP1PaymentsJson` 持久化组合支付及 `paySubTag` 渠道明细，供权益凭证与提货单 1:1 展示 | 无业务差异 |
| 8 | `TargetBenefitPanel.vue`：建立计划支持初始进度（`initialProgress`）；取消计划仅允许无后续销售/补差/豁免流水的进行中计划且必填取消原因 | `MemberTargetPlan.Create` 支持 `initialProgress`（达标时同步触发只升不降晋升）；`CancelTargetPlanAsync` 与 `TargetPlanCancelDialog` 强制校验必填原因与无后续流水守卫 | 无业务差异 |

### 9.17 R3.10 NexPos云同步对比清单（已确认，2026-12-29）

> 唯一只读对照基线：`D:\20_Projects\nexpos\money-pos`（万象收银 V1.0.14，见 D-038）；产品与协议命名统一见 D-039。

| # | 模块/维度 | 旧版 V1.0.14（Omnia Cloud 会员同步） | 新版 NexPOS（NexPos云同步） | 差异与依据 |
| --- | --- | --- | --- | --- |
| 1 | 菜单与展示名称 | 菜单名「Omnia Cloud 配置」，页标题「Omnia Cloud 会员同步」 | 左侧菜单 `系统管理 → NexPos云同步`（`sys-cloud`），页标题与文案统一为「NexPos云同步」；同步更新 `SystemPermissionService` 种子名称 | 用户指令显式更名（D-039） |
| 2 | 数据库表结构 | `V1.0.23~V1.0.29` 三张表：`cloud_member_sync_outbox`（`(tenant_id, member_id)` 唯一）、`cloud_member_sync_bootstrap`（主键 `tenant_id`）、`cloud_member_sync_config`（单行 `id=1`，含 `tenant_id`、`store_id` 默认 `store-01`、`initial_backfill_batch_size` 默认 500；`V1.0.29` 已删 `key_id` 与 `initial_backfill_enabled`） | 增量迁移 `20261229100000_R310CloudMemberSync` 建同结构三张 SQLite 表；按单店去租户移除 `tenant_id` 列：`outbox` 以 `member_id` 唯一、`bootstrap` 单行主键 `id=1`、`config` 单行主键 `id=1` 保留 `store_id`（默认 `store-01`） | 单店去租户适配（D-013 / D-039），其余状态列、索引与默认值 1:1 |
| 3 | 快照组装器 | `MemberCloudSnapshotAssembler` 只读会员当前投影（不含流水/订单/成本）：`status`（`ACTIVE`/`DELETED`）、`balance`/`couponBalance`、`brandLevels`、`brandLevelDescriptions`（品牌名→等级中文）、`unusedCoupons`（按 `ruleId` 汇总）、`quantityRights`、`amountRights`、`targetPlans`（`remainingAmount = max(target - progress, 0)`） | `MemberCloudSnapshotAssembler` 1:1 复刻全部字段与计算口径，直接读取本地 SQLite 当前状态 | 无业务差异 |
| 4 | 线协议与签名 | `POST /internal/v1/member-snapshots:batch` 与 `:test`；仅传 `phoneHmac` / `phoneLast4Hmac` / `phoneMasked` / `nameNormalized`，绝不传明文手机号；`memberId` 与 `version` 序列化为十进制字符串；签名头 `X-Omnia-*`；`canonical = "POST\n{path}\n{ts}\n{nonce}\n{sha256}"`；校验 `:batch` 返回 `accepted == count`、`:test` 返回含 `"ok":true` | `MemberCloudSyncRequestFactory` + `HttpsMemberCloudSyncPublisher`（`HttpClient` 连接超时 10s、请求超时 20s）；签名头两端同步统一为 `X-NexPOS-Timestamp` / `X-NexPOS-Nonce` / `X-NexPOS-Body-SHA256` / `X-NexPOS-Signature`，其余路径、算法、JSON 字段与脱敏规则 100% 复刻 | 用户确认客户端与 Cloudflare Worker 同步去 Omnia（D-039） |
| 5 | Outbox 事务标记 | 同一会员合并为一条记录（`snapshot_version += 1`、`status = PENDING`、清空错误/重试）；在会员 CRUD/导入/发券、储值/红冲、POS 结算/延迟寄存/退款、三类权益全生命周期写事务内标记 `UPSERT`，删除与合并来源标记 `TOMBSTONE`、合并目标标记 `UPSERT`；绝不在业务事务内发 HTTP | `MemberCloudSyncOutboxService` 参与既有本地 EF/SQLite 写事务（回滚即同步回滚），覆盖全部上述业务入口；绝不在业务事务内执行网络 I/O | 无差异 |
| 6 | 调度、恢复、退避与全量回填 | `@Scheduled(60000ms)`：仅 `enabled=true` 时运行；先恢复超时 5 分钟的 `PROCESSING` 任务为 `FAILED`；再执行 `enqueueNextChunk`（`PENDING` 仅扫未删写 `UPSERT`，`REPAIRING` 扫全量含已删写 `TOMBSTONE`，每批默认 500 上限 1000）；每次领取最多 50 条到期任务 CAS 置 `PROCESSING`；成功 CAS 置 `SENT`，失败指数退避 `min(3600, 30 * 2^min(retry-1, 6))` 秒 | 接入已有 `BackgroundSchedulerService`（60 秒 `PeriodicTimer`），完整复刻卡死恢复、分片回填/修复、CAS 领取/确认与指数退避算法；提供「立即同步」「重新同步全部会员」手动入口 | 技术栈由 Spring `@Scheduled` 适配为 `PeriodicTimer`（D-010），业务行为 1:1 |
| 7 | 权限与密钥安全 | `omniaCloud:view` 查看状态与配置（不返回明文密钥）；`SUPER_ADMIN` + `omniaCloud:manage` + 本机 loopback 允许保存配置、按需显隐密钥（`reveal-secrets`）、测试连接、立即同步、全量重推 | 查看需后台管理员会话 + `StoreView`；保存配置、显隐密钥、测试连接、立即同步、重新同步全部会员需后台管理员会话 + `StoreEdit`（或管理员角色 `IsAdmin`）；WPF 原生单机天然本机操作；密钥默认不明文下发、不记日志，点击小眼睛按需读取 | 单机桌面适配，权限与密钥最小暴露语义一致 |
| 8 | 页面布局与交互 | `omniaCloud/index.vue`：顶部标题+刷新状态 → 状态横幅 → 云端同步设置表单（地址、门店标识、两项密码框含小眼睛显隐、同步开关、4 个动作按钮含重推二次确认）→ 3 张概览 KPI 卡 → 同步队列描述表 → 首次同步进度描述表 | 新增 `CloudSyncPage.xaml(.cs)`，1:1 复刻全部区域、字段、按钮禁用态与 `NebulaConfirmDialog` 二次确认；按星云蓝紫统一风格实现，并接入 `IAdminPage` 未保存修改离开确认（UI-015） | 视觉按星云蓝紫统一（D-025），布局与交互路径 1:1 |


### 9.18 R4.1 旧版真实备份兼容迁移工具（方案 A）与零误差对账对比清单（待用户确认，2026-12-29）

> 唯一只读对照基线：`D:\20_Projects\nexpos\money-pos`（V1.0.14，见 D-038）；实测真实备份样本：`D:\20_Projects\nexpos\MoneyPOS_备份_1796038956129.zip`（`appVersion=1.0.14`，`backupTime=2026-11-30 19:42:32`，`money_pos.sql` 8.58MB，66 张建表 / 44 张有数据表 / 5 个 `assets/` 媒体文件，全程只读）。

| # | 维度 | 旧版 V1.0.14 备份结构与行为 | 新版 NexPOS R4.1 方案 A 实现 | 差异与依据 |
| --- | --- | --- | --- | --- |
| 1 | 归档解压与安全防护 | 单层包裹目录 `temp_<uuid>/` 下含 `backup-manifest.json`（`appName=MoneyPOS`、`dbName=money_pos`）、`money_pos.sql`、`assets/`；依赖本机 MariaDB 影子库恢复 | 零 MariaDB 依赖：内置流式解压器，兼容根目录直放与单层包裹目录，严格拦截 Zip Slip 路径穿越与 Zip Bomb；兼容无 manifest 早期备份并标记兼容模式 | D-009 / 方案 A（去 MariaDB） |
| 2 | SQL 解析引擎 | `mysqldump` 多行 `INSERT INTO \`tbl\` VALUES (...),(...);` 与 `CREATE TABLE` DDL | 新增流式状态机解析器 `MariaDbDumpParser`：从 `CREATE TABLE` 动态提取每表列序（兼容 `V1.0.3`~`V1.0.29`），完整解析引号转义、内嵌逗号/括号/分号与 `NULL`，严禁正则替换 | 方案 A 契约（4.1 节） |
| 3 | 单店去租户守卫 | 业务表普遍含 `tenant_id` 与 `sys_tenant` | 导入前扫描全部含 `tenant_id` 的有数据表，校验非系统租户集合唯一；若检测到多租户混杂立即中止，严禁自动合并；通过后移除 `tenant_id` | D-013 单店去租户 |
| 4 | 主键、精度与表映射 | 66 张旧表（44 张有数据）：雪花 ID / 自增 ID、金额 `decimal(10,2)`、库存 `decimal(10,3)`、BCrypt 密码哈希、权限码 | 完整保留全部原始 `id`（含雪花 `member_id`）与单号；金额 ×100 / 数量 ×1000 定点整数（`AwayFromZero`）；覆盖用户/角色/权限/字典/门店配置/品牌价格矩阵/商品/套餐/库存/盘点/流水/周转/会员/品牌等级/流水/充值/满减券/三类权益/销售订单/支付/退款/序列/云同步全部直接迁移表；旧版 BCrypt 哈希按 D-018 保留；排除表（`flyway_schema_history`/`sys_tenant`/`provinces`/废弃空表/遗留双轨 `gms_inventory_order*`/`oms_daily_summary` 缓存）逐项记录计数与依据 | D-013 / D-018 / D-024 |
| 5 | 云同步禁发保护 | `cloud_member_sync_config` 可能原为 `enabled=1` | 迁移 `cloud_member_sync_outbox`（保留 `snapshot_version` 连续性）、`_bootstrap` 与 `_config`，但**强制重置 `enabled = false`**，严禁导入/切换期误发生产云同步 | 迁移契约 4.1 #4 |
| 6 | 隔离导入与零误差对账 | 无自动对账报告 | 全程在独立临时目录 + 临时 SQLite 库执行；完成后自动生成 `LegacyMigrationReconciliationReport`：逐表核对「源行数 == 目标行数」、核心金额/库存汇总误差必须严格 `0`（会员总余额/总券额、商品总库存、订单应收/实付、明细总数量、充值总额、权益剩余额）及 `assets/` 文件数与字节数 100% 一致；任一误差非 0 立即中止并丢弃临时库 | 迁移契约 4.1 #3 |
| 7 | 干跑试算与 PreRestore 切换 | 影子库覆盖 | 在「数据备份与恢复」页新增「旧版 MoneyPOS 备份迁移」卡片，支持：① **试跑对账（干跑）**（仅输出完整对账报告，不碰现库）；② **正式迁移并切换**（先创建 `PreRestore` 热备点，通过零误差门禁后替换数据库与 `assets/`，异常自动回退） | 迁移契约 4.1 #4 & 4.2 |
| 8 | 自动化与真实备份专项回归 | 无 | 新增 `R41RealBackupMigrationTests.cs`：① 常规单元测试（状态机边界、多租户拦截、Zip Slip 防护、合成端到端对账，CI 必跑）；② `[Trait("Category", "RealBackup")]` 真实备份专项回归（实测 8.58MB `MoneyPOS_备份_1796038956129.zip` 全量零误差对账，CI 常规自动隔离） | 迁移契约第 6 节 |
