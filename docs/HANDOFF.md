# HANDOFF.md — 交接状态快照

> 简明快照，不复制完整汇报。最新迁移决策与路线见 `docs/NexPOS-MIGRATION-DECISIONS.md`，R0/R1 资产盘点见 `docs/R0_R1_REPORT.md`，架构与迁移契约见 `docs/ARCHITECTURE.md` / `docs/MIGRATION_CONTRACT.md`。

**快照时间**：2027-01-02（完成真机 UAT 全量打磨与人工验收通过：副屏三态轮播/任务栏隐藏/深蓝黑 60:40 单行紧凑卡片/多收款码防裁切及主副屏与后台状态机购物车自动滚动+实时同步滚动、收款二维码即时刷新、客显配置异步预解码防卡顿与跑马灯防重置、旧版导入北京时间转 UTC 修复、登录与前后台默认全屏、58mm 小票 5 列样本排版/抬头留白/件数抹零左对齐/方案 A 高价防粘连/显式底部留言/后台可配走纸行数 `feed_lines` 增量迁移 `20270102123000_PrintConfigFeedLines`、默认店铺门店名「绿叶超市蒙山店」、全后台未保存取消弹窗死循环根治、商品 Excel 模板/导出/导入补齐「库存」列及变动写 `MANUAL` 流水、收银台搜索候选列表跨机固定左对齐与双行防遮挡、会员充值 Tab 顺序优化与前台会话作用域修复、`RC`/`MI` 单号统一 `ComposeOrderNo`、会员资产流水中文映射统一，以及确立 **D-048 本地自包含先验后推规范**；Release 0 警告 0 错误、237/237 全绿）
**当前阶段**：`READY_FOR_FIELD_PERIPHERAL_AND_RELEASE` — 全栈功能、核心资金生命线审计、三大架构拆分批次与品牌统一命名均已收口；下一步聚焦**实机外设联调**、**真网云同步/云备份冒烟**及 **`dev → main` 合并发布**
**当前分支与提交**：
- 分支：`dev`（以 `git log -1 --format=%H` 为准，已推送 `origin/dev`，`main` 仍保持基线待最终验收后合并）。
**权威旧版只读参考仓（D-038 强制锁定）**：
- **唯一只读对照基线**：万象收银 V1.0.14 完整源码（本机路径 `D:\20_Projects\nexpos\money-pos`，接力电脑如未同步可仅在需要 1:1 核查旧版时只读拷入同级目录，**严格只读**）。
- **严禁再将旧路径 `D:\20_Projects\money-pos` 或 `D:\20_Projects\wanxiang-pos\money-pos` 作为 1:1 迁移对照参考**（D-038）。
**代码与测试基线**：
- Release 编译：**0 警告 0 错误**（`dotnet build NexPOS.sln -c Release`）；
- 全量常规测试：**237 / 237 通过**（`Domain.Tests` 72、`IntegrationTests` 100 含 `S4RemediationRegressionTests`、`StabilityAuditRegressionTests` 与 `LifelineAuditRegressionTests`、`Desktop.Tests` 65，`--filter "Category!=RealBackup"`）；
- 宿主机真实备份迁移测试：**1 / 1 通过**（`--filter "Category=RealBackup"`，依赖本机或外部旧版 8.58MB V1.0.14 备份样本）；
- 全局决策已更新至 **D-048**（[DECISIONS.md](DECISIONS.md)，含本地自包含先验后推规范与标准人工验收命令 `& "D:\30_Data\NexPOS-Build\publish-win-x64\NexPOS.exe" --data-dir "D:\30_Data\NexPOS-Build\uat-manual" --seed-uat`）；业务一致性审查台账已闭环归档至 [CONSISTENCY_DEFECT_LEDGER.md](CONSISTENCY_DEFECT_LEDGER.md)（3/3 P0 与 20/20 P1 100% 清零）。

### 接力电脑环境清单（跨机无缝接力必看）

1. **操作系统**：Windows 10 / Windows 11（64 位 `win-x64`，因包含 WPF `net10.0-windows`、Win32 RAW ESC/POS 打印与多屏客显 API，必须在 Windows 上构建与运行）。
2. **必需工具链**：
   - **.NET 10 SDK**：`global.json` 要求 `>= 10.0.404`（`rollForward: latestPatch`，当前验证版本 `10.0.405`；安装后执行 `dotnet --version` 核验）；
   - **Git for Windows**：2.40+（当前 `2.56.1`）；
   - **SSH 密钥与 GitHub 443 端口**：仓库远程地址为 `ssh://git@ssh.github.com/miozen/nexpos.git`（SSH over 443，禁止改为 HTTPS；确保 `~/.ssh/config` 已配置 `Host ssh.github.com` 指向 `Port 443` 且私钥已就绪，可通过 `ssh -T -p 443 git@ssh.github.com` 验通）。
