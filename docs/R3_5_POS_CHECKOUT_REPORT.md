# NexPOS — R3.5 前台 POS 收银台 1:1 终极收口阶段报告

- **阶段状态**：`R3_5_READY_FOR_USER_ACCEPTANCE`（待用户人工验收）
- **所属分支**：`dev`
- **对照契约**：[`docs/R3_5_POS_CHECKOUT_FINAL_MAPPING.md`](R3_5_POS_CHECKOUT_FINAL_MAPPING.md) / [`docs/MIGRATION_CONTRACT.md`](MIGRATION_CONTRACT.md) §9.15
- **实机隔离库**：`D:\30_Data\WanxiangPOS-Dev\test\nexpos-uat`（默认账号 `admin` / `123`）
- **自包含发布路径**：`D:\30_Data\WanxiangPOS-Dev\test\nexpos-publish\NexPOS.exe`

---

## 一、本轮 1:1 收口交付清单（8 项核心缺陷与能力闭环）

| 序号 | 交付项 | 对应原版行为与实现摘要 |
|---|---|---|
| 1 | 根治收款崩溃与大数量卡顿 | 移除 `CheckoutDialog.xaml` 未定义资源 `DefaultFont` 导致的崩溃；`PosCashierService.BuildTrialAsync` 将全表 `ListProductsAsync()` 替换为按购物车商品 ID 定向查询 `FindProductsByIdsAsync()`，消除大数量试算卡顿 |
| 2 | 底部控制台压缩与一键挂单 | 底部控制台高度压缩至 `158px`，左侧会员资产卡上下留白对称；点击「挂单」无需弹窗确认，直接写入挂单并弹出非阻塞提示（`FeedbackBar`） |
| 3 | 购物篮表格 1:1 补齐 | 商品名与 `满减` 标签同行右对齐展示；库存不足时行内红色提示 `库存不足：现有 X，已选 Y` 并在操作列就地提供「补货」按钮；数量列升级为 `- / 文本框 / +` 步进器并完善空格键焦点保护 |
| 4 | 会员价格矩阵与品牌价券联动 | 修正 `CartRow.MemberPrice` / `CouponAmount` 原为 `init` 只读导致绑会员后不刷新的缺陷；服务端 `BuildTrialAsync` 严格按品牌 `CouponEnabled`（D-021）约束单品券额，试算结果实时回写购物车并同步客显 |
| 5 | 混合收银工作站 1:1 重构 | 购物车界面按空格键直接呼出 `CheckoutDialog`；左侧展示会员资产卡、可用满减券下拉选择器（联动 `MarketingCouponService`）与升级计划开关；右侧展示玫红 `最终应收`、三路混合支付（现金/余额/聚合扫码）、动态 `paySubTag` 渠道标签（来源 `sys_dict_detail`）、整单优惠 `- / +` 与免收会员券开关；底部 `确认收款 [空格]` / `取消(Esc)` |
| 6 | 销售单查询与审计中心 1:1 重构 | 新增 `PosSalesOrderWindow`，支持 `今天 / 近3天 / 近7天 / 近1个月` 快捷筛选、汇总胶囊、左侧单据流、右侧 8 项财务核算等式、实付资金组成、商品明细行内「退货」、「补打小票」与「整单退款」 |
| 7 | 顶部 6 大快捷入口全接线 | `销售单`（`PosSalesOrderWindow`）、`交接班`（`ShiftHandoverPage`）、`新增会员`（`MemberEditorWindow`）、`会员充值`（`MemberRechargeWindow`）、`权益办理`（`MemberBenefitPage`）、`极速补货`（`QuickRestockDialog`）全部接入真实业务服务并自动刷新前台库存/会员资产 |
| 8 | 客显副屏实时状态机联动 | 购物车变动与绑会员时同步推送结构化 `DisplayCartLineItem`、脱敏会员名与 `DisplayMode` 至 `PosDisplayState`，与 R3.9 14 寸横屏客显状态机无缝联动 |

---

## 二、主要文件变更

- **Application 层**
  - `src/NexPOS.Application/Pos/PosCashierService.cs`：定向按 ID 查询商品、`CouponEnabled` 品牌双轨守卫、`vip` 标记
  - `src/NexPOS.Application/Pos/PosDtos.cs`、`src/NexPOS.Application/Pos/OrderQueryService.cs`：扩展 `OrderHeaderView` 8 项财务核算字段与会员手机号
- **Desktop 层**
  - `src/NexPOS.Desktop/Pos/CartRow.cs`：可观察 `MemberPrice` / `CouponAmount`、库存不足状态计算、`GoodsSummary`
  - `src/NexPOS.Desktop/Pos/CheckoutDialog.xaml` & `.xaml.cs`：1:1 混合收银工作站
  - `src/NexPOS.Desktop/Pos/PosSalesOrderWindow.xaml` & `.xaml.cs`：1:1 销售单查询与审计中心
  - `src/NexPOS.Desktop/Pos/QuickRestockDialog.xaml` & `.xaml.cs`：极速补货弹窗
  - `src/NexPOS.Desktop/Pos/PosCheckoutWindow.xaml` & `.xaml.cs`、`src/NexPOS.Desktop/App.xaml.cs`：主收银台 1:1 升级、顶部 6 入口全接线、空格收款、客显实时同步

