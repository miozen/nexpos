# CURRENT_PLAN.md — 正式开发计划与迁移路线

> **[路线更新通知 · 2026-12-31 · S1–S5 业务一致性审查 + 真机 UAT 三轮体验打磨全部验收通过 · D-042 / D-043]**：已完成 NexPOS Windows 原生迁移 **S1（12 领域垂直审查）→ S2（4 链路横向交叉审查）→ S3（37 项缺陷归并）→ S4 / S4-R2（Batch-1 ~ Batch-6 及 9 项驳回补强整改）→ S5 / S5-R2（独立定向复核）** 全周期闭环，并完成**真机 UAT 三轮体验与细节打磨**（含跨 STA 线程 `SolidColorBrush.Freeze()` 崩溃修复、拼音首字母助记码与防抖搜索、前后台统一部分/整单退款弹窗与中文审计日志、交接班起止时段与上次交班记忆、前台扫码快速建档、密码显隐眼睛按钮、预置演示库库存流水闭环、会员画像「消费记录」页签、会员权益搜索框/长按步进与键盘直输、后台默认菜单顺序及 D-043 临时库预置验证规范）。**全部 3/3 P0 与 20/20 P1 缺陷 100% 清零闭环**，Release 构建 0 警告 0 错误，全量自动化测试 **215/215**（`Category!=RealBackup`）+ **1/1**（`Category=RealBackup` 宿主机真实备份）全部通过，用户真机 UAT 确认通过。
> **[路线更新通知 · 2026-12-29 · D-029 ~ D-039]**：本项目已由 Wanxiang POS 正式更名为 **NexPOS**，并切换至 **方案 B（UI 优先、按功能模块垂直迁移，R0~R5）**。唯一只读对照基线已按 **D-038** 锁定为 `D:\20_Projects\nexpos\money-pos`（万象收银 V1.0.14），禁用 `D:\20_Projects\money-pos`。**R0 ~ R3.10 全部功能模块**及 **R4.1（旧版真实备份兼容迁移工具方案 A、双 Tab 备份恢复、自定义备份目录与零误差对账）** 均已完成编码、204/204 常规测试、`Category=RealBackup` 真实 8.58MB V1.0.14 备份专项回归（41 表 42,235 行 + 10 项核心指标 100% 零误差）与人工验收，并提交推送 `origin/dev`。下方原 P0~P7 记录作为更名前历史阶段里程碑完整保留，不作删改。
> 状态取值：已完成 / 进行中 / 待确认 / 未开始 / 已取消。

---

## 一、总体阶段总览（P0.4 正式确认版）

