# R3.0 阶段报告 — R2 规划收口与全局 Windows 原生 UI 框架实施

> **报告日期**：2026-12-21  
> **所属分支**：`feature/ui-first-migration`  
> **当前状态**：`R2_COMPLETED / R3_0_READY_FOR_USER_ACCEPTANCE`  
> **关联文档**：`docs/NexPOS-R2-DECISIONS-PLAN.md`（v1.0）、`docs/DECISIONS.md`（D-001 ~ D-030）、`docs/NexPOS-MIGRATION-DECISIONS.md`、`docs/R0_R1_REPORT.md`

---

## 1. R0 / R1 遗留事项收口结果

| 收口项 | 处理结果 |
| --- | --- |
| R0/R1 既有成果推送 | 验证远端状态、祖先关系（`origin/dev@4cfd7c3` 为 `dev@81d2797` 祖先；`dev@81d2797` 为 `feature/ui-first-migration@a671d23` 祖先）及标签指向（`baseline/wanxiang-pos-pre-rename -> 81d2797`）后，已正常推送 `dev`、`baseline/wanxiang-pos-pre-rename` 与 `feature/ui-first-migration@a671d23` 至 `ssh://git@ssh.github.com/miozen/nexpos.git`（无强推、无合并）。 |
| WPF 临时工程文件 | 已删除未跟踪的 `src/NexPOS.Desktop/WanxiangPOS.Desktop_lzdp3jdo_wpftmp.csproj`。 |
| `.workbuddy-ai/` 目录 | 已保留并加入 `.gitignore`。 |
| 本地实际路径同步 | 已将 `scripts/Initialize-DevEnvironment.ps1`、`scripts/Test-DevEnvironment.ps1` 及相关项目文档同步更正为 `D:\20_Projects\nexpos\nexpos` 与 `D:\20_Projects\money-pos`。 |
| 原 Money-POS 只读基线核查 | `D:\20_Projects\money-pos`（严格只读）：当前本地分支 `dev`，HEAD SHA `2854b8f6c5a59d8c66d6415f85bf9e1ecb9f8d8f`，工作区干净（`main` @ `a69eadc`）；门店业务基线版本 `v1.0.14` / Flyway `V1.0.29`。 |
| 历史兼容旧标识 | `wanxiang.db`、表/字段/迁移 ID、`WanxiangPOS` 备份清单标识、`$wx-pbkdf2$v1$` 密码哈希前缀、`Local\WanxiangPOS.SingleInstance`、`WANXIANG_*` 与配置节均保持原样不变。 |

---

## 2. R2 正式决策与规划文档落地

- 已创建 `docs/NexPOS-R2-DECISIONS-PLAN.md`（v1.0），完整落盘：
  - 方案 B 与十项总体决策、双基线及实际本地路径；
  - 已确认 UI 决策 **UI-001 ~ UI-021**（21 项）与规划决策 **R2-001 ~ R2-007**（7 项）；
  - 明确区分已确认决策与初步设计参数（星云蓝紫色板与字体尺寸初始参考）；
  - R3.0 ~ R3.10 模块迁移顺序、R4/R5 规划、路径 A/B 双路径机制、R3.0 交付范围与 15 项验收门禁、性能测试建议目标与遗留风险。
- 已同步增量更新 `docs/DECISIONS.md`（追加 **D-030**）、`docs/NexPOS-MIGRATION-DECISIONS.md`、`docs/R0_R1_REPORT.md`、`docs/CURRENT_PLAN.md`、`docs/HANDOFF.md`。
- R0/R1 收口与 R2 文档已形成独立本地提交 `1be0d58`。

---

## 3. R3.0 全局 UI 框架实施成果

### 3.1 窗口路径与全局结构（UI-001 ~ UI-003 / UI-014）

完整跑通：`启动 NexPOS → 登录页（星云蓝紫）→ 直接进入收银台主窗口 → 后台管理入口 → 管理员二次登录 → 独立后台管理工作台 → 退出后台释放管理员会话 → 返回原收银台并刷新商品核对状态与扫码焦点`。

- 收银台与后台工作台同属 `NexPOS.exe` 单一 WPF 进程，客显副屏 `CustomerDisplayWindow` 继续保持独立窗口。
- 登录成功后直接进入 `PosCheckoutWindow`（不进入旧经营看板）。