---

## 三、构建、测试与实机冒烟结果

| 检查项 | 命令 / 方式 | 结果 |
|---|---|---|
| Release 编译 | `dotnet build NexPOS.sln -c Release -m:1 --no-restore` | 通过（0 警告，0 错误） |
| 全量自动化测试 | `dotnet test NexPOS.sln -c Release --no-build --filter "Category!=RealBackup"` | **192 / 192 通过**（72 Domain + 58 Desktop + 62 Integration） |
| `win-x64` 自包含发布 | `dotnet publish src\NexPOS.Desktop\NexPOS.Desktop.csproj -c Release -r win-x64 --self-contained true` | 通过，输出至 `D:\30_Data\WanxiangPOS-Dev\test\nexpos-publish\NexPOS.exe` |
| 实机截图冒烟 | `NexPOS.exe --data-dir <scratch> --capture-r30 <shots>` | `ExitCode=0`，30 张实机页面截图全部生成，`02-pos-checkout.png` 视觉核验通过，`LoginToPosMs=480ms` |

---

## 四、人工验收清单（待用户实机核验）

- [ ] **大数量与加减步进**：扫码或添加商品后，输入较大数量（如 50/100）或点击 `- / +` 步进器，响应流畅无卡顿；库存不足时行内显示红色缺货提示且操作列出现「补货」按钮。
- [ ] **极速补货**：点击行内「补货」或顶部「极速补货」入库后，前台购物篮库存实时刷新，缺货警示消失。
- [ ] **会员价格矩阵**：绑定会员（如持有品牌会员等级与余额/会员券/满减券）后，购物篮自动刷新对应「会员价」与「会员券」，且未开价+券双轨的品牌券额为 `0.00`；底部会员卡上下边距对称、控制台高度紧凑。
- [ ] **一键挂单与取回**：点击「挂单」无需二次确认直接挂单并出现顶部浮动提示；再次点击可取回挂单。
- [ ] **空格呼出混合收银工作站**：在购物界面按「空格键」直接打开「混合收银工作站」（不崩溃），可选择满减券、调整整单优惠、勾选免收会员券、组合填写现金/余额/聚合扫码及渠道子标签，按空格或点击「确认收款」顺利完成结算。
- [ ] **销售单查询与退货**：点击顶部「销售单」，切换 `今天 / 近3天 / 近7天 / 近1个月`，核对右侧 8 项核算等式与实付组成，测试单品退货、补打小票与整单退款。
- [ ] **顶部其余 4 个快捷入口**：依次点击「交接班」「新增会员」「会员充值」「权益办理」，均可正常弹窗操作并返回收银台恢复扫码焦点。
- [ ] **客显副屏联动**：开启客显副屏后，加购、绑会员、结算时客显实时切换加购态/收款码态/待机轮播。

---

## 五、首轮人工验收反馈 7 项 1:1 补齐记录（2026-12-25）

1. **数量步进器长按连发**：`- / +` 升级为 `RepeatButton`（`Delay=350ms, Interval=65ms`），按住鼠标左键可连续快速增减数量。
2. **「已省/券扣」1:1 口径修正**：严格对齐原版 `BottomConsole.vue`，仅统计本单实际需扣减的会员券资产总额（`trial.ActualCouponDeduct`），不再把零售价与会员价差额混入。
3. **取回挂单弹窗 UI 统一与全弹窗 Esc 退出**：重构 `RetrieveSuspendedDialog` 为星云蓝紫统一卡片列表（支持双击/回车取回、Esc 退出）；为收银台全部弹窗及模态托管窗口补齐按 `Esc` 键退出。
4. **全局空格收款 + 空白失焦 + 混合收银台 1:1 补齐**：
   - 收银台任意位置（含数量框、空白处、按钮，仅排除在扫码框输入非空搜索词）按「空格键」均直接提交数量并呼出「混合收银工作站」；点击购物车空白区域自动归还扫码焦点。
   - 混合收银台统一星云蓝紫圆角胶囊样式，补齐满减券使用张数步进与会员券不足拦截守卫。
   - `SystemDictService.GetActiveOrderedAsync` 按后台字典 `Sort / Id` 顺序输出 `paySubTag`，聚合扫码渠道标签顺序与后台完全一致。
   - 组合支付严格按原版 `CheckoutModal.handlePaymentChange` 自动分配：修改现金或会员余额时，剩余差额自动回填至「聚合扫码」，会员余额超限时自动限制为最大可用余额。
5. **顶部「极速补货」联动后台采购入库**：点击顶部「极速补货」直接打开完整多品采购入库页（`InventoryDocPage(Inbound)`），退出后前台库存实时刷新；购物篮行内「补货」继续保留单品缺货一键补货。
6. **扫码候选列表 1:1 复刻原版样式与键盘导航**：浮层扩宽至 `540px`，左列加粗商品名+灰字条码，右列红字单价+绿/红库存圆角徽章；支持键盘上下键滚动高亮、单击/双击/回车快速加购、Esc 关闭。
