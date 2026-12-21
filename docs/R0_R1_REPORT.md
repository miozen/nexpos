# R0 / R1 阶段报告 — NexPOS 项目更名、基线冻结与轻量级迁移资产盘点

> **报告日期**：2026-12-21  
> **所属分支**：`feature/ui-first-migration`  
> **关联决策**：`docs/NexPOS-MIGRATION-DECISIONS.md`、`docs/DECISIONS.md`（D-001 ~ D-029）

---

## 一、双基线确认（R1 7.1）

| 基线类别 | 实体路径 / Git 坐标 | 有效状态与定位 |
| --- | --- | --- |
| **业务基线（原 Money-POS）** | `D:\20_Projects\money-pos`（只读；本地检出 `dev@2854b8f6c5a59d8c66d6415f85bf9e1ecb9f8d8f`，工作区干净；源码基线 `v1.0.14` / Flyway `V1.0.29`，66 张表） | 业务规则、计算公式、状态机、字段口径与交互流程真源。 |
| **技术资产基线（更名前 WanxiangPOS）** | 分支 `dev` @ `81d2797cc288fa743f1cf0e679042851ab2bbe6d`；标签 `baseline/wanxiang-pos-pre-rename` | 冻结 P1 基础工程、P2.1 身份/配置、P2.2 商品资料/价格矩阵、P2.3 库存/盘点/财报/周转、P2.4 会员档案、P3 普通收银交易闭环（含 1:1 补齐与 UI 修复）；共 10 个增量迁移与 167 项自动化测试。 |
| **NexPOS 迁移开发分支** | 分支 `feature/ui-first-migration`；R0 更名提交 `41c569c01647816fe62f62cdff524d72e0aa8a9d` | 远端 `origin` 已指向 `ssh://git@ssh.github.com/miozen/nexpos.git` 并验证连通；方案 B 后续垂直迁移以此分支推进。 |

> 约束重申：不将已有原生代码默认视为正确业务基线；每个模块在 R3 进入垂直迁移时仍须以原 `Money-POS` 为准核对业务规则并通过人工验收 A/B 及 Codex 定向审查。

---

## 二、R0 更名范围、兼容保留项与验证证据

### 2.1 项目内部更名范围（已落地于提交 `41c569c`）
- 解决方案与工程目录/文件：`NexPOS.sln`、`src/NexPOS.{Domain,Application,Infrastructure,Desktop}/NexPOS.*.csproj`、`tests/NexPOS.{Domain,Integration,Desktop}.Tests/NexPOS.*.csproj`。
- 程序集、根命名空间与产品信息：根命名空间统一为 `NexPOS.*`，主应用输出 `NexPOS.exe`（`<Product>NexPOS</Product>`），`InternalsVisibleTo("NexPOS.IntegrationTests")`。
- WPF XAML 与应用标题：`x:Class` / `clr-namespace` 统一更新为 `NexPOS.Desktop.*`；登录窗、主工作台、客显副屏标题与单实例提示文案更新为 `NexPOS`。
- CI 与开发脚本：`.github/workflows/ci.yml` 更新为 `NexPOS CI` / `NexPOS.sln`；`scripts/Initialize-DevEnvironment.ps1` 与 `scripts/Test-DevEnvironment.ps1` 更新标题为 `NexPOS`、项目路径为 `D:\20_Projects\wanxiang-pos\nexpos`；`README.md` 增量更新。