| 阶段 | 任务 | 状态 | 核心结论 / 里程碑 |
| --- | --- | --- | --- |
| P0.1 | 第一轮项目初始化 | 已完成 | 环境脚本、目录隔离、SSH 443、规则文档 |
| P0.2 | 基线审查复核、环境收口与方案收敛 | 已完成 | `MIGRATION_REVIEW.md`、22 项环境检查全绿、缺陷复核 |
| P0.3 | 关键技术验证（PoC） | 已完成 | PoC-1(20/20)、PoC-2(4/4)、PoC-3(4/4 + 自包含冒烟)；实体外设真机验收延后至业务阶段、上线前必完 |
| P0.4 | 正式架构与迁移契约确认 | 已完成 | 锁定 `ARCHITECTURE.md`、`MIGRATION_CONTRACT.md`、正式开发路线；GitHub 默认分支已确认指向 `main` |
| **P1** | **基础工程建设** | **已完成** | 四核心工程+三测试工程与 CI 落地；Release 构建 0 警告 0 错误，30/30 测试通过；GitHub Actions `46342171319` Success；Self-contained 发布、人工验收及 P1 复核项全部通过 |
| P2 | 基础业务管理（纵向切片） | 已完成 | P2.1（人工验收通过）、P2.2（授权进入下一阶段）、P2.3（人工验收通过）、P2.4（会员档案完整迁移，快速定位三次修正后用户确认问题解决）；2026-12-02 用户确认 P2 收口并授权进入 P3 |
| **P2.1** | **登录认证、员工账号、角色权限及门店配置** | **已完成** | WPF 登录/首登改密、员工账号、角色权限、门店基础/打印/品牌/策略配置、Application 层权限校验、P1 库升级保留、45/45 本地测试通过；人工验收通过 |
| **P2.2** | **商品资料域（品牌/分类/商品/套餐/价格矩阵）** | **已完成（用户授权进入下一阶段）** | 品牌档案、分类树、商品档案、组合套餐，**完全对齐旧版**的品牌价格矩阵（品牌开放等级动态生成、绿叶模式价券联动、切换品牌确认）与会员等级字典维护页；`goods.view/edit` 权限；增量迁移 `20261201000917_P22GoodsCatalog` + `20261201004809_P22BrandPriceMatrix`；媒体资源隔离到独立数据目录 assets；62/62 本地测试通过；CI `46550383131` 成功 |
| **P2.3** | **库存 / 盘点 / 流水 / 分析 / 周转切片** | **已完成（人工验收通过）** | D-022/D-024/D-025：后端业务功能 1:1 复刻，UI 已收口为当前 WPF 统一风格；`docs/P23_INVENTORY_MAPPING.md` 全部确认；入库/盘点/报损/流水、进销存财报、周转预警 7 页独立菜单；增量迁移 `20261201014327_P23InventoryStock` + `20261201014839_P23TurnoverSnapshot`；手工改库存写 `MANUAL` 流水为唯一获许可变更；90/90 测试通过；CI `46558456940`、D-025 修正 `46561301722`、UI 风格收口 `46563501461` 均 Success |
| **P2.4** | **会员档案** | **已完成（用户确认 P2 收口）** | D-026 确认“迁移优先、完整迁移、修正另立清单”；完整迁移档案 CRUD/删除守卫/品牌等级/模板导入导出/沉睡排行/Top20/原始流水/合并幂等；增量迁移 `20261201111500_P24MemberProfile`；WPF 会员档案 4 页 + 编辑/画像弹窗；110/110 测试通过，Release 构建、自包含发布、首启/单实例/二次启动幂等验证通过；CI `46569912454` / `46570337858` success；快速定位按 D-022 逐行核对旧版后三次修正（返回全部候选 → 输入即搜/键盘导航 → 不占布局的输入框浮层），用户确认搜索问题解决；CI `46606013941` 曾因备份测试瞬时 `SQLITE_BUSY` 失败，已在 `BackupService` 加 `busy_timeout` 与有限重试，本地 CI 同命令连续两次 110/110 通过；疑似缺陷登记 `POST_MIGRATION_FIX_CANDIDATES.md` |
| **P3** | **普通收银交易闭环（纵向切片）** | **编码完成，测试全绿，待人工验收** | 购物车、统一计价（预留 P4 接入）、支付找零、结算、退款、小票、挂单及副屏；D-027 九项裁决全部落地（退款原因新增字段、延迟提货移 P4、真机联调不启动）；D-028 收银台布局重构完成（顶部导航 + 全宽购物车 + 底部三区控制台，无独立试算按钮）；已按旧版 1:1 补齐组合商品扣库/回库、`inventory_doc`/`stock_log` 销售退款流水及会员资产/券/日志与部分退整单退回补口径；167 项自动化测试通过（Domain 72 / Desktop 47 / Integration 48） |
| **P4** | **会员资产及复杂权益（纵向切片）** | **未开始** | 会员券、整单券、储值/充值红冲、QUANTITY / AMOUNT / TARGET |
| **P5** | **外围业务完善（纵向切片）** | **未开始** | 财务看板/报表、系统设置、云同步 Outbox 发布端、新版热备与恢复 |
| **P6** | **历史数据迁移及完整验收** | **未开始** | 旧版备份兼容导入正式模块、全库数据对账、安装升级与全功能回归 |
| **P7** | **正式切换上线** | **未开始** | 停业终备、正式数据迁移、业务对账、营业切换与回退保障 |

