# NexPOS — R3.9 系统管理、备份与恢复阶段交付报告

- **阶段状态**：`R3_9_READY_FOR_USER_ACCEPTANCE`
- **完成日期**：2026-12-24
- **适用分支**：`dev`（本地提交，待人工验收通过后推送）
- **决策依据**：`docs/R3_9_SYSTEM_BACKUP_MAPPING.md`、`docs/MIGRATION_CONTRACT.md` §9.14、**D-033 / D-035**

---

## 一、本轮实施范围与核心交付

### 1. 经营策略 1:1 增量迁移与联动
- **领域实体与迁移**：在 `BusinessStrategy` 追加旧版 `sys_strategy` 全部 7 项决策看板核心算法参数（`TrafficOrderThreshold`、`TrafficValueThreshold`、`TurnoverLeadTime`、`TurnoverTargetDays`、`DeadStockDays`、`WeeklyAnalysisDays`、`MonthlyAnalysisDays`），新增轻量级向后兼容增量迁移 `20261224103500_R39BusinessStrategyAlgorithmParams`（定点整型列对齐 `moneyConverter` 既有精度规范，旧库自动平滑升级）。
- **实时联动**：`FinanceAnalyticsService.GetTrafficAnalysisAsync` 与 `GetTideAnalysisAsync` 已接入 `BusinessStrategy` 参数，保存后立即影响客流闲时窗口判定与潮汐历史采样天数。

### 2. 数据灾备服务扩展（`BackupOperationService` + `BackupService`）
- 保持 `WanxiangPOS` 备份归档格式与 SHA-256 校验清单完全兼容，新增权限受控的 `ListLocalBackups()`（同时展示常规热备与 `PreRestore` 保护快照）、`VerifyBackupAsync()`、`ExportBackupCopyAsync()` 与 `RestoreBackupAsync()`（统一复用 `PermissionCatalog.BackupCreate` 权限码，恢复前强制自动生成 `PreRestore` 回退点）。

### 3. 6 个内嵌后台工作区页面（1:1 业务补齐，替换全部原占位页/弹窗）
1. **权限管理**（`PermissionCatalogPage` + `SysPermissionEditorWindow`）：1:1 复刻旧版 `sys_permission` 树形资源权限管理，支持 **目录（DIR）/ 菜单（MENU）/ 按钮（BUTTON）** 全量增删改查、级联删除子节点确认、按名称/编码模糊搜索、按资源类型筛选，支持双击行编辑与右键菜单（新增下级节点/编辑/删除）。
2. **字典管理**（`DictManagementPage` + `SysDictEditorWindow` + `SysDictDetailEditorWindow`）：1:1 复刻旧版 `sys_dict` + `sys_dict_detail` 真实可维护双栏字典表（保留清晰双栏布局），预置 `pos_payment_method`（支付方式）、`paySubTag`（支付子标签）、`memberType`（会员类型/品牌会员等级）、`goodsStatus`、`orderStatus`、`permissionType`，用户可免改源码自由增删改与隐藏/排序；其中维护 `memberType` 时自动与 `member_level` 双向联动并保留品牌/价格矩阵删除守卫，左右栏均支持双击编辑与右键菜单。
3. **客显副屏配置**（`CustomerDisplayConfigPage`）：1:1 复刻旧版全部 5 项业务能力——**启用客显系统驱动总开关**、**海报轮播间隔（3~60 秒）**、**底部滚动公告标语**、**门店海报素材库**（本地选图自动拷贝至隔离 `assets/display/posters/` 并纳入热备）、**待机轮播列表（排期顺序）**、**收款码资产映射与默认展示**（新增通道/渠道名/上传收款码图/设为默认/删除），右侧提供休眠/待机/购物/结算实时预览（真实渲染上传的海报与收款码图片）。
4. **小票打印配置**（`PrintConfigPage`）：1:1 复刻左侧打印/钱箱开关与抬头/欢迎语/电话/地址/留言、按订单号测试打印与手动测试开钱箱，右侧提供 **58mm 热敏小票实时排版预览**。
5. **经营策略与门店**（`StrategyAndStorePage`）：三段式卡片整合「门店基础档案」「决策看板核心算法参数（旧版 7 项）」与「系统自动化运行策略」，支持未保存修改离开确认。
6. **数据备份与恢复**（`BackupRestorePage`）：顶部「一键全量在线热备」与「系统数据恢复（高危）」双卡、中部本地备份归档列表（支持校验 / 导出副本 / 恢复此包 / 打开备份目录），底部暗色灾备引擎执行日志控制台。