### 2.2 刻意保留旧名称的兼容项及原因
| 保留项 | 具体标识 | 保留原因 |
| --- | --- | --- |
| SQLite 数据库文件与结构 | `wanxiang.db`、全部表名/字段名/索引/10 个迁移 ID | 避免破坏既有数据库升级链路与历史迁移记录。 |
| 备份清单格式 | `BackupService.ExpectedAppName = "WanxiangPOS"`、`WanxiangPOS_Backup_*.zip` | 保证 v1 备份包恢复兼容性；变更需升格式版本并做双兼容。 |
| 密码哈希前缀 | `$wx-pbkdf2$v1$` | 修改将导致既有账号密码全部无法验证登录。 |
| 程序单实例互斥锁 | `Local\WanxiangPOS.SingleInstance` | 明确列为谨慎兼容项，避免新旧实例同时运行争抢同一 SQLite 库。 |
| 数据目录与配置/环境变量 | `D:\30_Data\WanxiangPOS-Dev`、`%LOCALAPPDATA%\WanxiangPOS`、`WANXIANG_*`、`appsettings.json` `"WanxiangPOS"` 节、`wanxiang-yyyyMMdd.log` | 避免改变现有数据存储路径与环境脚本兼容。 |
| 内部持久层类型名 | `WanxiangDbContext`、`WanxiangStorageOptions`、`AddWanxiangInfrastructure` | 根命名空间已统一为 `NexPOS.*`，保持类名避免无谓迁移快照抖动。 |
| 历史参考与冻结目录 | `poc/`、`money-pos` 引用及历史阶段报告/决策记录 | 保持历史事实与追溯真实性，不对历史文档做失真替换。 |

### 2.3 R0-D 技术验证结果（2026-12-21 实测）
1. **NuGet 还原**：`dotnet restore NexPOS.sln` — 7 个工程全部还原成功。
2. **Release 编译**：`dotnet build NexPOS.sln -c Release -m:1 --no-restore` — 7 个工程全部成功，**0 警告 0 错误**。
3. **自动化测试**：`dotnet test NexPOS.sln -c Release --no-build --filter "Category!=RealBackup"` — **167/167 通过**（`NexPOS.Domain.Tests` 72、`NexPOS.Desktop.Tests` 47、`NexPOS.IntegrationTests` 48，含分层引用守卫与 `HasPendingModelChanges() == false` 验证及 WPF XAML 资源加载测试）。
4. **自包含发布**：`dotnet publish src/NexPOS.Desktop/NexPOS.Desktop.csproj -c Release -r win-x64 --self-contained true -o D:\30_Data\WanxiangPOS-Dev\test\r0-nexpos-publish` — 成功生成 `NexPOS.exe`。
5. **隔离数据冒烟与单实例验证**（目录 `D:\30_Data\WanxiangPOS-Dev\test\r0-nexpos-smoke-20261221`）：
   - 并发双开验证：获锁实例退出码 `0`（`WasStoreProfileBootstrapped=true`、`AdminRoleCreated=true`、`AdminUserCreated=true`、`JournalMode=wal`、`SynchronousMode=2`、`CurrentMigration=20261203083000_P3MemberCouponOrderRef`、`SchedulerRunning=true`）；第二实例退出码 `2`（`BlockedBySingleInstance=true`）。
   - 同目录二次启动：退出码 `0`（`WasStoreProfileBootstrapped=false`、`AdminRoleCreated=false`、`AdminUserCreated=false`），幂等通过。

---

## 三、功能模块迁移状态矩阵（R1 7.2）

> 依据 `docs/ARCHITECTURE.md`、`docs/MIGRATION_CONTRACT.md`、`docs/CURRENT_PLAN.md`、`docs/HANDOFF.md`、`docs/P23_INVENTORY_MAPPING.md`、`docs/P24_MEMBER_PROFILE_MAPPING.md`、`docs/P3_POS_CHECKOUT_MAPPING.md` 及当前工程结构盘点。不使用无依据的百分比，未人工验收模块均如实标示。