---

## 二、P1 基础工程建设（具体任务与验收标准）

- **开发目标及范围**：建立 `WanxiangPOS` 正式解决方案与四核心工程及测试骨架，跑通启动、单实例、SQLite + EF Core 10 初始化与迁移、基础日志、配置与本地 CI 关卡，为 P2~P5 纵向切片提供稳定底座。
- **前置依赖**：P0.4 获用户审核通过并授权进入 P1。
- **继承旧版能力**：`global.json` .NET 10.0.404 基线、日志与数据目录隔离（`WANXIANG_DATA_ROOT`）、单店应用边界、核心定时与资源生命周期规范、`PosMath` 定点与 `AwayFromZero` 基础设施。
- **具体任务**：
  1. 创建正式解决方案 `WanxiangPOS.sln`（或 `.slnx`）及四核心工程：`WanxiangPOS.Domain`、`WanxiangPOS.Application`、`WanxiangPOS.Infrastructure`、`WanxiangPOS.Desktop`，以及 `WanxiangPOS.Domain.Tests`、`WanxiangPOS.IntegrationTests`、`WanxiangPOS.Desktop.Tests`；所有命名空间、程序集与输出目录统一 `WanxiangPOS` 命名。
  2. 落地 `Domain` 基础类型：`PosMath`（`RoundHalfUp` / 定点整数 `scale=2,3` 转换）、基础业务异常与通用枚举契约。
  3. 落地 `Infrastructure` 持久化底座：`WanxiangDbContext`、`IDbContextFactory`、使用标准 `dotnet ef` 生成的首个 14 位时间戳基础迁移（含单店系统/用户/门店配置最小基线表）、`SqlitePragmaInterceptor`（WAL/`busy_timeout`/FK）、`SqliteWriteCoordinator`、以及基于 `SqliteConnection.BackupDatabase` 的启动前/手动安全热备基础服务。
  4. 落地 `Desktop` 运行壳与基础设施：DI 组合根、系统级 `Mutex` 单实例控制、`PeriodicTimer` 后台调度骨架、WPF 主窗口基础壳 + `PosDisplayState` 与第二窗口调度骨架、结构化文件日志写入 `WANXIANG_DATA_ROOT\logs`。
  5. 落地 CI 与质量关卡：配置本地/GitHub Actions `dotnet build` + `dotnet test` 自动化测试关卡（显式用 Trait/Filter 隔离需本地真实备份的专项测试）；校验 Release `win-x64` Self-contained 发布可用。
- **可运行、可测试、可人工验收成果 & 进入 P2 条件**：
  - 全部测试工程自动构建与单元测试/SQLite 集成测试 100% 通过；
  - `WanxiangPOS.Desktop` 可正常构建并以 Self-contained 模式在本地启动显示主窗体、写入运行日志与初始化 `wanxiang.db`；阻止双开（单实例生效）；
  - 通过以上验收并完成代码评审提交后进入 **P2**。

---

## 三、P2 ~ P7 纵向切片路线（保留合理粒度，进入前再细化）

> **防返工 UI 约定（D-028，2026-12-02 用户新增）**：UI 视觉风格按 WPF 统一即可，但**布局结构必须尽可能贴近旧版**（信息架构、区域划分、字段列、操作路径）；收银台按旧版“顶部导航 + 中部全宽购物车表 + 底部三区控制台”实现，无独立商品栏与试算按钮。每个前端切片对比清单须单列"界面布局映射"。
>
> **防返工架构约定**：P2 数据模型设计即移除 `tenant_id` 并按字段精度定义定点整数；P3 构建 `PosCalculationEngine`、`CheckoutOrchestrator`、`OrderRefundService` 时必须沿用旧版成熟边界与接口（会员价/券槽位、`MemberAssetFacade`、支付归一与退款状态守卫），确保 P4 接入零结构性推翻。

