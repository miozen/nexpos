# R3.1 阶段报告 — 登录认证与后台权限（路径 A：复用及复验）

> **报告日期**：2026-12-22  
> **所属分支**：`feature/ui-first-migration`  
> **当前状态**：`R3_1_READY_FOR_USER_ACCEPTANCE`（等待用户人工验收 A/B，未经确认不进入 R3.2）  
> **关联决策**：`docs/DECISIONS.md`（D-017 / D-018 / D-019 / D-030）、`docs/NexPOS-R2-DECISIONS-PLAN.md`、`docs/MIGRATION_CONTRACT.md` 第 7 节

---

## 1. R3.0 收口与 R3.1 范围核对

- **R3.0 已正式收口**：用户已确认 R3.0 全局 UI 框架并通过验收，本轮已将 R2/R3.0 本地提交（`a671d23..d290c07`）推送至 `origin/feature/ui-first-migration`。
- **R3.1 业务范围（路径 A：复用及复验）**：
  - 复用既有 `AuthenticationService`、`UserManagementService`、`RoleManagementService`、`CurrentUserSession`、`PermissionCatalog` 与 P2.1 持久化迁移（无数据库结构变更）。
  - 对照 `docs/ui截图/用户管理.png` 与 `docs/ui截图/角色管理.png`，将独立旧弹窗改造整合进后台管理工作台单一工作区（`UserManagementPage`、`RoleManagementPage`），并统一 `UserEditorWindow`、`RoleEditorWindow`、`PasswordResetWindow`、`ChangePasswordWindow` 为星云蓝紫主题。
  - 所有后台操作严格在 `CurrentUserSession.BeginAdminScope()` 独立管理员作用域下执行，不污染收银台收银员会话。

---

## 2. 本轮实际完成内容

1. **后台用户管理工作区页**（`src/NexPOS.Desktop/Admin/Pages/UserManagementPage.xaml(.cs)`）：
   - 筛选区：支持按 `账号/姓名` 模糊搜索与 `全部状态 / 仅启用 / 仅停用` 过滤，支持回车查询与一键重置。
   - 操作栏：`新增`、`修改`、`停用 / 启用`、`重置密码`、`刷新`，严格按独立管理员 `user.view` / `user.edit` / `user.reset_password` 权限控制可用性。
   - 表格与分页：复用虚拟化 `AppDataGrid` 与 `PaginationBar`（默认 50 条/页，支持 20/50/100/200），接入 `StateOverlay` 与 `FeedbackBanner`，并在 `AdminWorkspaceStateStore` 中保留会话内筛选与分页状态。
2. **后台角色与权限管理工作区页**（`src/NexPOS.Desktop/Admin/Pages/RoleManagementPage.xaml(.cs)`）：
   - 筛选区：支持按 `角色编码`、`名称/描述`、`状态` 搜索与重置。
   - 左侧角色列表 + 分页，右侧权限分配面板：展示 `PermissionCatalog` 全部权限项，提供 `全选`、`清空`、`保存权限` 操作；内置 `ADMIN` 角色始终展示全部权限且不可编辑/停用/删除（D-017）。
   - **未保存修改保护（UI-015）**：修改任意自定义角色权限未保存时，切换角色、切换后台页面或关闭后台工作台均弹出确认提示。
3. **管理员本人改密与统一星云弹窗**：
   - 后台工作台顶部栏新增「修改密码」入口（在独立管理员作用域内调用 `ChangePasswordWindow`）。
   - 统一 `UserEditorWindow.xaml`、`RoleEditorWindow.xaml`、`PasswordResetWindow.xaml`、`ChangePasswordWindow.xaml` 为星云蓝紫样式。
   - 在 `AdminWorkbenchWindow.xaml.cs` 中将 `sys-user` / `sys-role` 导航正式切换至 `UserManagementPage` / `RoleManagementPage`。

---

## 3. 验证与测试结果

| 验证项 | 执行方式 | 结果 |
| --- | --- | --- |
| Release 编译 | `dotnet build NexPOS.sln -c Release -m:1 --no-restore` | **通过（0 警告 0 错误）** |
| 全量自动化测试 | `dotnet test NexPOS.sln -c Release --no-build --filter "Category!=RealBackup"` | **177 / 177 全部通过**（Domain 72 / Desktop 55 [新增 `R31AuthAndPermissionsTests` 2 项] / Integration 50 [新增 `R31AuthAndAdminScopeTests` 独立后台作用域权限与保护端到端测试]） |
| `win-x64` 自包含发布 | `dotnet publish ... -o D:\30_Data\WanxiangPOS-Dev\test\r31-nexpos-publish` | **通过** |
| 隔离启动冒烟与实机截图 | `--smoke-exit` + `--capture-r30`（数据目录 `D:\30_Data\WanxiangPOS-Dev\test\r31-smoke-20261222`） | **通过（退出码 0）**，实机渲染截图位于 `D:\30_Data\WanxiangPOS-Dev\test\r31-captures-20261222\`（含 `04-admin-users.png`、`05-admin-roles.png`） |

---

## 4. 安全隔离运行方式与 R3.1 人工验收清单（待用户确认）

- **安全测试启动命令**：
  ```powershell
  & "D:\30_Data\WanxiangPOS-Dev\test\r31-nexpos-publish\NexPOS.exe" --data-dir "D:\30_Data\WanxiangPOS-Dev\test\r31-manual-uat"
  ```
- **人工验收清单**：
  - [ ] 首次登录 `admin` / `Admin@12345` 强制改密正常，支持 D-019 1～128 位任意非空白密码，改密后直接进入收银台。
  - [ ] 收银台「切换」可安全切回登录页；错误密码/停用账号登录被拒绝。
  - [ ] 收银台「后台管理」二次认证可使用不同账号登录，退出后台立即释放管理员会话且不改变原收银员身份。
  - [ ] 后台「系统管理 → 用户管理」查询、状态筛选、重置、新增员工、修改员工、停用/启用、重置密码（强制下次改密）及内置 `admin` 保护正常。
  - [ ] 后台「系统管理 → 角色管理」查询、新增/修改/启停/删除角色、内置 `ADMIN` 只读保护、自定义角色权限勾选保存正常。
  - [ ] 修改自定义角色权限未保存时，切换角色、切换页面或退出后台均弹出未保存确认。
  - [ ] 仅授予部分权限（如仅 `user.view`）的账号进入后台后，菜单、按钮状态与后端越权拦截完全一致。
  - [ ] 后台顶部「修改密码」可正常修改当前管理员密码，退出后使用新密码可重新认证。