---

## 二、验证与实机截图结果

- **增量迁移**：`20261224103500_R39BusinessStrategyAlgorithmParams` + `20261224112000_R39DictPermissionAndDisplayFull`（`WanxiangDbContextModelSnapshot` 零待处理差异，旧库平滑升级）。
- **Release 全量构建**：`dotnet build NexPOS.sln -c Release -m:1 --no-restore` → **0 警告 / 0 错误**。
- **全量自动化测试**：`dotnet test NexPOS.sln -c Release --no-build --filter "Category!=RealBackup"` → **192/192 全部通过**（Domain 72 / Desktop 58 / Integration 62，`R39SystemAndBackupTests` 全覆盖 7 项策略联动、真实字典表与 `memberType` 双向联动、树形权限级联删除、客显 5 项完整配置及热备/校验/导出/安全恢复闭环）。
- **自包含发布与实机截图**：发布至 `D:\30_Data\WanxiangPOS-Dev\test\nexpos-publish\NexPOS.exe`，通过 `--capture-r30` 实机启动并抓取 `25-admin-dict.png`、`26-admin-print.png`、`27-admin-strategy.png`、`28-admin-backup.png`、`29-admin-permissions.png`、`30-admin-customer-display.png`（退出码 `0`），视觉核查均无截断、无崩溃。

---

## 三、R3.9 人工验收清单（待用户实测签字）

启动命令（账号 `admin`，密码 `123`）：
```powershell
D:\30_Data\WanxiangPOS-Dev\test\nexpos-publish\NexPOS.exe --data-dir "D:\30_Data\WanxiangPOS-Dev\test\nexpos-uat"
```

- [ ] **权限目录**：打开「系统管理 → 权限目录」，确认按模块列出所有白名单权限与已授权角色，模糊搜索正常。
- [ ] **字典管理（与品牌管理联动）**：打开「系统管理 → 字典管理」，确认「品牌会员等级」显示现有会员等级，测试新增/编辑/启停/删除（已被品牌引用的等级应被拦截提示），并切至「商品管理 → 品牌」确认联动同步；切换查看 4 项系统内建字典中文映射。
- [ ] **客显副屏配置**：打开「系统管理 → 客显副屏配置」，修改欢迎语/满减门槛/模板/收款渠道，确认右侧「待机态 / 购物态 / 结算态」实时预览同步更新，保存后重新进入数据持久化；未保存离开时应弹窗确认。
- [ ] **小票打印配置**：打开「系统管理 → 小票打印配置」，修改抬头/欢迎语/电话/地址/底部留言，确认右侧 **58mm 小票实时预览** 同步更新；测试「保存配置」「测试打印」「测试开钱箱」（无默认打印机时应温和提示不崩溃）。
- [ ] **经营策略与门店**：打开「系统管理 → 经营策略与门店」，核对门店基础档案、7 项决策看板核心算法参数与自动化策略；修改某项阈值（如客流闲时产出阈值）并保存，切至「决策看板 → 客流时段分析」核验已生效。
- [ ] **数据备份与恢复**：打开「系统管理 → 数据备份与恢复」，点击「立即创建热备」，观察底部控制台日志与上方归档列表刷新；对生成的备份包测试「校验」与「导出副本」；点击「恢复此包」确认弹出高危二次确认框（测试可点取消或实际演练恢复，确认自动生成 `PreRestore` 保护快照）。
