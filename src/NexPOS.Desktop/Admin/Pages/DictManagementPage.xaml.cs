using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NexPOS.Application.Goods;
using NexPOS.Application.System;
using NexPOS.Desktop.Controls;
using NexPOS.Domain.Shared;

namespace NexPOS.Desktop.Admin.Pages;

public partial class DictManagementPage : UserControl, IAdminPage
{
    private readonly GoodsManagementService _goodsService;
    private readonly CurrentUserSession _session;
    private readonly List<DictGroupItem> _groups;
    private DictGroupItem? _selectedGroup;
    private List<DictEntryRow> _currentRows = [];

    public DictManagementPage(GoodsManagementService goodsService, CurrentUserSession session)
    {
        InitializeComponent();
        _goodsService = goodsService;
        _session = session;
        _groups =
        [
            new DictGroupItem("member_level", "品牌会员等级", "可维护", "与品牌定价策略及商品价格矩阵双向联动", true),
            new DictGroupItem("order_status", "销售订单状态", "系统内建", "PAID / PARTIAL_REFUNDED / REFUNDED 等状态映射", false),
            new DictGroupItem("pay_method", "收银支付渠道", "系统内建", "现金、会员余额及聚合扫码子渠道中文映射", false),
            new DictGroupItem("asset_log_type", "会员资产流水类型", "系统内建", "储值、消费、会员券、满减券与红冲类型", false),
            new DictGroupItem("inventory_doc_type", "库存单据类型", "系统内建", "采购入库、盘点、报损出库及销售退货单据", false)
        ];

        DictGroupList.ItemsSource = _groups;
        Loaded += (_, _) => { DictGroupList.SelectedIndex = 0; };
    }

    public string PageKey => AdminMenuTreeBuilder.KeySysDict;
    public bool HasUnsavedChanges => false;
    public string UnsavedChangesMessage => string.Empty;
    public void SaveState(AdminWorkspaceStateStore store) { }
    public void DisposePage() { }

