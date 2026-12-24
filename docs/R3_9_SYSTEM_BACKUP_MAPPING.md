# R3.9 迁移对比清单 — 系统管理、备份与恢复

> **适用范围**：R3.9（系统管理、备份与恢复）全量 6 个后台工作区模块（权限目录、字典管理、客显配置、小票打印配置、经营策略与门店配置、数据备份与恢复）。
> **只读核查来源**：`D:\20_Projects\money-pos\money-pos-web\src\views\system\{permission,dict,customerDisplay,print,strategy,backup}\index.vue` 与现有 `NexPOS.Application.System` / `NexPOS.Infrastructure.Backup`。
> **前置规则**：用户管理（`sys-user`）与角色权限（`sys-role`）已在 R3.1 验收通过；租户管理按 D-001 单店去租户不迁移；云端只读同步（`sys-cloud`）归属 R3.10，不在本轮范围。本清单获用户确认前不开始 R3.9 编码。

---

## 一、后端业务与前端页面逐项 1:1 对比清单

| # | 模块（菜单路由） | 旧版功能（Money-POS） | 新版实现（NexPOS R3.9） | 差异与依据 |
|---|---|---|---|---|
| 1 | **权限目录** (`sys-permission`) | `views/system/permission/index.vue`：树形展示/增删改菜单与权限码。 | **只读权限目录页** (`PermissionCatalogPage`)：按模块分组展示 `PermissionCatalog` 全部单店白名单权限码、中文名称及当前各角色已授予情况（支持搜索筛选）。 | 单店静态白名单架构（P2.1 已确认，`PermissionCatalog` 为代码级安全白名单，禁止运行期动态新增无效权限码破坏权限校验）。 |
| 2 | **字典管理** (`sys-dict`) | `views/system/dict/index.vue`：左栏字典列表 + 右栏字典详情 CRUD（含 `memberType` 等业务字典与系统枚举）。 | **双栏字典管理页** (`DictManagementPage`)：左栏字典分类（首项为 **「品牌会员等级 (`member_level`)」**，其余为系统业务字典如订单状态、支付渠道、资产流水类型、库存单据类型）；右栏为字典项列表——选中「品牌会员等级」时**直接与 `GoodsManagementService` 会员等级表双向联动**，支持新增/编辑/启停/删除（含品牌引用与价格矩阵删除守卫），完全落实 R3.2/D-033 约定；系统内建枚举字典项以只读方式展示中文映射，防止误删破坏状态机。 | 落实 D-033 约定：会员等级字典归位系统字典管理并与品牌定价策略实时联动；系统内建枚举由强类型常量维护以保障 1:1 口径稳定。 |
| 3 | **客显配置** (`sys-customer-display`) | `views/system/customerDisplay/index.vue`：启停开关、轮播间隔、欢迎标语、待机海报库/轮播排期、收款码配置 + 右侧副屏实时镜像预览。 | **内嵌客显配置页** (`CustomerDisplayConfigPage`)：复用现有 `CustomerDisplayConfigService`（`customer_display_config` 表：`WelcomeText`、`PromoThreshold`、`PromoTemplate`、`PaymentCodes`），支持左侧配置编辑 + 聚合收款码明细增删改（支持本地选择图片拷贝至隔离 `assets/` 目录），右侧提供 **待机 / 购物中 / 结算扫码 三态客显实时预览**，取代原弹窗入口。 | 保留已有 `customer_display_config` 表字段兼容（不破坏 P3 迁移）；真机双屏硬件联调按 D-027 #9 延后至 R4。 |
| 4 | **小票打印配置** (`sys-print`) | `views/system/print/index.vue`：自动打印开关、自动弹开钱箱开关、店名抬头、头部欢迎语、联系电话、门店地址、底部留言、订单号测试打印 + 右侧 **58mm 小票排版实时预览**。 | **内嵌小票打印配置页** (`PrintConfigPage`)：1:1 复刻左侧表单 + 右侧 **58mm 小票实时预览**；复用 `StoreConfigService.UpdatePrintConfigAsync`（`print_config` 表），并接入 `ReceiptPrintCoordinator` 提供「按订单号测试打印」与「手动测试开钱箱」按钮（无默认打印机时安全降级提示）。 | 1:1 完整复刻旧版字段与 58mm 实时预览；纯原生 WPF 排版，无外部依赖。 |
| 5 | **经营策略与门店配置** (`sys-strategy`) | `views/system/strategy/index.vue`：客流分析单量/产出阈值、周转预警提前期/备货天数/滞销天数、周/月潮汐采样天数（共 7 项算法参数）；另单店替代原租户页需要维护门店基础档案。 | **内嵌经营策略与门店配置页** (`StrategyAndStorePage`)：分组卡片整合（1）**门店基础档案**（店名、门店编码只读、备用金、默认低库存阈值、联系电话、地址、备注）；（2）**系统运行策略**（低库存预警开关、每日自动热备时刻、快照刷新间隔）；（3）**决策看板核心算法参数（1:1 补齐旧版 7 项）**：客流闲时单量阈值（默认 1.0 笔）、客流闲时产出阈值（默认 50.0 元）、进货提前期（默认 3 天）、期望备货天数（默认 14 天）、死库存判定天数（默认 60 天）、周潮汐采样天数（默认 180 天）、月潮汐采样天数（默认 365 天）。 | **需确认项 #1**：是否新增一次轻量级增量迁移，将这 7 项决策算法参数持久化到 `business_strategy` 表，并让 R3.8 客流/潮汐与 R3.4 周转预警读取生效？ |
| 6 | **数据备份与恢复** (`sys-backup`) | `views/system/backup/index.vue`：一键全量热备下载 ZIP + 灾难覆盖还原（上传 ZIP）+ 底层执行日志控制台。 | **内嵌数据灾备中心页** (`BackupRestorePage`)：复用已通过测试的 `BackupService`（保留 `WanxiangPOS` 备份格式标识、SQLite 在线热备 `BackupDatabase` + `integrity_check` + `manifest.json` SHA-256 + 防 Zip Slip/Zip Bomb）：<br>• **一键创建热备**：后台异步执行，实时输出步骤日志至底部控制台，支持「导出副本到指定目录 / U 盘」；<br>• **本地备份归档列表**：列出 `backups/` 目录下所有 `.zip` 包（文件名、类型、大小、时间），支持「校验完整性」「另存导出」「打开备份目录」；<br>• **灾难恢复**：选择任意 `.zip` 包 → 先执行 SHA-256 完整性校验 → 弹出高危双重确认框（提示将自动先生成 `PreRestore` 回退点，且中断可自动回滚）→ 执行安全恢复并提示重启生效。 | **需确认项 #2**：恢复操作需高危权限管控，建议在 `PermissionCatalog` 新增 `system.backup.restore`（或复用 `system.backup.create` 并在恢复前二次确认），且恢复完成后自动提示重启 NexPOS 释放数据库连接池。 |