### 3.2 公共 UI 资源与组件（UI-004 / UI-011 / UI-012 / UI-019 / UI-020）

- `src/NexPOS.Desktop/Themes/Colors.xaml`：星云蓝紫初始色板（`#667EEA`、`#764BA2`、`#171C2E`、`#F5F6FA`、`#FFFFFF`、`#E6E7F8`、`#EDEDFC`、`#DC2626`、`#059669`、`#D97706`、`#64748B`），无主题切换。
- `src/NexPOS.Desktop/Themes/Controls.xaml`：统一按钮（主色/柔色/线框/语义色）、输入框、密码框、下拉框、卡片容器及虚拟化紧凑 `AppDataGrid`（行高 34 DIP、`VirtualizingPanel.VirtualizationMode="Recycling"`）。
- `src/NexPOS.Desktop/Controls/PaginationBar.xaml(.cs)`：公共分页组件，默认 50 条/页，支持 20 / 50 / 100 / 200 切换。
- `src/NexPOS.Desktop/Controls/FeedbackBanner.xaml(.cs)`：分级非阻塞反馈条（成功自动收起 / 提示 / 警告 / 错误）。
- `src/NexPOS.Desktop/Controls/StateOverlay.xaml(.cs)`：加载中 / 空数据 / 错误（含重试）统一状态覆盖层。

### 3.3 登录页、收银台适配与焦点/状态保护（UI-005 / UI-016 / UI-017）

- `LoginWindow.xaml(.cs)`：参考 `docs/ui截图/登录页.png`，采用星云蓝紫渐变背景、居中白卡、NexPOS 品牌、启用账号下拉选择、密码输入、等待进度条、错误反馈与回车登录。
- `PosCheckoutWindow.xaml(.cs)` + `PosShortcutPolicy.cs`：保留原收银台三段布局（顶部 HeaderBar + 中部全宽 CartTable + 底部 24%/54%/22% BottomConsole），统一星云蓝紫与深色操作区 `#171C2E`；接入「后台管理」二次认证入口与「切换」收银员入口；增加 `_isCheckoutInProgress` 防重复结算锁、模态/编辑态防误触空格收款保护、扫码焦点恢复保护，以及从后台返回后自动刷新商品最新售价/库存/下架状态并提示核对。

### 3.4 独立后台工作台与会员档案样板页（UI-006 / UI-008 / UI-009 / UI-015 / R2-005）

- `Shell/AdminAuthDialog.xaml(.cs)`：后台二次登录原生模态窗，显示当前收银员（保持不变），支持使用不同管理员账号登录并处理首登强制改密。
- `Admin/AdminNavigationModels.cs` + `Admin/AdminWorkbenchWindow.xaml(.cs)`：以原 Money-POS `sys_permission` 实际菜单为基线构建多级树形导航（移除单店已确认不做的“租户管理”），支持一级/二级/三级节点、多分组同时展开、侧栏折叠、按独立管理员会话权限过滤、路径面包屑、按需加载单一工作区、`AdminWorkspaceStateStore` 状态与页面实例分离、未保存修改离开确认及退出后台立即释放管理员会话。
- `Admin/Pages/UnmigratedModulePage.xaml(.cs)`：对未迁移模块诚实展示规划阶段与只读状态（禁止伪造成功）；对已有 P2/P3 迁移窗口的模块提供独立管理员会话下的真实入口。
- `Admin/Pages/MemberProfileSamplePage.xaml(.cs)`：参考 `docs/ui截图/会员档案.png`，接入真实 `MemberManagementService` 与原生模态 `MemberEditorWindow` / `MemberProfileWindow`，支持姓名/手机/卡号查询与重置、CRUD 与模板/导入/导出入口、真实分页（默认 50 条/页，20/50/100/200 可选）+ 虚拟化、会话内筛选与分页状态保留、加载/空/错状态与非阻塞反馈，以及选中会员备注草稿未保存离开确认。

---

## 4. 必要后端适配及复用说明

### 4.1 最小后端适配（仅 2 个 Application 文件，无数据库结构变更）

