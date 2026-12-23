# R3.2 阶段报告 — 全局统一模糊搜索契约（D-031）与商品资料域整合

> **报告日期**：2026-12-22  
> **所属分支**：`feature/ui-first-migration`  
> **当前状态**：`R3_2_READY_FOR_USER_ACCEPTANCE`（等待用户人工验收，未经确认不进入 R3.3）  
> **关联决策**：`docs/DECISIONS.md`（D-020 / D-021 / D-030 / **D-031**）、`docs/NexPOS-R2-DECISIONS-PLAN.md`（v1.1，新增 **UI-022**）

---

## 1. 全局统一模糊搜索契约落地（D-031 / UI-022）

- 已将用户确认的全局搜索规则正式写入 `docs/DECISIONS.md`（**D-031**）与 `docs/NexPOS-R2-DECISIONS-PLAN.md`（**UI-022**，v1.1）：
  - 所有后台业务列表页一律使用单一统一模糊搜索控件 `UnifiedSearchBox`（`src/NexPOS.Desktop/Controls/UnifiedSearchBox.xaml(.cs)`），支持占位提示、回车即搜、`Esc`/一键清空按钮，不再将编码、名称、描述、手机号、条码拆成多个独立文本框。
  - 仅对状态、品牌、分类等离散枚举保留下拉筛选。
- 已同步完成既有页面的 D-031 对齐：
  - `UserManagementPage`：单框模糊匹配登录账号 / 员工姓名。
  - `RoleManagementPage`：合并原编码与名称/描述双框为单框模糊匹配角色编码 / 角色名称 / 描述。
  - `MemberProfileSamplePage` + `MemberManagementService.ListMembersAsync`（`MemberQuery.Keyword`）：合并原三框为单框模糊匹配会员名称 / 手机号码 / 会员卡号（后端真实分页生效）。

---

## 2. R3.2 商品资料与价格矩阵整合成果（路径 A：复用及 UI 优化）

1. **商品管理页**（`src/NexPOS.Desktop/Admin/Pages/GoodsManagementPage.xaml(.cs)`，参考 `docs/ui截图/商品.png`）：
   - 左侧商品分类导航栏（支持分类过滤、按分类筛选商品、新增/编辑/删除分类）。
   - 右侧采用 `UnifiedSearchBox`（模糊匹配名称 / 条码 / 品牌 / 分类）+ 品牌下拉 + 状态下拉 + `PaginationBar`（默认 50 条/页）。
   - 完整复用 `ProductEditorWindow`（品牌置顶必填、开放等级动态价格矩阵、绿叶模式售价=会员价+券额双向联动钳制、切换品牌确认清空）与 `ComboEditorWindow`，全部回调均在 `CurrentUserSession.BeginAdminScope()` 独立管理员作用域内执行。
2. **品牌管理与会员等级字典页**（`src/NexPOS.Desktop/Admin/Pages/BrandManagementPage.xaml(.cs)`，参考 `docs/ui截图/品牌.png`）：
   - 左侧品牌档案与定价策略（统一模糊搜索名称 / 描述 / 开放等级、`价+券` 双轨开关与开放等级展示，复用 `BrandEditorWindow`）。
   - 右侧同步集成会员等级字典维护（D-021，复用 `MemberLevelEditorWindow`，保留引用删除保护）。
3. **套餐管理页**（`src/NexPOS.Desktop/Admin/Pages/ComboManagementPage.xaml(.cs)`，参考 `docs/ui截图/套餐管理.png`）：
   - 聚焦组合套餐商品列表，统一模糊搜索套餐条码 / 组合套餐名称 / 品牌 + 状态筛选，支持新增/修改套餐、配置组合子品与删除。
4. **后台导航接入**：在 `AdminWorkbenchWindow.xaml.cs` 中将 `商品管理 → 商品 / 品牌 / 套餐管理` 全部切换至新工作区页面，并在 `AdminWorkspaceStateStore` 中保留各页会话内搜索与分页状态。

---

## 3. 验证与测试结果

| 验证项 | 执行方式 | 结果 |
| --- | --- | --- |
| Release 编译 | `dotnet build NexPOS.sln -c Release -m:1 --no-restore` | **通过（0 警告 0 错误）** |
| 全量自动化测试 | `dotnet test NexPOS.sln -c Release --no-build --filter "Category!=RealBackup"` | **180 / 180 全部通过**（Domain 72 / Desktop 58 [新增 `R32GoodsAndUnifiedSearchTests` 3 项，并为 STA 测试类加 `[Collection("WpfSta")]` 消除并行竞态] / Integration 50） |
| `win-x64` 自包含发布 | `dotnet publish ... -o D:\30_Data\WanxiangPOS-Dev\test\r32-nexpos-publish` | **通过** |
| 隔离启动冒烟与实机截图 | `--smoke-exit` + `--capture-r30`（数据目录 `D:\30_Data\WanxiangPOS-Dev\test\r32-smoke-20261222`） | **通过（退出码 0）**；实机捕获全部 8 张截图（含 `05-admin-roles.png`、`06-admin-goods.png`、`07-admin-brands.png`、`08-admin-combos.png`）并修复了 `GoodsManagementPage` 初始化阶段下拉框提前触发事件的问题 |

---

## 4. 安全隔离运行方式与 R3.2 人工验收清单（待用户确认）

- **安全测试启动命令**：
  ```powershell
  & "D:\30_Data\WanxiangPOS-Dev\test\r32-nexpos-publish\NexPOS.exe" --data-dir "D:\30_Data\WanxiangPOS-Dev\test\r32-manual-uat"
  ```