| 功能模块 | 原版功能 | 原生 UI | 原生后端 | 数据持久化 | 自动化测试 | 人工验收 | 模块依赖 | 复用建议 | 证据来源 |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| **登录认证与账号权限** | 登录、改密/重置、员工账号 CRUD、角色与动态菜单权限 | 已有（`LoginWindow`、`ChangePasswordWindow`、`UserManagementWindow`、`RoleManagementWindow`） | 已有（`AuthenticationService`、`UserManagementService`、`RoleManagementService`、`CurrentUserSession`、`PermissionCatalog`） | 已有（`20261130110000_P21IdentityAndStoreConfig`） | 有（P2.1 Domain/Integration/Desktop 用例全绿） | 已通过（P2.1 人工验收通过，2026-11-30） | 密码哈希、会话、SQLite 底座 | **后端直接复用；UI 按 R3 统一风格微调** | `HANDOFF.md` P2.1 快照、`P21IdentityAndConfigTests.cs` |
| **门店与系统基础配置** | 门店基础信息、小票打印配置、品牌策略配置、经营策略、客显配置四项；另有通用字典/省市区/操作日志 | 已有门店/打印/品牌/策略/客显配置页（`StoreConfigWindow`）；通用字典/省市区/操作日志未建 UI | 已有 `StoreConfigService`、`CustomerDisplayConfigService`；通用字典/操作日志未迁移 | 已有 `store_profile`、`print_config`、`brand_config`、`business_strategy`、`customer_display_config` | 有（P2.1/P3 配置读写测试） | 门店基础配置 P2.1 已通过；客显配置待 P3 验收 | 权限校验、SQLite 底座 | **已有配置服务直接复用；通用字典/日志按需补齐** | `HANDOFF.md` P2.1/基础功能核对、`P3PosCheckoutTests.cs` |
| **商品资料与品牌价格矩阵** | 品牌档案、分类树、商品档案、组合套餐、会员等级字典、品牌开放等级驱动的价格矩阵（含绿叶价+券联动）、媒体存储 | 已有（`GoodsManagementWindow` 及品牌/分类/商品/套餐/等级编辑器） | 已有（`GoodsManagementService`、`Product*`、`MemberLevel`、`SkuLevelPrice`） | 已有（`20261201000917_P22GoodsCatalog`、`20261201004809_P22BrandPriceMatrix`） | 有（P2.2 领域/集成/UI 权限测试全绿） | 用户已授权通过进入后续切片（2026-12-01） | 权限、本地 `assets/` 目录 | **后端直接复用；UI 按 R3 布局/体验标准复核** | `HANDOFF.md` P2.2 返工快照、`P22GoodsCatalogTests.cs` |
| **库存、盘点、流水与周转分析** | 入库（WMA）、盘点、报损、手工改库存（写 `MANUAL` 流水）、库存流水查询、进销存财报、周转预警及 30 天快照、xlsx 导出 | 已有（`InventoryManagementWindow` 7 页、`SmartGoodsSelector`、`StockLogDetailWindow`） | 已有（`InventoryManagementService`、`InventoryDoc`、`StockLog`、`TurnoverWarningSnapshot`） | 已有（`20261201014327_P23InventoryStock`、`20261201014839_P23TurnoverSnapshot`） | 有（P2.3 领域/集成/UI 测试全绿） | 已通过（P2.3 人工验收通过，2026-12-01） | 商品域、SQLite 写协调 | **后端直接复用；UI 按统一工作台整合** | `HANDOFF.md` P2.3 快照、`P23_INVENTORY_MAPPING.md`、`P23InventoryTests.cs` |
| **会员档案与重复会员合并** | 会员 CRUD、删除守卫、品牌等级矩阵、模板/导入/导出、沉睡会员、排行/Top20、原始流水、会员合并预览与幂等执行 | 已有（`MemberManagementWindow` 4 页、`MemberEditorWindow`、`MemberProfileWindow`、`MemberXlsx`） | 已有（`MemberManagementService`、`MemberProfile`、`MemberBrandLevel`、`MemberLog`、`MemberMerge`） | 已有（`20261201111500_P24MemberProfile` 及 7 张最小兼容表） | 有（P2.4 领域/集成/UI 测试全绿） | 已通过（P2 收口确认，2026-12-02） | 商品/品牌/等级字典、订单只读表 | **后端直接复用；UI 按统一工作台整合** | `HANDOFF.md` P2.4 快照、`P24_MEMBER_PROFILE_MAPPING.md`、`P24MemberProfileTests.cs` |
| **普通收银台、订单管理与退款** | 扫码加购、购物车、统一计价、组合支付找零（D-01）、D-02 满减边界、结算幂等、整单/部分退（D-03 + 退款原因）、挂单、小票/钱箱、客显三态 | 已有（`PosCheckoutWindow` 按旧版布局重构、`CheckoutDialog`、`OrderManagementWindow`、退款/挂单/选会员弹窗、`CustomerDisplayWindow`） | 已有（`PosCalculationEngine`、`PaymentNormalizer`、`PosCashierService`、`OrderRefundService`、`OrderQueryService`，已 1:1 补齐套餐扣回库/库存单据/会员资产回补） | 已有（`20261202002759_P3PosCheckout`、`20261202010113_CustomerDisplayConfig`、`20261203083000_P3MemberCouponOrderRef`） | 有（P3 Domain/Desktop/Integration 全部通过，总计 167/167） | **未完成**（验收期间刚修复在售过滤与数量编辑崩溃，待按新流程复验） | 商品/库存/会员档案、客显、打印 | **后端核心引擎与服务适配复用；UI 需经人工验收 A/B 最终定型** | `P3_POS_CHECKOUT_MAPPING.md`、`P3_ACCEPTANCE_CHECKLIST.md`、`P3PosCheckoutTests.cs` |
| **会员资产与复杂权益（原 P4）** | 会员储值充值与红冲（修 D-05）、满减券规则管理、`QUANTITY` / `AMOUNT` / `TARGET` 权益购买/提货/延迟提货/补差/退款/取消审计、聚合资产历史 | 无（仅收银台顶部导航占位按钮） | 未实现（仅保留 `PosCalculationEngine` 券槽位与 P2.4 最小兼容实体） | 仅有 P2.4 最小兼容表（`member_coupon`、`recharge_order`、`member_quantity_right`、`member_amount_right`、`member_target_plan`），尚无完整权益账本与流水表 | 无 | 无 | 统一计价引擎、会员档案、库存指挥 | **按新路线 UI 优先新建，接入共享计价与库存事务** | `CURRENT_PLAN.md`、`MIGRATION_CONTRACT.md` |
| **财务看板、交接班与报表（原 P5）** | 首页日报/看板、财务瀑布流、交接班统计、毛利与风险分析、`oms_daily_summary` 刷新 | 无（仅收银台顶部导航占位按钮） | 未实现 | 未建 `oms_daily_summary` 等报表表 | 无 | 无 | 订单、支付流水、退款、充值与权益单据 | **按新路线 UI 优先新建** | `CURRENT_PLAN.md`、`ARCHITECTURE.md` |
| **云端只读同步 Outbox（原 P5/P7）** | 本地 Outbox 队列、Bootstrap 回填、HTTPS + HMAC-SHA256 发布到 `omnia-cloud`（Worker/D1/Web/Telegram 保持兼容） | 无 | 未实现 | 未建 `cloud_member_sync_*` 表 | 无 | 无 | 会员档案/资产变更点、后台调度器 | **按新路线新建并保持 `omnia-cloud` 100% 协议兼容** | `ARCHITECTURE.md`、`MIGRATION_CONTRACT.md`、D-010/D-012 |
| **备份恢复与历史数据迁移（原 P5/P6）** | 新版热备与抗中断恢复界面、旧版 `MoneyPOS` 备份直解析导入（方案 A）、全库对账与切换 | 仅主窗口基础热备按钮，无完整备份/恢复/导入管理界面 | 热备与恢复底层服务已有（`BackupService`、`BackupOperationService`）；旧版导入器仅在冻结的 `poc/PoC2.BackupCompat` 验证过，尚未产品化入正式工程 | 新版备份清单 v1 + SHA-256 已有 | 热备/恢复有 4 项集成测试通过；`Category=RealBackup` 专项尚未建入正式测试 | P1/P2.1 基础热备已验；恢复与历史迁移未验 | SQLite 写协调、`assets/` 隔离目录 | **底层 `BackupService` 直接复用；PoC-2 解析器产品化复用；UI 新建** | `BackupService.cs`、`BackupAndRestoreTests.cs`、`poc/PoC2.BackupCompat` |