- `src/NexPOS.Application/System/CurrentUserSession.cs`：新增 `CashierUser`、`AdminUser`、`IsAdminSessionActive`、`SignInAdmin`、`SignOutAdmin` 与基于 `AsyncLocal<bool>` 的 `BeginAdminScope()`。默认作用域始终返回收银员会话；后台作用域内严格使用独立管理员会话，管理员退出后后台作用域立即失效且绝不降级回退到收银员身份。完全向后兼容既有 167 项测试。
- `src/NexPOS.Application/System/AuthenticationService.cs`：新增 `AuthenticateAdminAsync`（写入独立管理员会话而不改变收银员会话）、`LogoutAdmin` 与 `ListLoginAccountsAsync`（返回启用账号列表供登录下拉选择，不含密码哈希）。

### 4.2 已复用的现有组件与业务服务

- 认证与权限：`AuthenticationService`、`UserManagementService`、`RoleManagementService`、`PermissionCatalog`、`ChangePasswordWindow`。
- 会员域：`MemberManagementService`（真实分页查询/CRUD/导入导出/画像）、`MemberEditorWindow`、`MemberProfileWindow`、`MemberXlsx`、`MemberRow`。
- 收银与外设：`PosCashierService`、`PosCalculationEngine`、`PaymentNormalizer`、`ScannerInputCoordinator`、`SuspendedCartStore`、`ReceiptPrintCoordinator`、`OrderManagementWindow`、`CustomerDisplayWindow`、`PosDisplayState`。
- 其它已有模块入口：`GoodsManagementWindow`、`InventoryManagementWindow`、`StoreConfigWindow`、`BackupOperationService`。

---

## 5. 构建、测试、发布与运行验证结果

| 验证项 | 实际执行命令 / 范围 | 结果 |
| --- | --- | --- |
| Release 编译 | `dotnet build NexPOS.sln -c Release -m:1 --no-restore` | **通过（0 警告 0 错误）** |
| 全量自动化测试 | `dotnet test NexPOS.sln -c Release --no-build --filter "Category!=RealBackup"`（排除需本地真实备份的 `RealBackup` 专项） | **174 / 174 全部通过**（`NexPOS.Domain.Tests` 72、`NexPOS.Desktop.Tests` 53 [含新增 6 项 R3.0 UI/导航/分页/焦点/资源测试]、`NexPOS.IntegrationTests` 49 [含新增 1 项 R3.0 独立后台会话端到端集成测试]） |
| `win-x64` 自包含发布 | `dotnet publish src/NexPOS.Desktop/NexPOS.Desktop.csproj -c Release -r win-x64 --self-contained true -o D:\30_Data\WanxiangPOS-Dev\test\r30-nexpos-publish` | **通过**，生成 `NexPOS.exe` |
| 隔离环境启动冒烟 | `NexPOS.exe --data-dir D:\30_Data\WanxiangPOS-Dev\test\r30-smoke-20261221 --smoke-exit ...` | **通过（退出码 0）**：`journal_mode=wal`、`synchronous=2`、迁移 `20261203083000_P3MemberCouponOrderRef`、`SchedulerRunning=true`、`BlockedBySingleInstance=false` |
| R3.0 真实窗口渲染与会话隔离验证 | `NexPOS.exe --data-dir D:\30_Data\WanxiangPOS-Dev\test\r30-smoke-20261221 --capture-r30 D:\30_Data\WanxiangPOS-Dev\test\r30-captures-20261221` | **通过（退出码 0）**：成功渲染并捕获登录页、收银台、后台会员档案样板页 3 张实际截图；实测 `AdminClearedAfterExit=true`、`CashierStillIntact=true` |

---

## 6. R3.0 性能测试基线（实测记录）

- **测试环境**：Windows 11 IoT 企业版 LTSC（Build 26100）、Intel Core i7-8700 @ 3.20GHz、16 GB RAM、DPI 缩放 `100%`（ScaleX=1.0, ScaleY=1.0）。
- **构建与数据条件**：`Release` / `win-x64` 自包含发布包 `D:\30_Data\WanxiangPOS-Dev\test\r30-nexpos-publish\NexPOS.exe`；隔离空测试库（3 条示例会员）；冷启动首次进入登录页。