| 阶段 | 开发目标及范围 | 前置依赖 | 继承的旧版业务能力 | 可运行/可验收阶段成果 | 进入下一阶段条件 |
| --- | --- | --- | --- | --- | --- |
| **P2 基础业务管理** | 认证登录、角色菜单权限、门店信息、商品/品牌/分类/套餐、价格矩阵（含 `coupon_enabled`）、库存/盘点/流水与会员档案（纵向贯穿 UI→App→Domain→DB→Tests，并同步维护旧版映射规则） | P1 | `SysAuth/User/Role/Permission`、`GmsGoods/Brand/Category/Combo/Price/StockCommand`、`UmsMemberProfile`、`SysBrandConfig` | 可登录并按权限展示菜单；完成商品建档/调价/套餐配置/入库盘点及会员建档与查询；SQLite 集成测试与基础业务等价测试通过 | 基础资料 CRUD、权限边界、库存流水及对应旧表映射规则核对通过 |
| **P3 普通收银交易闭环** | 扫码与快捷键收银台、购物车、统一计价试算、支付归一化（修 D-01）、结算建单（`REQ` 日序列）、整单/部分退款（保留 D-03）、挂单、小票打印/钱箱及 WPF 客显副屏 | P2 | `PosCalculationEngine`、`CheckoutOrchestrator`、`OmsOrderRefundServiceImpl`、`RefundStateGuard`、50ms 扫码缓冲、Windows RAW ESC/POS、客显状态机 | 端到端“扫码加购→自动计价（无独立试算按钮）→组合支付/找零→结算→自动打小票开钱箱→副屏镜像→部分/整单退款”闭环可运行；计价/幂等/退款等价测试通过 | 收银与退款闭环稳定；**P4 权益/券接入接口就绪且无两套计价体系**；真机外设矩阵可在 P3 启动实机联调 |
| **P4 会员资产及复杂权益** | 会员券、整单满减券（修 D-02/D-04）、储值充值与红冲（修 D-05）、会员合并及 `QUANTITY` / `AMOUNT` / `TARGET` 购买、提货、补差、退款、取消审计 | P3 | `MemberBrandBenefitLedgerService`、`DeferredQuantityPickupService`、`MemberAmountBenefitService`、`AutomaticTargetContributionService`、`UmsMemberRechargeService`、`MemberMergeCommandService` | 收银台支持会员绑定、双轨价券核销、满减与余额支付；独立权益工作区支持三类权益全生命周期与台账查询；三类权益与 D-01/02/04/05 等价测试全绿 | 全部核心交易与复杂权益测试通过，账本与库存/资金对账零偏差 |
| **P5 外围业务完善** | 财务看板、瀑布流、交接班、毛利/风险/周转分析、系统策略设置、新版格式热备与恢复、`CloudSync` Outbox 发布端（保持与 `omnia-cloud` Worker/D1/Web/Telegram 协议兼容） | P3、P4 | `Finance*Service`、`HomeDailySummary*`、`GmsTurnover*`、`SysPrintConfig/Strategy`、`SysBackup`（原生热备化）、`MemberCloudSync*` | 财务报表与历史口径对齐；新版 `WanxiangPOS_Backup_*.zip` 热备/SHA-256 恢复演练通过；Outbox 签名测试与本地配置可用 | 外围业务无缺失；财务汇总与交易账目一致；云同步协议联调准备就绪 |
| **P6 历史数据迁移及完整验收** | 正式旧版备份兼容导入模块（方案 A 状态机直解析 `V1.0.3`~`V1.0.29`）、隔离对账报告、安全切换与回退演练、安装包打包与全功能回归（含真机设备完整验收） | P2~P5 | `MIGRATION_CONTRACT.md` 全部表映射、单租户归属校验、精度转换与 `assets/` 迁移规则 | 真实旧版备份导入新版后逐表行数与金额汇总误差为 `0`，孤儿/租户检查通过，切换与 `PreRestore` 回退演练成功；实体双屏/扫码/打印/钱箱真机签字通过 | 全功能回归 0 阻塞缺陷；真实备份迁移与真机外设 100% 验收签字 |
| **P7 正式切换上线** | 门店停业终备、正式数据导入与对账签字、云同步校验、正式营业切换与应急回退保障 | P6 | 完整生产切换与回退SOP | 新版 `WanxiangPOS` 替换旧版投入门店日常营业；云端会员查询与本地账目正常 | 上线观察期账实相符、稳定运行 |