---

## 四、公共技术资产盘点清单（R1 7.3）

| 公共技术资产 | 现有状态 | 证据路径 | 初步复用建议 |
| --- | --- | --- | --- |
| **1. WPF 应用框架与公共控件** | 已有独立 WPF 桌面工程、`App.xaml` 全局样式与按钮资源、`CommunityToolkit.Mvvm` 8.4.2、各业务窗口与弹窗；目前窗口以 code-behind + 手工构造注入为主，尚无统一主导航壳（Shell）框架 | `src/NexPOS.Desktop/App.xaml`、`MainWindow.xaml`、`DesktopCompositionRoot.cs` | **适配复用**：保留现有控件与样式资源，R2/R3 按 UI 优先路线逐步统一导航壳与 View/ViewModel 组织 |
| **2. .NET 项目结构** | 4 核心工程（`Domain` / `Application` / `Infrastructure` / `Desktop`）+ 3 测试工程，依赖方向由 `LayerBoundaryTests` 自动守卫；`.NET 10.0.404` 锁定 | `NexPOS.sln`、`global.json`、`tests/NexPOS.IntegrationTests/LayerBoundaryTests.cs` | **直接复用**（方案 B 核心底座） |
| **3. SQLite 数据访问与数据库初始化** | EF Core 10 + `IDbContextFactory<WanxiangDbContext>` + `IPersistenceSession` + `SqlitePragmaInterceptor`（WAL/`synchronous=FULL`/`busy_timeout=5000`/`foreign_keys=ON`）+ `SqliteWriteCoordinator` + `DatabaseInitializer`（迁移前自动热备 + PRAGMA 核验）+ 定点整数 `ValueConverter`（`scale=2,3`）+ 10 个 14 位时间戳迁移 | `src/NexPOS.Infrastructure/Persistence/`、`src/NexPOS.Application/Abstractions/IPersistenceSession.cs` | **直接复用**；后续新模块可按域拆分子会话接口，避免 `IPersistenceSession` 持续膨胀 |
| **4. 统一计价服务** | `PosCalculationEngine`（五步固定顺序、`HALF_UP`、`AwayFromZero`、D-02 边界、预留券槽位）与 `PaymentNormalizer`（D-01 找零原子分摊）已落地并有完整单测 | `src/NexPOS.Domain/Pos/PosCalculationEngine.cs`、`PaymentNormalizer.cs`、`tests/NexPOS.Domain.Tests/P3PosDomainTests.cs` | **直接复用**（严禁建第二套计价体系） |
| **5. 库存变动及事务机制** | 原子 CAS 扣/回库（`ExecuteUpdateAsync`）、入库 WMA、盘点/报损/手工改库存、套餐配额+子品联动、`XS-`/`TH` 单据与 `SALE`/`RETURN` 流水已打通 | `src/NexPOS.Application/Inventory/InventoryManagementService.cs`、`Pos/PosCashierService.cs`、`Pos/OrderRefundService.cs` | **直接复用**，后续权益提货/退货复用同一库存流水口径 |
| **6. 会员权益相关服务** | 会员档案 CRUD/导入导出/合并与 P3 会员余额/单品券/满减券扣减回补已实现；充值红冲与三类权益（`QUANTITY`/`AMOUNT`/`TARGET`）尚未实现 | `src/NexPOS.Application/Members/MemberManagementService.cs`、`src/NexPOS.Domain/Members/` | **已有档案与消费回补逻辑直接复用；三类权益与充值红冲按新路线增量新建** |
| **7. 备份与恢复** | `BackupService` 已实现在线 `SqliteConnection.BackupDatabase`（含 `busy_timeout` 与写锁重试）、`integrity_check`、ZIP 安全解压（防 Zip Slip/Bomb）、SHA-256 清单、`PreRestore` 回退点与 `restore-state.json` 中断恢复；PoC-2 SQL 状态机解析器位于 `poc/` | `src/NexPOS.Infrastructure/Backup/BackupService.cs`、`tests/NexPOS.IntegrationTests/BackupAndRestoreTests.cs`、`poc/PoC2.BackupCompat/` | **直接复用**底层引擎，R4 补齐管理 UI 与旧版导入器产品化 |
| **8. 扫码枪、小票打印及副屏** | `ScannerInputCoordinator`（50ms 防抖 + 空缓冲回车）、`ReceiptBuilder` + `WindowsRawPrinterService`（`winspool.Drv` RAW ESC/POS + `1B 70 00 3C FF` 开钱箱）+ `ReceiptPrintCoordinator`（降级不阻断结算）、`PosDisplayState` + `CustomerDisplayWindow`（三态 + 3s 回待机）均已实现软件路径；真机未联调 | `src/NexPOS.Desktop/Pos/`、`CustomerDisplayWindow.xaml`、`tests/NexPOS.Desktop.Tests/P3ReceiptBuilderTests.cs` | **直接复用**，R4 安排实机外设矩阵验收 |
| **9. 云端只读同步** | 正式工程中尚未实现 Outbox 表与 HTTPS/HMAC 发布客户端；旧版实现与 `omnia-cloud` 协议在 `money-pos` 中只读可查 | `docs/ARCHITECTURE.md` 第 3 节、`docs/MIGRATION_CONTRACT.md` | **待新建**（R3/R4 对应模块实现，保持 `omnia-cloud` 协议兼容） |
| **10. 应用生命周期管理** | `SingleInstanceGuard`（系统级 `Mutex`）、`BackgroundSchedulerService`（`PeriodicTimer` + 安全退出释放）、`FileLoggerProvider`、`WanxiangStorageOptions` 数据隔离、`App.xaml.cs` 启动/登录切换/异常退出保护 | `src/NexPOS.Desktop/Shell/`、`Scheduling/`、`App.xaml.cs`、`src/NexPOS.Infrastructure/Logging/` | **直接复用** |
| **11. 构建、测试及发布配置** | `.github/workflows/ci.yml`（`windows-latest` Release 构建 + 排除 `RealBackup` 测试）、`global.json`（`.NET 10.0.404`）、`scripts/` PowerShell 7 环境脚本、`win-x64` 自包含发布已验证可用 | `.github/workflows/ci.yml`、`global.json`、`scripts/` | **直接复用** |