---

## 二、待用户确认事项（2 项）

1. **经营策略 7 项算法参数落库与联动**：是否同意新增轻量增量迁移（在 `business_strategy` 表追加 7 个带默认值的列，向后兼容现有库），并让 R3.8 客流/潮汐分析读取生效？
   - **推荐方案 A（推荐）**：新增增量迁移落库并联动 R3.8 客流/潮汐判定阈值，实现真正 1:1 闭环。
   - **备选方案 B**：仅先迁移现有 `StoreProfile` / `PrintConfig` / 4 项 `BusinessStrategy` 字段，7 项算法参数延后。
2. **灾难恢复权限口径**：
   - **推荐方案 A（推荐）**：复用 `system.backup.create`（并在界面以「高危操作二次确认 + 强制 PreRestore 自动回退点 + 恢复后重启提示」保障安全），避免升级旧库时角色漏配新权限码。
   - **备选方案 B**：在 `PermissionCatalog` 单独拆分 `system.backup.restore` 权限码（仅内置 `ADMIN` 自动拥有）。

---

## 三、界面布局与术语约定

- 严格遵循 D-033 / D-034 全局 UI 契约与专业零售术语（如「数据备份与恢复」「客流闲时判定阈值」「滞销商品判定天数」，替代旧版「核武级还原」「办事罗盘」「僵尸货」等口语化文案）。
- 所有 6 个页面均嵌入 `AdminWorkbenchWindow` 中央单一工作区，替换掉现有的 `UnmigratedModulePage` 占位页。