    private async Task LoadCurrentGroupAsync()
    {
        if (_selectedGroup is null) return;
        DetailTitleText.Text = $"{_selectedGroup.Name}（{_selectedGroup.Code}）";
        AddItemBtn.Visibility = _selectedGroup.IsEditable ? Visibility.Visible : Visibility.Collapsed;

        try
        {
            if (_selectedGroup.Code == "member_level")
            {
                List<MemberLevelView> levels;
                using (_session.BeginAdminScope())
                {
                    levels = await _goodsService.ListMemberLevelsAsync();
                }

                _currentRows = levels.Select(x => new DictEntryRow
                {
                    Code = x.LevelCode,
                    DisplayName = x.DisplayName,
                    SortOrder = x.SortOrder,
                    StatusText = x.Enabled ? "启用" : "停用",
                    ToggleText = x.Enabled ? "停用" : "启用",
                    ActionVisibility = Visibility.Visible,
                    MemberLevel = x
                }).ToList();
            }
            else
            {
                _currentRows = BuildBuiltinDictEntries(_selectedGroup.Code);
            }

            ApplyFilter();
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"加载字典详情失败：{ex.Message}");
        }
    }

    private void ApplyFilter()
    {
        var kw = SearchBox.Text.Trim();
        var filtered = string.IsNullOrWhiteSpace(kw)
            ? _currentRows
            : _currentRows.Where(x =>
                x.Code.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                x.DisplayName.Contains(kw, StringComparison.OrdinalIgnoreCase)).ToList();
        DictItemsGrid.ItemsSource = filtered;
    }

    private async void OnAddItemClick(object sender, RoutedEventArgs e)
    {
        if (_selectedGroup?.IsEditable != true) return;
        var editor = new MemberLevelEditorWindow(null) { Owner = Window.GetWindow(this) };
        if (editor.ShowDialog() != true) return;
        await ExecuteAsync(() => _goodsService.UpsertMemberLevelAsync(editor.Request), $"已新增会员等级「{editor.Request.DisplayName}」。");
    }

    private async void OnEditItemClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: DictEntryRow { MemberLevel: { } level } })
        {
            await EditLevelAsync(level);
        }
    }

    private async void OnGridDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DictItemsGrid.SelectedItem is DictEntryRow { MemberLevel: { } level })
        {
            await EditLevelAsync(level);
        }
    }

    private async Task EditLevelAsync(MemberLevelView level)
    {
        var editor = new MemberLevelEditorWindow(level) { Owner = Window.GetWindow(this) };
        if (editor.ShowDialog() != true) return;
        await ExecuteAsync(() => _goodsService.UpsertMemberLevelAsync(editor.Request), $"已更新会员等级「{editor.Request.DisplayName}」。");
    }

    private async void OnToggleItemClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: DictEntryRow { MemberLevel: { } level } }) return;
        var next = !level.Enabled;
        await ExecuteAsync(() => _goodsService.SetMemberLevelEnabledAsync(level.Id, next),
            next ? $"已启用会员等级「{level.DisplayName}」。" : $"已停用会员等级「{level.DisplayName}」。");
    }

    private async void OnDeleteItemClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: DictEntryRow { MemberLevel: { } level } }) return;
        if (!NebulaConfirmDialog.Confirm(Window.GetWindow(this), "删除会员等级",
                $"确定要删除会员等级「{level.DisplayName}（{level.LevelCode}）」吗？\n\n若已被品牌开放或商品价格矩阵引用，系统将自动拦截。",
                confirmText: "确认删除", isDanger: true))
        {
            return;
        }

        await ExecuteAsync(() => _goodsService.RemoveMemberLevelAsync(level.Id), $"已删除会员等级「{level.DisplayName}」。");
    }

    private async Task ExecuteAsync(Func<Task> action, string successMsg)
    {
        try
        {
            using (_session.BeginAdminScope())
            {
                await action();
            }

            FeedbackBar.Show(FeedbackLevel.Success, successMsg);
            await LoadCurrentGroupAsync();
        }
        catch (BusinessException ex)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, ex.Message);
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"操作失败：{ex.Message}");
        }
    }

    private static List<DictEntryRow> BuildBuiltinDictEntries(string code) => code switch
    {
        "order_status" =>
        [
            ReadOnlyRow("PAID", "已支付", 1),
            ReadOnlyRow("PARTIAL_REFUNDED", "部分退款", 2),
            ReadOnlyRow("REFUNDED", "已全额退款", 3),
            ReadOnlyRow("CANCELLED", "已撤销", 4)
        ],
        "pay_method" =>
        [
            ReadOnlyRow("CASH", "现金收银", 1),
            ReadOnlyRow("BALANCE", "会员余额", 2),
            ReadOnlyRow("WECHAT", "微信支付", 3),
            ReadOnlyRow("ALIPAY", "支付宝", 4),
            ReadOnlyRow("NONGXIN", "农信扫码", 5),
            ReadOnlyRow("ABC", "农行扫码", 6),
            ReadOnlyRow("WEIDIAN", "微店支付", 7)
        ],
        "asset_log_type" =>
        [
            ReadOnlyRow("BALANCE", "会员储值余额", 1),
            ReadOnlyRow("GIFT", "会员券", 2),
            ReadOnlyRow("VOUCHER", "满减券", 3),
            ReadOnlyRow("CONSUME", "消费扣减", 4),
            ReadOnlyRow("REFUND", "退款/红冲回退", 5)
        ],
        "inventory_doc_type" =>
        [
            ReadOnlyRow("INBOUND", "采购入库单", 1),
            ReadOnlyRow("CHECK", "库存盘点单", 2),
            ReadOnlyRow("OUTBOUND", "报损/其他出库单", 3),
            ReadOnlyRow("SALE", "销售出库单", 4),
            ReadOnlyRow("RETURN", "售后退货入库单", 5)
        ],
        _ => []
    };

    private static DictEntryRow ReadOnlyRow(string code, string name, int sort) => new()
    {
        Code = code,
        DisplayName = name,
        SortOrder = sort,
        StatusText = "系统内建",
        ActionVisibility = Visibility.Collapsed
    };

    private void OnGroupSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DictGroupList.SelectedItem is DictGroupItem item)
        {
            _selectedGroup = item;
            SearchBox.Text = string.Empty;
            _ = LoadCurrentGroupAsync();
        }
    }

    private void OnSearchClick(object sender, RoutedEventArgs e) => ApplyFilter();
    private void OnSearchKeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) ApplyFilter(); }
    private void OnRefreshClick(object sender, RoutedEventArgs e) => _ = LoadCurrentGroupAsync();

    private sealed record DictGroupItem(string Code, string Name, string ModeTag, string Description, bool IsEditable);

    private sealed class DictEntryRow
    {
        public string Code { get; init; } = string.Empty;
        public string DisplayName { get; init; } = string.Empty;
        public int SortOrder { get; init; }
        public string StatusText { get; init; } = string.Empty;
        public string ToggleText { get; init; } = string.Empty;
        public Visibility ActionVisibility { get; init; } = Visibility.Collapsed;
        public MemberLevelView? MemberLevel { get; init; }
    }
}