| 指标项 | 初步建议目标 | R3.0 实测值 | 状态说明 |
| --- | --- | --- | --- |
| 冷启动至登录界面可操作 | 3 秒以内 | **2,386 ms** | 达标（含数据库初始化核验与登录窗口渲染） |
| 登录至收银台可操作 | 2 秒以内 | **532 ms** | 达标（含 PBKDF2 校验与收银台初始化） |
| 已加载管理页面切换 | 200ms 以内 | **120 ms** | 达标（会员档案 ↔ 商品管理页面切换均值） |
| 空闲内存占用 | 尽量控制在 150MB 以内 | **173.5 MB**（WorkingSet） | 高于 150MB 建议参考值（实测点位包含登录+收银+后台工作台+截图位图缓冲，后续 R3.x 持续观察与优化） |
| 本地商品条码查询 | 100ms 以内 | **未测试** | 留待 R3.5 结合实际商品库规模实测 |
| 普通购物车试算 | 100ms 以内 | **未测试** | 留待 R3.5 结合实际商品库规模实测（含全表读取优化） |
| 常规本地订单结算（不含支付与打印） | 500ms 以内 | **未测试** | 留待 R3.5 完整业务链路实测 |

---

## 7. 可运行应用路径、安全测试启动方式与运行截图

### 7.1 可运行程序路径与隔离启动命令

- **自包含发布程序**：`D:\30_Data\WanxiangPOS-Dev\test\r30-nexpos-publish\NexPOS.exe`
- **推荐安全测试启动命令（严格隔离测试库，不触碰生产库）**：

```powershell
& "D:\30_Data\WanxiangPOS-Dev\test\r30-nexpos-publish\NexPOS.exe" --data-dir "D:\30_Data\WanxiangPOS-Dev\test\r30-manual-uat"
```

- **初始测试管理员账号**：`admin` / `Admin@12345`（首次登录须按提示修改初始密码）。

### 7.2 实际运行截图（均由 `r30-nexpos-publish\NexPOS.exe` 真实渲染捕获）

- 登录页：`D:\30_Data\WanxiangPOS-Dev\test\r30-captures-20261221\01-login.png`
- 收银台主窗口：`D:\30_Data\WanxiangPOS-Dev\test\r30-captures-20261221\02-pos-checkout.png`
- 后台工作台（会员档案样板页）：`D:\30_Data\WanxiangPOS-Dev\test\r30-captures-20261221\03-admin-member-profile.png`

---

## 8. R3.0 人工验收清单（待用户实际操作确认）

> 以下条目须由用户实际运行软件并验收确认，开发 AI 不代替标记通过。

- [ ] 软件能够正常启动及退出。
- [ ] 登录页配色及布局符合要求。
- [ ] 登录成功后直接进入收银台。
- [ ] 收银台保留原有核心布局及操作习惯。
- [ ] 后台二次登录正常。
- [ ] 后台管理员权限与收银员权限隔离。
- [ ] 退出后台后释放管理员会话。
- [ ] 返回收银台后保留正常购物车状态及扫码焦点。
- [ ] 左侧多级导航正常展开、折叠及切换。
- [ ] 后台工作区及公共样式符合要求。
- [ ] 会员档案样板页查询、表格、分页、编辑界面及反馈符合要求。
- [ ] 未保存修改离开页面时能够得到确认。
- [ ] 公共组件视觉风格一致。
- [ ] 不同窗口尺寸及 DPI 下关键操作可达。
- [ ] 页面切换及窗口操作无明显卡顿。

---

## 9. 已知遗留问题与待确认事项

1. **内存占用实测 173.5 MB**：多窗口与截图位图缓冲同时驻留时高于 150MB 初步建议参考，待用户实机体验并在后续阶段持续优化。
2. **高 DPI（125%/150%/200%）与 1366×768 实机视觉复核**：本机自动化采集环境为 100% DPI，需用户在实机不同 DPI/窗口尺寸下进行人工验收。
3. **既有历史遗留项按规划保留至对应阶段**：收银试算全表读取优化（R3.5）、P3 普通收银与退款人工验收（R3.5）、`IPersistenceSession` 按域拆分（R3.6+）、复杂权益与充值红冲（R3.6）、`Category=RealBackup` 与实机外设联调（R4）、`POST_MIGRATION_FIX_CANDIDATES.md`（全部迁移完成后统一讨论）。
4. **R3.0 验收门禁（R2-006）**：等待用户实际运行 NexPOS 并提出 UI 调整意见；未经人工验收通过，不进入 R3.1，也不推送本轮新增 R2/R3.0 本地提交。