---

## 当前焦点

2026-12-02：P2 已完成并收口。P3 普通收银交易闭环的旧版只读核查与对比清单已完成并获用户逐项裁决（D-027，9 项）——购物车/挂单持久化确认技术适配、订单状态机完整枚举与大小写不一致保留、D-02 按 P3 落地、支付方式全集全量纳入、退款原因字段新增（获许可的产品变更）、客显按旧版完整复制纳入 P3、订单日志与库存/资金流水纳入 P3、延迟提货纳入 P4（P3 仅留接入边界）、真机联调不启动。清单见 `docs/P3_POS_CHECKOUT_MAPPING.md`，已写入 `MIGRATION_CONTRACT.md` 9.9。**P3 编码阶段完成，167 项自动化测试全绿，待人工验收**：
- Domain：`PosCalculationEngine`（五步固定顺序 + D-02）、`PaymentNormalizer`（D-01 找零原子分摊）、支付方式全集、订单状态机（完整枚举 + 大小写不一致保留）、退款原因字段、客显配置四项、`MemberCoupon` 补齐 `OrderNo`/`UseTime`。
- Application：`PosCashierService`（试算/结算/`request_no` 幂等回放、套餐子品扣库、`XS-` 出库单据与 `SALE` 流水、会员消费/单品券/满减券/余额扣减与 `MemberLog`）、`OrderRefundService`（`POS_REFUND_REPEAT` 防重 + D-03 升级整单退保留金额、套餐子品回库、`TH` 入库单据与 `RETURN` 流水、整单退与部分退按旧版区分资产/券回补）、`OrderQueryService`（含 `BuildReceiptAsync` 票面汇总）、`CustomerDisplayConfigService`。
- Infrastructure：P3 增量迁移 `20261202002759_P3PosCheckout` + 客显配置迁移 `20261202010113_CustomerDisplayConfig` + 满减券订单引用迁移 `20261203083000_P3MemberCouponOrderRef`；支付/日志/幂等/日序列/会员流水/客显配置表。
- Desktop：收银台（扫码 50ms 防抖）、组合支付找零、挂单本地持久化（`suspended-carts.json`）、订单管理与退款、客显三态 + 3 秒回待机、小票打印/钱箱（旧版 ESC/POS 开箱指令 `1B 70 00 3C FF`，结算后打印/重打不开箱/手动开箱三入口）、客显配置管理界面。
- 人工验收清单见 `docs/P3_ACCEPTANCE_CHECKLIST.md`；真机外设（小票/钱箱/扫码枪/副屏）按 D-027 #9 延后至上线前。另按 D-026：P1 是工程底座而非旧版基础业务复刻切片，通用字典/省市区/系统操作日志/云同步发布端等留待 P3/P5 对照迁移，详见 `HANDOFF.md`。

## 变更规则

- 调整阶段顺序或架构边界前，先在 `docs/DECISIONS.md` 记录原因。
- 每个阶段完成后更新本表状态与 `docs/HANDOFF.md`。