3. **目录隔离规范（强制）**：
   - 源码仓：`git clone ssh://git@ssh.github.com/miozen/nexpos.git` 后切至 `dev` 分支（`git checkout dev`）；
   - 数据/测试/发布目录**严禁放在源码仓库内**（推荐沿用外部目录如 `D:\30_Data\WanxiangPOS-Dev\test\`）；
   - 可选只读参考仓：如需对照旧版源码或运行 `Category=RealBackup` 真实备份测试，请以只读方式备齐 V1.0.14 源码/备份包，切勿修改。
4. **首启验证与 D-043 预置测试库标准流程**：
   - 还原与全量回归：
     - `dotnet restore NexPOS.sln`
     - `dotnet build NexPOS.sln -c Release`
     - `dotnet test NexPOS.sln -c Release --no-build --filter "Category!=RealBackup"`（预期 **221/221 通过**）
   - 发布并同步预置临时 UAT 数据库（D-043 规范，默认管理员 `admin` / `123`）：
     - `dotnet publish src\NexPOS.Desktop\NexPOS.Desktop.csproj -c Release -r win-x64 -o "<外部目录>\nexpos-publish"`
     - 同步执行 `NexPOS.exe --data-dir "<外部目录>\uat-verify-temp" --seed-uat --smoke-exit "<外部目录>\uat-verify-temp\seed-smoke.json"`（等待退出码 `0` 且 `wanxiang.db` 生成完成）
     - 启动验收：`& "<外部目录>\nexpos-publish\NexPOS.exe" --data-dir "<外部目录>\uat-verify-temp"`

### 本阶段已完成里程碑摘要（2026-12-29 ~ 2026-12-31）

- **R0 ~ R3.10 + R4.1 全功能垂直迁移**：全部收银、商品/套餐/价格矩阵、库存/盘点/周转、会员档案/储值/三类品牌权益（QUANTITY/AMOUNT/TARGET）、营销满减券、财务看板/交接班/经营收支、系统权限/字典/热备恢复、NexPos云同步及旧版 V1.0.14 备份兼容迁移工具（零误差对账）。
- **S1–S5 业务一致性全周期审查与整改**：12 领域垂直 + 4 链路交叉审查，37 项缺陷归并，P0/P1 100% 整改并经 S5/S5-R2 独立复核通过。
- **三轮真机 UAT 打磨 + 后台导航栏/字典 UI 收口**：跨 STA 画刷冻结修复、助记码/防抖搜索统一、前后台统一部分/整单退款弹窗与中文审计日志、交接班起止时段与上次交班记忆、扫码快速建档、密码显隐眼睛按钮、会员画像「消费记录」页签、权益工作区 `RepeatButton` 长按步进与键盘直输、后台默认菜单顺序（仪表盘→商品→库存→会员→营销→财务→决策→系统）、188px 扁平展开/64px 居中图标栏+浮层子菜单+完整 NexPOS 标识+底部返回收银台图标、字典管理中文优先与星云 UI 统一。
- **稳定性与防崩溃专项整改（Batch-A ~ Batch-D）**：`App.Resources` 样式封口、四层全局异常拦截、打印/开钱箱离线程化、关键按钮防重入、热恢复/旧版迁移严清侧车与原子回滚、云同步 `TOMBSTONE` 死循环与 N+1 修复、升级计划落库与绿叶双扣券修复、经营利润改名防崩、双屏混合 DPI 校准。

**下一步候选任务**：
1. **实机门店外设联调**：热敏小票打印机（含离线/缺纸容错）、钱箱弹开指令、USB 扫码枪（50ms 防抖）、双屏混合 DPI 客显副屏真机验收；
2. **NexPos云同步真网冒烟**：配置真实 Cloudflare Worker / D1 端点执行连接测试、增量同步与全量修复演练；
3. **正式停业切换演练与发布**：使用最新生产旧版备份执行迁移导入与零误差对账演练，确认无误后将 `dev` 合并至 `main` 并打包正式安装/绿色发布版。

---

> 以下为更名前（WanxiangPOS P1~P3）历史交接快照，完整保留供追溯：

**快照时间**：2026-12-03（P3 1:1 对齐补齐完成，167 项自动化测试全绿，待人工验收）
**当前任务**：P3 普通收银交易闭环 — 编码完成，等待人工验收
**下一候选任务**：P3 人工验收（清单 `docs/P3_ACCEPTANCE_CHECKLIST.md`）；真机外设联调按 D-027 #9 延后至上线前；之后进入 P4
**P2 收口**：2026-12-02 用户确认 P2 已完成并授权启动 P3；P2.4 快速定位搜索问题已确认解决
**P3 裁决**：`docs/P3_POS_CHECKOUT_MAPPING.md`（前后端两路只读核查完成）已获用户逐项裁决（D-027，9 项）并写入 `MIGRATION_CONTRACT.md` 9.9 与 `DECISIONS.md` D-027：购物车/挂单持久化确认技术适配；订单状态完整枚举+大小写不一致保留；D-02 按 P3 落地；支付方式全集全量纳入；退款原因新增字段（获许可的产品变更）；客显按旧版完整复制纳入 P3；订单日志与库存/资金流水纳入 P3；延迟提货纳入 P4（P3 仅留接入边界）；真机联调不启动。九项裁决已在 P3 编码中全部落实。
**P3 编码与验证**：Release 编译 0 警告 0 错误；全量测试 167/167 通过（Domain 72 / Desktop 47 / Integration 48，`Category!=RealBackup`）。最新迁移 `20261203083000_P3MemberCouponOrderRef`（含 P3 `20261202002759_P3PosCheckout` 与 `20261202010113_CustomerDisplayConfig`）。2026-12-03 已对照旧版 `money-pos` 补齐组合商品扣库/回库、`XS-`/`TH` 库存单据与 `SALE`/`RETURN` 流水、会员资产/单品券/满减券 `order_no` 核销还原/`MemberLog` 及部分退与整单退资产回补差异（并修正 `SalesOrderItem.Coupon` 按行小计落库）。代码尚未提交。
**D-028（用户 2026-12-02 新增规则，已落地）**：UI 风格按 WPF 统一，但**布局结构必须尽可能贴近旧版**；收银台已按旧版"顶部导航 + 全宽购物车 + 底部三区控制台"重构，取消独立试算按钮与空支付报错，新增会员候选弹窗、结算弹窗整单抹零、挂单会员快照。布局映射见 `P3_POS_CHECKOUT_MAPPING.md` 第 10 节，验收见 `P3_ACCEPTANCE_CHECKLIST.md` 第 10 节。

## 环境与仓库

- `Test-DevEnvironment.ps1`（pwsh 7.7.0）：通过 18 / 失败 0 / 警告 4 / 未验证 0 / 不适用 0，退出码 0；.NET SDK 10.0.404、Git 2.56.1、remote 为 SSH over 443，Git 身份 `miozen <halosvon@gmail.com>`
- 当前分支 `dev`；本轮接力前 HEAD 为 `613e145d7bb1a69d9181c419f2d4f4aaab2fdaa5`；本轮提交 SHA 以 `git log -1 --format=%H` 为准
- 上一工具未提交成果全部保留：正式解决方案、四核心工程、三测试工程、CI 与三份文档修改未经 reset/clean/stash 或覆盖
- 验证结束无遗留 `WanxiangPOS` / `dotnet` 进程；冒烟数据均位于仓库外 `D:\30_Data\WanxiangPOS-Dev\test\`，未进入 Git
- 旧版参考仓仍未修改；本轮未访问生产数据库或云服务

## P1 实测验收结果

- `dotnet build WanxiangPOS.sln -c Release`：成功，0 警告 / 0 错误
- `dotnet test WanxiangPOS.sln -c Release --no-build --filter "Category!=RealBackup"`：Domain 12 + Integration 10 + Desktop 8 = **30/30 通过**
- `dotnet publish ... -r win-x64 --self-contained true -o D:\30_Data\WanxiangPOS-Dev\test\p1-publish`：成功
- 发布程序冒烟（最终数据目录 `p1-smoke-final2`）：首次启动退出码 0、`WasStoreProfileBootstrapped=true`；第二实例退出码 2 且报告 `BlockedBySingleInstance=true`；同目录再次启动退出码 0 且 `WasStoreProfileBootstrapped=false`
- SQLite 实测：`store_profile` 1 行、迁移 `20261130101500_InitialCreate` 已应用、`journal_mode=wal`、`synchronous=2`、`integrity_check=ok`；日志含初始化完成与调度器安全停止记录

## P1 正式验收同步（2026-11-30 用户确认）

- 本地自动化测试 30/30 通过；GitHub Actions `46342171319` 状态 Success（分支 `dev`，提交 `728b5d0`，总时长 1m23s，1 条 Node 20 弃用非阻塞提示）
- Self-contained 发布及人工验收全部通过；P1 正式验收结论生效
- 顺带复核：4 项环境警告为 3 项 `WANXIANG_*` 已持久化但当前进程未继承 + 1 项可选 nvm/Node 非 WPF 依赖，均非阻塞；数据库热备 4 项集成测试、迁移失败保护、四工程引用边界与调度器同步释放安全性均已由 30 项测试覆盖并通过，未发现需修复的实际问题

## 本轮修复

- `BackgroundSchedulerService.StopAsync` 增加 `ConfigureAwait(false)` 并实现 `IDisposable`：修复 UI 线程同步等待调度器停止造成的退出死锁，以及 `ServiceProvider.Dispose()` 因仅实现 `IAsyncDisposable` 抛异常的问题
- 新增两项回归测试：`StopAsync` 不回投被阻塞的 UI 上下文；同步释放容器不抛异常

## 待办 / 风险门禁

- `Category=RealBackup` 真实备份专项测试尚未创建，按契约留待 P6；常规 CI 已预留过滤口径
- 实体双屏、扫码枪、打印机、钱箱真机验收继续延后至对应业务阶段，上线前必完
- P1 验收结论已同步；P2 进入授权已在 P2.1 用户指令中生效

---

## P2.1 实现与验证快照（2026-11-30）

- **业务闭环**：新增登录窗口、首登强制改密、主窗口权限菜单、员工账号管理、角色权限管理、门店基础/打印/品牌/经营策略配置、退出登录与重新登录。
- **安全实现**：PBKDF2-SHA256 密码哈希；旧版 BCrypt 哈希识别并强制重置；密码不明文落盘/写日志；权限码白名单；Application 层逐次权限校验，界面仅控制显示；内置 `admin` 与 `ADMIN` 角色不可删除/停用/改名，最后一个启用管理员不可停用。
- **持久化**：新增 `20261130110000_P21IdentityAndStoreConfig` 增量迁移，追加 `app_user`、`role`、`user_role`、`role_permission`、`print_config`、`brand_config`、`business_strategy` 及 `store_profile` 新字段；P1 库升级不覆盖门店档案。
- **迁移映射**：旧版用户/角色/权限/门店/打印/品牌/策略字段映射与业务等价性边界已写入 `docs/MIGRATION_CONTRACT.md` 第 7 节。
- **本地验证**：`dotnet build WanxiangPOS.sln -c Release` 0 警告 0 错误；`dotnet test ... --filter "Category!=RealBackup"` 共 **45/45 通过**（Domain 19、Integration 16、Desktop 10）。
- **自包含验证**：`win-x64 --self-contained true` 发布成功；`p21-smoke-1` 首次启动退出码 0，`AdminRoleCreated=true`、`AdminUserCreated=true`、当前迁移为 `20261130110000_P21IdentityAndStoreConfig`；第二实例退出码 2 且 `BlockedBySingleInstance=true`；保持运行的同目录启动退出码 0 且 `WasStoreProfileBootstrapped=false`、`AdminUserCreated=false`。
- **数据库核验**：`integrity_check=ok`；`app_user=1`、`role=1`、`user_role=1`、`print_config=1`、`business_strategy=1`；`admin` 密码哈希为 `$wx-pbkdf2$v1$100000...`，日志中未出现初始密码明文。
- **GitHub Actions**：运行 `46374874969`（分支 `dev`，提交 `fd4658c`）状态 Success，`build-and-test` 作业全部步骤通过，耗时约 1m15s；Restore、Release Build 与 `Category!=RealBackup` 自动化测试步骤均成功。

## P2.1 人工验收清单

1. 首次启动使用初始管理员 `admin` / `Admin@12345` 登录，系统必须强制进入改密界面；改为符合策略的密码后使用新密码重新登录并通过。
2. 使用错误密码、停用账号登录必须被拒绝；旧版 BCrypt 哈希账号在未重置前不得登录。
3. 管理员新增员工账号并分配角色；重复账号、非法账号、空密码与超长密码必须被拒绝；按 D-019 允许 1 到 128 位任意字符密码；新增账号首次登录必须改密。
4. 管理员停用普通员工后该账号无法登录；停用内置 `admin` 或最后一个启用管理员必须被拒绝。
5. 新增角色并仅授予“查看门店配置”；使用该角色账号登录后仅能看到门店配置菜单，直接触发员工管理、角色权限或热备操作必须被拒绝。
6. 修改角色权限后，使用对应用户退出并重新登录，菜单与业务操作权限必须一致。
7. 修改门店基础信息、小票打印配置、经营策略及品牌策略，重启程序后配置必须保留。
8. 在 P1 既有数据库目录上启动新版，门店名称、备用金与库存阈值必须保留，迁移版本升级到 `20261130110000_P21IdentityAndStoreConfig`。
9. 创建热备快照成功后应生成带 SHA-256 清单的 ZIP；无 `BackupCreate` 权限账号不得执行。
10. 退出登录后不得沿用上一用户身份；重新登录后身份与权限按新账号重建。

## P2.1 待办 / 风险门禁

- `Category=RealBackup` 真实备份专项测试仍按契约留待 P6。
- 实体双屏、扫码枪、打印机、钱箱真机验收继续延后至对应业务阶段，上线前必完。
- 未开发商品、库存、会员档案与收银交易模块；不自动进入 P2.2。

## P2.1 登录窗口裁切修复（2026-11-30 用户反馈）
- 现象：`p21-publish` 启动后登录窗口底部“退出 / 登录”按钮被裁切，用户看不到也无法点击；日志中无登录请求记录，确认不是密码校验失败。
- 修复：`LoginWindow` 改为 `SizeToContent="Height"` 并增加合理最小/最大高度，登录按钮设置 `IsDefault=True` 支持回车登录；同步修正首登改密、密码重置、员工编辑、角色编辑窗口的同类裁切风险。
- 验证：Release 构建 0 警告 0 错误；重新发布 `p21-publish` 后启动到登录界面正常；全量测试最终 45/45 通过（一次并行运行中备份回滚用例出现偶发 SQLite lock，单独重跑与全量重跑均通过）。

## P2.1 登录后退出与密码策略调整（2026-11-30 用户反馈）
- 现象：登录成功（日志出现 `用户登录成功。UserId=1, Username=admin`）并完成首登改密后，没有进入主窗口，应用直接退出。
- 根因：`App.xaml.cs` 的 `ShowMainWindow()` 在显示新主窗口前先关闭登录窗口；WPF 默认 `ShutdownMode=OnLastWindowClose` 下，最后一个窗口关闭即触发应用退出。退出登录切回登录窗口存在同类风险。
- 修复：`App.xaml` 显式设置 `ShutdownMode="OnMainWindowClose"`；`ShowMainWindow()` 与 `ShowLoginWindow()` 改为先创建、指定并显示目标窗口，再关闭旧窗口；`MainWindow` 退出登录后不再重复调用 `Close()`。
- 密码策略调整：用户明确本系统为自用软件，不应强制复杂密码。新增 D-019，取消“至少 8 位且必须包含大写、小写、数字”要求，改为允许任意字符、长度 1 到 128 位；仍禁止空密码或全空白密码，因为登录入口同样拒绝空密码。本人改密、管理员重置、新建员工账号统一适用；PBKDF2-SHA256 哈希、旧版 BCrypt 识别与强制重置、首登强制改密不变。
- 易用性：首登改密与管理员重置窗口的确认按钮设为 `IsDefault=True`，可用回车提交；界面提示同步改为“任意字符，长度 1 到 128 位”。
- 验证：Release 构建 0 警告 0 错误；全量自动化测试 45/45 通过；`win-x64 --self-contained true` 重新发布成功；最终发布包以独立数据目录自动化验证“登录 → 1 位简单密码首登改密 → 主窗口显示 → 退出登录 → 重新登录 → 主窗口显示 → 关闭主窗口退出码 0”全链路通过；`--smoke-exit` 首次启动退出码 0，第二实例退出码 2 且 `BlockedBySingleInstance=true`。
- CI：提交 `8f843ed` 对应 GitHub Actions 运行 `46379905969` 已完成，状态 `completed`、结论 `success`，`build-and-test` 通过。

## P2.1 员工账号窗口闪退修复（2026-11-30 用户反馈）
- 现象：登录并修改密码后，点击主窗口“员工账号”按钮，应用闪退；角色权限、门店配置等其他按钮正常。
- 根因：`UserManagementWindow.xaml` 的只读 `DataGrid` 中，`DataGridCheckBoxColumn` 默认按 `TwoWay` 绑定 `Enabled` / `MustChangePassword`，而这两个属性是只读的；WPF 布局阶段抛出 `InvalidOperationException`，未进入业务异常捕获，导致应用退出。
- 修复：将只读数据网格中的复选框列显式设为 `Mode=OneWay`；同步修正 `RoleManagementWindow.xaml` 与 `StoreConfigWindow.xaml` 中同类只读复选框列，避免潜在同类闪退。
- 验证：Release 构建 0 警告 0 错误；全量测试 45/45 通过；重新发布 `p21-publish` 后，界面自动化验证“员工账号管理窗口打开 → 新增员工窗口打开 → 关闭后主窗口仍在”全部通过。

## P2.1 正式验收结论（2026-11-30）
- 用户反馈：P2.1 验收通过。
- 验收范围：本文件“P2.1 人工验收清单”第 1 至 10 项，含登录/首登改密、错误与停用登录、员工账号与角色权限、门店配置持久化、P1 库升级保留、热备权限边界、退出登录身份隔离；密码策略按 D-019 执行。
- 阶段结果：P2.1 已完成并验收通过；登录窗口裁切、登录后主窗口退出、员工账号只读列绑定闪退三个用户反馈问题均已修复并回归通过。
- 质量证据：Release 构建 0 警告 0 错误；本地自动化测试 45/45 通过；`p21-publish` 自包含发布与界面链路验证通过；GitHub Actions `46382551272`（提交 `681e1d8`）Success，历史 `8f843ed`、`a459b12` 运行亦为 Success。
- 阶段边界：P2.2 未启动，等待用户明确授权；旧版项目继续保持只读，不访问生产数据库或云服务。

---

## P2.2 商品资料域实现与验证快照（2026-12-01）

- **授权与基线**：用户明确同意进入 P2.2，并提供 v1.0.14 真实备份 `MoneyPOS_备份_1796038956129.zip`（`backupTime=2026-11-30 19:42:32`，66 张表，仅少量样例数据）作为只读迁移基线；范围选择"商品资料域"。
- **业务闭环**：`GoodsManagementWindow`（商品档案/品牌档案/商品分类三页签）+ 商品/品牌/分类/套餐子品/等级价四个编辑窗口；主窗口新增"商品资料"按钮并按权限联动。
- **领域与安全**：Domain 新增 `ProductBrand`、`ProductCategory`（pid 树）、`Product`、`ProductCombo`、`SkuLevelPrice`，均提供 `Restore` 工厂保留历史主键；金额 `scale=2`、库存 `scale=3` 定点整数；新增 `goods.view`/`goods.edit` 权限码；商品所有入口 Application 层二次校验；删除保护（分类有子/有商品、品牌有商品、商品被套餐引用）。
- **D-04 落地**：`LevelPriceView.CouponEffective` 由所属品牌 `brand_config.coupon_enabled` 决定，未配置品牌按关闭处理；计价并入 P3，本切片不做收银计价。
- **持久化**：增量迁移 `20261201000917_P22GoodsCatalog` 创建 5 张商品表（定点列全部 INTEGER、含唯一索引/外键/非负 CHECK），不重建或覆盖 P1/P2.1 表；已验证从 `20261130110000_P21IdentityAndStoreConfig` 升级保留身份数据。
- **媒体资源隔离（D-020）**：商品图片/视频等媒体文件统一存 `WanxiangStorageOptions.AssetsDirectory`（独立数据目录 `assets/`），数据库仅存相对路径，随备份纳入 SHA-256 清单，不进源码仓库，防止误删除。
- **本地验证**：`dotnet build -c Release` 0 警告 0 错误；`dotnet test --filter "Category!=RealBackup"` **57/57 通过**（Domain 25、Integration 20、Desktop 12）。
- **自包含验证**：`win-x64 --self-contained true` 发布到 `p22-publish` 成功；冒烟首启退出码 0，`CurrentMigration=20261201000917_P22GoodsCatalog`、`AdminUserCreated=true`、`journal_mode=wal`、`synchronous=2`；单实例互斥实测第二实例退出码 2 且 `BlockedBySingleInstance=true`。
- **UI 全链路验证**：独立数据目录自动化验证"登录 → 1 位简单密码首登改密 → 主窗口含商品资料按钮 → 商品资料窗口打开 → 品牌页新增品牌 → 商品页新增商品 → 关闭商品窗口后主窗口仍在"全部通过。
- **Git 与 CI**：提交 `400811a` 已通过 SSH 443 推送到 `dev`（42 文件、+3901 行）；GitHub Actions 运行 `46544739337` 结论 success，`build-and-test` 作业全部步骤通过。

## P2.2 人工验收清单

1. 登录后主窗口显示"商品资料"按钮；无 `goods.view`/`goods.edit` 权限的账号看不到该按钮，直接调用商品服务被 Application 层拒绝。
2. 品牌档案：新增/编辑/删除品牌；重名品牌被拒绝；品牌下仍有商品时删除被拒绝。
3. 商品分类：按父分类 ID 建树（0 为一级）；有子分类或有商品引用的分类删除被拒绝。
4. 商品档案：新增/编辑/停用启用/删除；条码唯一；非法价格（负数）被拒绝；进价/售价、库存精度分别按 2 位/3 位保存。
5. 组合套餐：主商品需标记"组合套餐"，方可添加子品与数量；套餐含自身、数量非正、重复子品被拒绝。
6. 会员等级价：新增/编辑/删除等级价；等级码自动大写；同一商品同一等级唯一；券额生效状态随所属品牌 `coupon_enabled` 开关变化。
7. 商品图片/视频等媒体资源保存到独立数据目录 `assets/` 下，源码仓库 `git status` 不出现媒体文件；重启后商品相对路径仍可解析。
8. 从 P2.1 既有数据库目录启动新版，门店档案与账号数据保留，迁移升级到 `20261201000917_P22GoodsCatalog`。

## P2.2 待办 / 风险门禁

- 库存盘点/出入库/流水与会员档案未在本切片开发；D-04 的计价引擎并入 P3，本切片仅提供券额有效性查询。
- `Category=RealBackup` 真实备份专项测试仍按契约留待 P6。
- 实体双屏、扫码枪、打印机、钱箱真机验收继续延后至对应业务阶段，上线前必完。
- **P2.2 待人工验收，不自动进入库存/会员切片**；旧版项目保持只读，不访问生产数据库或云服务。

---

## P2.2 返工：完全对齐旧版品牌价格矩阵与等级字典（2026-12-01）

- **用户反馈**：初版商品管理与原项目不一致，"品牌的价格矩阵是还没有实现吗？操作逻辑跟原来的也不一样"。用户随后确认两项产品行为：会员等级来源选择**新建等级字典维护页**，商品界面选择**完全对齐旧版**。
- **旧版只读核查事实**：`sys_brand_config.brand` 实际保存 `gms_brand.id`（按品牌 ID 绑定）；`sys_brand_config.level_codes` 定义该品牌开放的会员等级；`coupon_enabled` 控制价+券双轨；`GoodsPriceMatrix.vue` / `useGoodsPriceMatrix.js` 在商品编辑弹窗按品牌动态生成 `SKU × 会员等级` 矩阵，绿叶模式下 `售价 = 会员价 + 券额` 两端联动钳制，切换品牌会弹确认清空矩阵。真实备份中绿叶 `coupon_enabled=1`、开放 `LY_HG,LY_VIP`；宛伊/艾美/孝慈 `coupon_enabled=0` 并各自开放不同等级码。
- **决策**：新增 D-021，明确等级字典、品牌定价策略归属、商品编辑弹窗对齐口径、后端矩阵写入约束及增量迁移。
- **领域层**：新增 `MemberLevel`（对应旧版 `sys_dict_detail` 的 `memberType`，等级码大写去重、可停用）；`ProductBrand` 承载 `CouponEnabled` 与 `LevelCodes`，提供 `SetPricingPolicy` / `GetOpenLevels`，单品牌开放等级最多 50 个、单码不超过 32 字符。
- **应用层**：新增会员等级字典 CRUD、品牌定价策略设置、商品编辑弹窗矩阵上下文 `GetPriceMatrixContextAsync`；新增 `WriteLevelPricesAsync` 在商品新增/编辑同一事务内按差量写入 `sku_level_price`，仅允许品牌开放等级、重复等级/负数/非开放等级一律拒绝、非双轨券额归零、券额钳制不超过商品售价；`LevelPriceView.CouponEffective` 改由商品品牌 `product_brand.coupon_enabled` 判定（修正此前读门店 `brand_config` 的口径）。
- **基础设施**：增量迁移 `20261201004809_P22BrandPriceMatrix` 向 `product_brand` 追加 `coupon_enabled` / `level_codes` 两列并创建 `member_level` 表（唯一索引 `uk_member_level_code`），不重建已有表、不覆盖门店档案与账号数据。
- **桌面界面**：商品编辑弹窗重做——品牌置顶必填、选品牌后按开放等级动态生成矩阵行（显示等级名称与编码）、绿叶模式售价/会员价/券额双向联动钳制、切换品牌确认清空、保存一次性提交矩阵；品牌编辑窗口增加价+券双轨开关与开放等级多选；商品资料窗口新增"会员等级"页签；按"完全对齐旧版"移除独立等级价维护入口。
- **本地验证**：`dotnet build` / `-c Release` 均 0 警告 0 错误；全量自动化测试 **62/62 通过**（Domain 27、Integration 23、Desktop 12），新增覆盖等级字典校验、开放等级驱动矩阵、券额钳制、非双轨归零、等级删除保护与权限边界。
- **自包含验证**：`win-x64 --self-contained true` 发布到 `p22-publish` 成功；发布程序冒烟首启退出码 0，`CurrentMigration=20261201004809_P22BrandPriceMatrix`、`AdminUserCreated=true`、`journal_mode=wal`、`synchronous=2`。
- **UI 全链路验证**：独立数据目录自动化跑通"登录 → 1 位密码首登改密 → 会员等级页新增 LY_HG → 品牌页新增绿叶并启用价+券、开放 LY_HG → 商品页选品牌动态生成矩阵 → 售价 10/会员价 7 联动出券额 3 → 保存 → 重新编辑矩阵回填 7.00 → 关闭窗口后主窗口仍在 → 应用退出码 0"。末尾一度出现自动化工具 `WindowPattern.Close` / `Alt+F4` 不生效，改用底层 `WM_CLOSE` 后正常退出且退出码 0；最小登录-退出探针亦为 0，确认是验证脚本焦点问题，不是应用退出逻辑回归。
- **媒体资源隔离**保持不变：商品图片/视频仍存独立数据目录 `assets/`，DB 仅存相对路径。
- **Git 与 CI**：提交 `52cc079`（27 文件、+2079 行）已通过 SSH 443 推送到 `dev`；GitHub Actions 运行 `46550383131` 结论 `success`，`build-and-test` 作业全部步骤通过（Release 构建、排除 RealBackup 的自动化测试均成功）。

## P2.2 返工后人工验收清单（取代原清单第 6、8 项）

1. 登录后主窗口"商品资料"按钮按 `goods.view` 权限显示；无权限账号看不到且直接调用服务被拒。
2. 品牌档案：新增/编辑/删除品牌；重名与品牌下仍有商品时删除被拒绝。
3. 商品分类：`pid=0` 为一级；有子分类或商品引用时删除被拒绝。
4. 商品档案：新增/编辑/停用启用/删除；条码唯一；金额按 2 位、库存按 3 位定点精度保存。
5. 组合套餐：主商品需标记套餐；自引用、非正数量、重复子品被拒绝。
6. **会员等级字典**：在"会员等级"页新增/编辑/停用/删除等级；等级码自动大写唯一；已被品牌开放或已有等级价引用时删除被拒绝；只读角色可看不可改。
7. **品牌定价策略**：品牌档案可勾选"价 + 券双轨"并多选开放等级；开放等级决定商品编辑弹窗矩阵行。
8. **旧版式价格矩阵**：商品编辑品牌置顶必填；选品牌后按开放等级生成矩阵；绿叶模式改售价/会员价/券额时按 `售价 = 会员价 + 券额` 联动；切换品牌在已有矩阵输入时弹确认；非双轨品牌券额固定 0；保存后重新编辑矩阵值正确回填；提交非开放等级被拒绝。
9. 商品媒体资源仍存独立数据目录 `assets/`，源码仓库 `git status` 不出现媒体文件。
10. 从 P2.1 既有数据库目录启动新版，门店档案与账号数据保留，迁移升级到 `20261201004809_P22BrandPriceMatrix`。

- **阶段边界**：P2.2 等待用户按上述清单重新验收；通过前不自动进入库存/会员档案切片；旧版项目保持只读，不访问生产数据库或云服务。

---

## P2.3 库存 / 盘点 / 流水 —— 对比清单阶段（2026-12-01）

- **用户新增强制规则**：不能精简原功能，首先是完整 1:1 复刻迁移；每迁移一个功能必须有"旧版怎样 → 新版怎样"的对比清单；禁止未经许可精简（D-022，已写入 `AGENTS.md` 第二节）。
- **用户澄清与选择**：目前只实现功能、前台后台尚未排版，后续还要做 UI 排版；选择**每个切片同步做 UI 排版**（D-023），不留到集中阶段返工。
- **P2.2 阶段结论**：用户授权进入 P2.3，P2.2 返工结果被接受；P2.2 状态更新为"已完成（用户授权进入下一阶段）"。
- **旧版只读核查**：已完成 Java 后端（`GmsInventoryDocServiceImpl`/`GmsStockCommandService`/`GmsStockLogQueryServiceImpl`/`GmsGoodsStockService`/Mapper/Flyway）、Vue 前端（入库/盘点/报损/流水/分析/周转/SmartGoodsSelector）与 v1.0.14 真实备份表结构（`gms_inventory_doc`/`_item`/`gms_inventory_order`/`_detail`/`gms_stock_log`）的核查，全程未写入旧版项目。
- **对比清单**：已产出 `docs/P23_INVENTORY_MAPPING.md`，逐项覆盖数据映射、后端行为（WMA 公式、CAS、doc_type/单号前缀、流水算法）、界面操作与布局（列序/文案/按钮/确认弹窗/配色）、权限菜单，并列出 **7 项待用户确认事项**。
- **用户裁决（D-024）**：原文"手工改库存要写流水，其余全部按旧版复刻"。7 项全部落地：分析/周转纳入 P2.3；遗留双轨表仅留 P6 映射；手工改库存写 `MANUAL` 流水（唯一变更）；int 截断忠实复刻；流水查询无权限校验；buildLog 留空保留；独立菜单页（不并页签）。
- **清单已确认**：`docs/P23_INVENTORY_MAPPING.md` 所有项状态改为"已确认（D-024）"，并补齐 4.6 节进销存财报（含各列 SUM/ABS 公式、lossAmount 公式、intValue 截断口径）与周转预警（3/14/60 天阈值、补货公式、快照统计）详细对比。
- **当前状态**：进入 P2.3 编码阶段；尚未产生新版库存代码、迁移或测试。

---

## P2.3 库存 / 盘点 / 流水 —— 实现与验证快照（2026-12-01）

- **领域层**：新增 `InventoryDoc`、`InventoryDocItem`、`StockLog`、`TurnoverWarningSnapshot`；`Product` 增加 `ApplyInbound`（WMA）、`ApplyStockDelta`、`SetStockManually`；保留旧版单号前缀、int 截断、有符号流水与成本/资产快照语义。
- **应用层**：`InventoryManagementService` 落地入库、盘点、报损、手工改库存（写 `MANUAL` 流水）、流水查询（按旧版无权限校验）、进销存财报（旧版 SUM/ABS/intValue 口径）、周转预警（3/14/60 天阈值）及 30 天快照趋势；`SearchGoodsAsync` 过滤组合商品，等价旧版 `isCombo=0`。
- **基础设施**：增量迁移 `20261201014327_P23InventoryStock` 创建 `inventory_doc` / `inventory_doc_item` / `stock_log`；增量迁移 `20261201014839_P23TurnoverSnapshot` 创建 `turnover_warning_snapshot` 并以日期唯一索引保证当天快照幂等。金额仍按 `scale=2`、库存按 `scale=3` 定点整数落库。
- **桌面界面**：主窗口新增独立"进销存管理"按钮，按 `goods.view`/`goods.edit` 权限联动；`InventoryManagementWindow` 含入库/盘点/报损/库存流水/进销存财报/周转预警/手工改库存 7 页；新增 `SmartGoodsSelector`、自定义确认弹窗、库存单号聚合审计弹窗、原生 xlsx 导出（Sheet 名/列名对齐旧版）、5 分钟趋势刷新。
- **UI 风格收口（D-025）**：P2.3 界面已统一为当前 WPF 风格：浅灰底、白色卡片、中性表头、蓝色主操作按钮；移除 emoji/旧版多色强调，页签与列名改为纯文本；金额与盈亏仅保留克制的语义色。操作路径、信息项、确认节点、权限联动与后端业务均未改动。
- **后端 1:1 对齐**：入库 WMA 与 0 价允许、同商品叠加；盘点默认实际数量与 int 截断、不可逆覆盖；报损原因必填/数量上限/CAS 防负；流水筛选顺序与脚注；财报公式与"全盘总计"；周转 3/14/60 阈值、趋势/黑榜/双 Tab。UI 仅保证操作路径与信息完整，不逐字对照旧版文案与配色。
- **唯一获许可变更**：手工改库存写 `MANUAL` 流水（D-024），其余按旧版复刻，未精简任何功能。
- **本地验证**：Debug/Release 构建均 0 警告 0 错误；全量自动化测试 **90/90 通过**（Domain 41、Integration 31、Desktop 18）。
- **自包含验证**：`win-x64 --self-contained true` 发布到 `p23-publish` 成功；首启退出码 0，`CurrentMigration=20261201014839_P23TurnoverSnapshot`、`AdminUserCreated=true`、`journal_mode=wal`、`synchronous=2`；第二实例退出码 2 且 `BlockedBySingleInstance=true`。
- **UI 风格版发布验证**：`win-x64 --self-contained true` 发布到 `p23-ui-style-publish` 成功；冒烟退出码 0，`CurrentMigration=20261201014839_P23TurnoverSnapshot`、`AdminUserCreated=true`、`journal_mode=wal`、`synchronous=2`，`BlockedBySingleInstance=false`。
- **UI 结构验证**：新增 STA 用例实际加载 `InventoryManagementWindow` XAML，确认 7 个页面全部存在、页签为当前 WPF 纯文本标题、无 `StaticResource` / 绑定加载错误。
- **Git 与 CI**：提交 `afbee96` 已通过 SSH 443 推送到 `dev`（42 文件、+6011 行）；GitHub Actions 运行 `46558456940` 结论 `success`，`build-and-test` 的 Release 构建与自动化测试步骤全绿。D-025 规则修正提交 `900f1fc` 已通过 SSH 443 推送到 `dev`（7 文件、+30/-17 行）；GitHub Actions 运行 `46561301722` 结论 `success`，本地 Release 全量复核 90/90 通过。UI 风格收口提交 `96cec89` 已通过 SSH 443 推送到 `dev`（12 文件、+202/-140 行）；GitHub Actions 运行 `46563501461` 结论 `success`，Release 构建与自动化测试全绿。
- **当前状态**：用户确认人工验收部分可以了（D-025）；P2.3 记为**已完成（人工验收通过）**。不自动进入 P3/会员档案切片。

---

## P2.4 会员档案 —— 对比清单阶段（2026-12-01）

- **阶段判断**：用户表述“可以进入 P3 / 会员档案切片”；按 `CURRENT_PLAN.md`，P3 前置依赖 P2，会员档案属于 P2 未完成切片，因此先执行 P2.4；P3 在 P2 收口后进入。
- **只读核查**：旧版 Java/Vue 后端与前端全程只读；真实备份 `MoneyPOS_备份_1796038956129.zip` 导出 SQL 副本到仓库外 `D:\30_Data\WanxiangPOS-Dev\test\member-review\money_pos.sql`，不写入 Git。旧版项目未修改、未切分支、未访问生产库。
- **备份基线事实**：`flyway_schema_history` 31 条成功记录，最高 V1.0.29；`ums_member` 1,354 行、`ums_member_brand_level` 1,463 行、`ums_member_log` 3,108 行、`ums_member_merge` 0 行、`pos_sku_level_price` 1,465 行；`memberType` 字典 11 个等级码，但历史品牌等级存在 `HJ_VIP` / `BJ_VIP` / `AM_VIP` 等字典外代码。
- **对比清单**：已产出 `docs/P24_MEMBER_PROFILE_MAPPING.md`，覆盖字段映射、CRUD/删除守卫、品牌等级动态矩阵、导入/模板/导出、原始日志查询、沉睡/排行/Top20、会员合并、权限码映射、界面操作路径与 P3/P4/P5 边界。
- **关键旧版行为**：8 位随机卡号应用内查重且 DB 无唯一约束；手机号后端仅非空而前端有正则；逻辑删除而非状态位；删除守卫按余额/券非 0、充值/流水、券、品牌等级、权益/目标、订单逐项拦截；编辑 DTO 可写回券额；导入按手机号累加并复活已删会员；导出包含已删会员；合并按 `merge_no` 幂等、锁两会员、券改挂、余额清零并写双向 BALANCE 流水。
- **8 项待确认事项**：P2.4 范围；P4 兼容最小表；手机号校验；卡号唯一性与并发；编辑写回券额；等级字典 seed；已删会员导出；订单依赖的排行/Top20 归属。D-022 下确认前不编码。
- **本地验证**：本阶段仅文档与只读核查，未执行构建、测试、发布或数据库变更；未修改正式源码。
- **Git 与 CI**：提交 `9884069` 已通过 SSH 443 推送到 `dev`；GitHub Actions API 最新 5 条记录中尚未出现该 SHA，前次 `3fb6589` 对应 `46563796540` 为 success。若本提交后续触发运行，再补记结论。

---

## P2.4 会员档案 —— 实现与验证快照（2026-12-01）

- **用户裁决（D-026）**：用户确认“按建议的执行”，并明确“先完整迁移旧版已有功能；调整功能与缺陷修正另立清单；这是已有项目的迁移，不是从零设计；除多租户等明确不做项外不预先排除旧版功能”。8 项待确认事项全部按该原则裁决，疑似缺陷统一登记 `docs/POST_MIGRATION_FIX_CANDIDATES.md`，迁移阶段不自行修正。
- **迁移范围**：完整纳入会员档案 CRUD、删除守卫、品牌等级、模板下载、老会员导入、资产导出、沉睡会员、排行榜、Top20、原始资产流水查询、合并预览/幂等执行；充值/红冲、权益中心与聚合资产权益历史仍留 P4/P5，但不是“不做”。
- **领域层**：新增 `MemberProfile`、`MemberBrandLevel`、`MemberLog`、`MemberMerge` 与 P3/P4 最小兼容实体族；保留 8 位随机卡号、编辑写回券额、导入累加并复活已删会员、合并来源余额清零并逻辑删除、删除守卫按“非 0”判断等旧版行为；新增 `member.view/add/edit/delete` 权限码与 3 个会员错误码。
- **应用层**：新增 `MemberManagementService`，所有入口在 Application 层做权限校验；写操作统一走 `SqliteWriteCoordinator`；导入按手机号查重、覆盖品牌等级、固定 `ruleId=1` 发券并写 `IMPORT` 流水；导出包含已删会员；合并按 `merge_no` 幂等、转移未用券、写双向 `BALANCE/MERGE` 流水。
- **基础设施**：增量迁移 `20261201111500_P24MemberProfile` 只创建会员主档/品牌等级/流水/合并审计及 7 张 P3/P4 最小兼容表；不重建 P1/P2.x 既有表，不覆盖门店档案和用户数据；金额 `INTEGER` ×100，时间 `TEXT`，保留唯一索引与查询索引。新增 `FindMembersByIdsAsync` 跟踪查询，修复逻辑删除误用 `AsNoTracking` 导致删除标记未持久化的问题。
- **桌面界面**：主窗口新增“会员档案”按钮并按会员权限码联动；新增 `MemberManagementWindow`（会员档案/资产流水/沉睡与排行/会员合并 4 页）、`MemberEditorWindow`（动态品牌等级下拉与旧版前端手机号正则）、`MemberProfileWindow`（全景画像 + Top20 + 原始流水）、`MemberXlsx`（模板/导出 xlsx，动态品牌列带中文等级下拉）。UI 按 D-025 使用当前 WPF 统一风格，操作路径与信息项完整。
- **导入品牌列修正**：Excel 列头是品牌名，而 `member_brand_level.brand` 存品牌 ID；`MemberXlsx.ReadImportRows` 增加品牌目录参数，将列头映射为品牌 ID 后再交给 Application 层保存，查不到时保留原列名避免静默丢数据；Desktop 回归用例断言品牌 ID 映射结果。
- **快速定位修正（用户两次反馈）**：旧版 `/ums/member/pos-search` 仅按 `name`/`phone` 模糊查、返回全部候选；`MemberSmartSearch.vue` 是 `el-select remote` + `remote-method` 输入即搜、下拉紧贴输入框、`default-first-option` 支持上下键与回车。初版误取候选第一条导致同尾号会员只显示一个；第一次修正虽展示全部候选但仍需回车/按钮触发、使用浮动 Popup 且不支持上下键。现已按旧版逐行核对修正：Application 去掉卡号匹配/排序/50 条截断；`MemberQuickSearchPolicy` 复刻纯数字 4 位拦截与上下键到头停止；WPF 改为输入即搜（300ms 防抖）、内联下拉贴输入框、上下键导航、回车选当前项（未高亮选第一条）、点击定位并清空选中支持重复选择。新增 4 项回归测试；复核时先改为输入框同列的内联面板，但内联面板参与布局会把下方会员档案列表往下压；用户再次反馈后最终改为锚定输入框的 `Popup` 浮层（宽度绑定输入框、紧贴下边缘、不参与布局、浮在档案列表之上），并将 ListBox 键盘处理改为 `PreviewKeyDown` 避免与默认导航重复移动。提交 `52c1d28`、`9b06c09` 已推送 `dev`，GitHub Actions `46600101831`、`46600373891` 均 `success`。本轮交互修正提交 `4c94dbe`、`d11a5b8` 已推送 `dev`；`d11a5b8` 对应运行 `46603972664` 结论 `success`（含 Release 构建与全部测试）。`4c94dbe` 对应运行 `46603559036` 的测试步骤曾结论 `failure`：本地以 CI 完全相同的 `dotnet test --filter "Category!=RealBackup"` 命令复核 110/110 通过，后续仅调整面板列位置的 `d11a5b8` 同套测试在 CI 全绿，且匿名 API 无权下载该次运行日志，故按偶发失败记录，未据此改代码。本次浮层修正本地以 CI 同命令复核时也复现一次 `BackupAndRestore_RoundTripsDatabaseAndAssets_WithManifestAndSha256` 的 `SQLite Error 5: database is locked`，单独复跑与随后全量复跑均通过，进一步印证 `4c94dbe` 的失败为同一备份测试的偶发锁竞争，而非会员定位改动。本次浮层修正提交 `79d1049` 已推送 `dev`；GitHub Actions 运行 `46606013941` 测试步骤结论 `failure`，本地复现为 `BackupAndRestore_RoundTripsDatabaseAndAssets_WithManifestAndSha256` 的 `SQLite Error 5: database is locked`（`BackupSqliteDatabaseOnlineAsync` 的在线备份遇到瞬时写锁）。已在 `BackupService.BackupSqliteDatabaseOnlineAsync` 增加 `PRAGMA busy_timeout=5000` 与 SQLITE_BUSY 有限重试（最多 5 次、递增退避），本地以 CI 同命令连续两次 110/110 通过；修复提交待推送并复核 CI。
- **本地验证**：`dotnet build WanxiangPOS.sln -c Release` 0 警告 0 错误；全量自动化测试 **110/110 通过**（Domain 48、Integration 38、Desktop 24）。新增用例覆盖 Domain 规则、Application 权限边界、删除守卫顺序、导入累加/复活/发券、导出含已删会员、合并幂等与双向流水、SQLite 迁移保留既有数据、WPF XAML 加载与 Excel 模板往返。
- **自包含验证**：`win-x64 --self-contained true` 发布到 `D:\30_Data\WanxiangPOS-Dev\test\p24-publish` 成功。冒烟期间两个启动实例竞争同一互斥锁，其中一个退出码 2 且报告 `BlockedBySingleInstance=true`，另一个正常启动：`CurrentMigration=20261201111500_P24MemberProfile`、`AdminUserCreated=true`、`WasStoreProfileBootstrapped=true`、`journal_mode=wal`、`synchronous=2`；同目录再次启动退出码 0 且 `WasStoreProfileBootstrapped=false`、`AdminUserCreated=false`、`AdminRoleCreated=false`，二次启动幂等通过。`p24-data/logs/wanxiang-20261201.log` 未出现 Error/Fatal/Unhandled Exception。
- **Git 与 CI**：提交 `81ed63e`（D-026、P2.4 编码/迁移/测试/文档，44 文件 +6572 行）已通过 SSH 443 推送 `dev`；GitHub Actions 运行 `46569912454` 结论 `success`。导入品牌列映射修正提交 `0969a57` 已推送 `dev`；GitHub Actions 运行 `46570337858` 的 `build-and-test` 作业结论 `success`，Restore、Release Build 与自动化测试步骤全绿。

## 基础功能迁移范围核对（2026-12-01，用户提问）

- **P1 的定位**：`CURRENT_PLAN.md` 第二节明确 P1 是工程底座——解决方案/四工程/测试骨架、SQLite + EF Core 迁移、日志/配置/单实例/调度骨架、CI 与自包含发布；**不是旧版业务功能的 1:1 复刻切片**。因此“P1 没有把旧版基础业务功能全部复刻”这一判断成立，但属于既定阶段划分，不是遗漏。
- **已覆盖的旧版基础能力**：门店基础/打印/品牌/策略配置（P2.1）、本地文件存储与结构化日志/单实例/调度骨架/客显副屏骨架（P1）、在线热备与抗中断恢复引擎（P1 超前实现，业务入口/界面待 P5）、会员等级字典维护页（P2.2）。
- **尚未迁移、按计划留待后续**：通用 `sys_dict/sys_dict_detail` 字典管理（会员等级专用维护页除外）、省市区数据、系统级操作日志查询界面、硬件/打印真机配置验收、云同步 Outbox 发布端（P5/P7）、客显业务状态机与小票/钱箱实机联调（P3）。
- **明确不做**：多租户（旧版 `tenant_id` 已移除）；旧版 MariaDB 影子库恢复机制（备份方案已改为新版格式 + SHA-256）。
- **D-026 约束**：除明确不做项外不得永久排除旧版功能；上述未迁移项需在 P3/P5 前形成对照清单并逐项迁移，不提前实现也不静默丢弃。

---

## P3 普通收银交易闭环 —— 实现与验证快照（2026-12-02）

- **阶段**：P3 编码完成，165 项自动化测试全绿，待人工验收。用户确认“确认现在开始 p3 编码”后进入编码；九项裁决（D-027）全部落实。
- **Domain**：新增 `PosCalculationEngine`（五步固定顺序 initContext→calculateBasePrices→dispatchSettlementTrack→calculateMarketingDeduct→formatScale；中间不舍入、仅最终 HALF_UP(2)；D-02 maxAllowedManual=max(0,member−voucher)）、`PaymentNormalizer`（D-01 找零与现金分摊单一原子步骤，杜绝旧版 preProcessPayments 清零）、`PaymentMethod`（CASH/BALANCE/AGGREGATE + 子标签 NONGXIN/WECHAT/ALIPAY/ABC/WEIDIAN + 名称三级兜底）、`SalesOrder`/`SalesOrderItem` 扩展为完整交易实体（保留 P2.4 五参数 Restore 兼容签名）、订单状态完整枚举（UNPAID/PAID/PARTIAL_REFUNDED/REFUNDED/CLOSED/RETURN）、退款原因字段、支付/日志/幂等/日序列/会员资金流水实体、`CustomerDisplayConfig`（客显配置四项）。
- **Application**：`PosCashierService`（试算/结算共用计价引擎；`request_no` 幂等成功回放；`REQ+yyyyMMddHHmmss+4 位日序号`；扣库/扣余额/扣券/写 CONSUME 流水；SETTLE_SUCCESS 审计日志）、`OrderRefundService`（先插幂等键防重 `POS_REFUND_REPEAT`，不回放成功；部分退 4 位券额推演；D-03 升级整单退只改状态不清零优惠字段；退款原因落库）、`OrderQueryService`（列表/详情/`BuildReceiptAsync` 票面汇总）、`CustomerDisplayConfigService`（四项读写，GetForDisplayAsync 免权限供客显初始化）。
- **Infrastructure**：两个增量迁移——`20261202002759_P3PosCheckout`（扩展 sales_order/item，建 sales_order_pay/order_log/refund_idempotent/document_sequence/member_transaction，新增 refund_reason，去 tenant_id）与 `20261202010113_CustomerDisplayConfig`（客显配置表）；金额 INTEGER×100、数量×1000、时间 TEXT； Designer/Snapshot 由仓库外临时 EF Design 工具生成，Up/Down 手写。
- **Desktop**：`PosCheckoutWindow`（D-028 按旧版“顶部导航 + 全宽购物车 + 底部三区控制台”重写；扫码 50ms 防抖 + 商品候选浮层、数量/删除/快捷键、300ms 自动计价无独立试算按钮、会员绑定/退出、钱箱、挂单/取回、销售单入口、客显联动）、`MemberPickerDialog`（4 位以上数字/姓名候选、上下键与回车）、`CheckoutDialog`（组合支付找零 + 整单优惠抹零）、`RetrieveSuspendedDialog`、`OrderManagementWindow`（列表/详情/整单退/部分退/重打小票/开钱箱）、`RefundReasonDialog`、`PartialRefundDialog`、`SuspendedCartStore`（挂单 JSON 本地持久化 `suspended-carts.json`，原子写盘、按 Id 取回，含会员快照）、`ReceiptBuilder`+`WindowsRawPrinterService`+`ReceiptPrintCoordinator`（Windows RAW ESC/POS，开钱箱用旧版 `1B 70 00 3C FF`，结算后打印/重打不开箱/手动开箱三入口，失败降级不阻断结算）、客显三态（STANDBY/CASHIER/SUCCESS + 3 秒回待机）、门店配置新增“客显配置”页（四项）。DI 全 Singleton，MainWindow 手工构造注入，窗口 code-behind 事件驱动。
- **验证**：`dotnet build WanxiangPOS.sln -c Release` 0 警告 0 错误；全量自动化测试 **165/165 通过**（Domain 72、Desktop 47、Integration 46，`Category!=RealBackup`）。新增 P3 专用测试覆盖计价五步与 D-02、D-01 找零分摊、结算幂等回放、退款防重与 D-03、退款原因落库、客显三态、扫码防抖、挂单持久化、小票 ESC/POS 字节与开箱指令、客显配置四项；D-028 另加收银台 XAML 结构、`NavButton` 资源与 `CartRow` 旧版列属性测试。
- **发布冒烟**：`win-x64 --self-contained true` 发布到 `D:\30_Data\WanxiangPOS-Dev\test\p3-layout-publish` 成功；独立数据目录 `p3-layout-smoke` 首启退出码 0，最新迁移 `20261202010113_CustomerDisplayConfig`，管理员角色/用户初始化正常，WAL 正常，日志无 Error/Fatal。
- **实战界面核验**：用临时预览宿主直接打开 `PosCheckoutWindow` 并截图（`D:\30_Data\WanxiangPOS-Dev\test\pos-preview-final4.png`），逐项核对顶部导航、全宽购物车列、底部三区与按钮位置。肉眼发现并修复两个真实缺陷：底部首列误写为 `Width="24"`（24 像素）导致会员区消失，改为 `24*/54*/22*`；“共/0/件”竖排改为同行“共 0 件”。两项均已加入 `P3PosUiTests` 回归断言。
- **人工验收**：清单见 `docs/P3_ACCEPTANCE_CHECKLIST.md`（含第 10 节 D-028 布局核对）。真机外设（小票/钱箱/扫码枪/副屏）矩阵按 D-027 #9 延后至上线前，本轮只验软件路径与降级。
- **Git 状态**：P3 代码与文档尚未提交；本阶段提交仅 D-027 决策文档 `4cfd7c35dfc8a1c9901c49400a951420d38436af`（已推送 dev）。下一步在用户确认后提交 P3 全部变更并推送 dev。