---

## 五、已知遗留问题与待核实事项

1. **本地目录更名（已收口）**：工作区已更名并迁至 `D:\20_Projects\nexpos\nexpos`，`scripts/` 环境脚本预期路径已同步更新。
2. **未跟踪残留文件（已收口）**：已删除 `src/NexPOS.Desktop/WanxiangPOS.Desktop_lzdp3jdo_wpftmp.csproj`，已保留 `.workbuddy-ai/` 并加入 `.gitignore`；R0/R1 基线（`dev@81d2797`、标签 `baseline/wanxiang-pos-pre-rename`、`feature/ui-first-migration@a671d23`）已正常推送至 `origin`。
3. **P3 尚未完成最终人工验收**：P3 刚修复“在售状态过滤错误”与“增减数量崩溃”并 1:1 补齐组合商品与退款资产口径，将在新路线下通过人工验收 A/B 最终确认。
4. **已知局部性能与接口膨胀项**：`PosCashierService.BuildTrialAsync` 每次防抖试算全表读取商品与等级价；`IPersistenceSession` 方法数量已较多（后续新模块可按域拆分，不急于全局重构）。
5. **迁移后修正候选清单**：`docs/POST_MIGRATION_FIX_CANDIDATES.md` 中已登记 FIX-001 ~ FIX-008（8 项旧版疑似缺陷，按 D-026 留待全部迁移完成后讨论）。
6. **实体外设与真实备份专项**：真机扫码枪/小票打印/钱箱/双屏及 `Category=RealBackup` 真实备份全库对账测试仍按约定留待 R4。