- **人工验收清单**：
  - [ ] 用户管理、角色管理、会员档案、商品、品牌、套餐管理均已统一为单一模糊搜索框（D-031），支持回车即搜、清空与重置。
  - [ ] 「商品管理 → 品牌」：新增会员等级字典（如 `LY_HG`）与品牌（开启 `价+券` 并勾选开放等级），引用保护生效。
  - [ ] 「商品管理 → 商品」：左侧分类新增/过滤/编辑/删除正常；新增/修改商品时选品牌动态生成价格矩阵，绿叶模式售价/会员价/券额双向联动正确，切换品牌确认清空正常；商品上下架、删除正常。
  - [ ] 「商品管理 → 套餐管理」：新增组合套餐并配置组合子品正常，自引用/非正数量拦截正常。
  - [ ] 仅拥有 `goods.view` 权限的后台账号仅可查询不可修改/删除，无权限账号不显示商品管理菜单。

---

## 五、D-033 五项 UI 精简与联动收口（2026-12-22 实施）

按已确认的 `docs/DECISIONS.md`（D-033）与 `docs/UI_TERMINOLOGY_AND_CONTRACT.md`（C-04 / C-05 / C-09 / C-10），完成以下 5 项全局 UI 精简改造并通过验证：

1. **品牌管理回归单栏全宽表格 + 编辑弹窗内联动维护会员等级**：移除 `BrandManagementPage` 右侧品牌会员等级分栏；在 `BrandEditorWindow` 的「开放会员等级」区域新增 `+ 新增等级`（弹窗创建后自动刷新并勾选）与 `管理等级`（轻量弹窗 `MemberLevelManageWindow`，支持新增/编辑/启停/删除，与后续 R3.9 字典管理共用 `member_level` 表）。
2. **6 个后台页面顶部工具栏单行紧凑化 & 移除「重置」按钮**：`BrandManagementPage`、`GoodsManagementPage`、`ComboManagementPage`、`UserManagementPage`、`RoleManagementPage`、`MemberProfileSamplePage` 全部合并为单行工具栏，取消独立「重置」按钮（`UnifiedSearchBox` 内置 `×`/`Esc` 清空即重置）。
3. **统一「新增」按钮文案**：全部 6 个后台页面的新增按钮统一使用简洁的「新增」。
4. **自定义白底圆角 `AppComboBox` 模板**：在 `Themes/Controls.xaml` 重写 `AppComboBox` 模板（`#FFFFFF` 白底、`#E2E8F0` 细边框、`CornerRadius="5"`、`#667EEA` 悬停/聚焦、圆角下拉弹层），并应用于 `PaginationBar` 每页条数选择器与所有列表页筛选下拉。
5. **智能自动显隐 `PaginationBar`**：当 `TotalPages <= 1` 时自动折叠隐藏（`Visibility.Collapsed`），数据超出一页需分页时（`TotalPages > 1`）自动显示完整分页条与当前页码，并已补充 STA 自动化断言覆盖。

### D-033 补充人工验收项

- [ ] 品牌管理为单栏全宽表格；点击「新增」或行内「编辑」打开品牌弹窗后，可在「开放会员等级」区直接点 `+ 新增等级`（保存后自动刷新并勾选）或 `管理等级` 维护等级启停与名称。
- [ ] 商品、品牌、套餐、用户、角色、会员档案 6 个页面的搜索栏与「新增」「刷新」合并在同一行，无独立「重置」按钮；搜索框点 `×` 或按 `Esc` 可直接清空并恢复列表。
- [ ] 全部筛选下拉框与分页每页条数下拉框均为白底圆角星云风格，无 Windows 原生灰底直角框。
- [ ] 数据不超过 1 页时底部分页条自动隐藏；数据超过 1 页时底部分页条自动显示并可正常翻页。

---

## 六、D-034 商品页样板升级与全局交互契约落地（2026-12-23）

1. **商品页防截断与窄分类栏（C-14）**：左侧商品分类栏收窄至 `165 DIP`，商品名称列设 `Width="*"` + `MinWidth="160"` + 悬停 `ToolTip`，在 1366 宽度下名称不再被截断。
2. **全后台 6 页双击编辑 + 星云右键快捷菜单（C-11）**：通过 `DataGridRowInteractions` 统一落地到商品、品牌、套餐、用户、角色、会员 6 个列表页。
3. **弹窗控件与按钮全局星云统一 + Tab 聚焦全选（C-12 / C-13）**：`AppTextBox` / `AppPasswordBox` 升级为 `34 DIP` 白底圆角且默认 Tab 切入自动全选；重构 `ProductEditorWindow`（双列紧凑布局、品牌/分类同行 `[+]` 联动新建、进价/零售价/单位/规格/描述全部独立拆分、补齐「库存」字段并按 D-024 写 `MANUAL` 流水），同步统一 `CategoryEditorWindow`、`ComboEditorWindow`、`MemberEditorWindow` 视觉。

### D-034 复验检查项

- [ ] 商品列表「商品名称」显示完整不截断，悬停长名称有提示；左侧分类栏紧凑不挤占表格。
- [ ] 在商品/品牌/套餐/用户/角色/会员任意列表页，双击数据行可直接打开编辑弹窗，右键数据行自动选中并弹出对应权限的快捷菜单。
- [ ] 打开商品编辑弹窗：品牌与分类同行且右侧均有 `[+]` 按钮（新建后自动回选并联动价格矩阵/外部列表）；进价、零售价、库存、单位、规格、描述独立成框；所有输入框/下拉框均为 34 DIP 白底圆角且文字垂直居中左对齐；按 `Tab` 键切换输入框时内容自动全选；底部取消/保存按钮圆角统一。
- [ ] 在商品编辑弹窗修改库存并保存后，库存数值更新且自动写入 `MANUAL` 流水（组合套餐勾选时库存框只读）。
