using System.Windows;
using System.Windows.Controls;
using NexPOS.Application.Goods;
using NexPOS.Application.Members;
using NexPOS.Application.System;
using NexPOS.Desktop.Controls;
using NexPOS.Desktop.Members;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;

namespace NexPOS.Desktop.Admin.Pages;

public partial class MemberBenefitPage : UserControl, IAdminPage
{
    private readonly MemberAssetBenefitService _assetService;
    private readonly MemberManagementService _memberService;
    private readonly GoodsManagementService _goodsService;
    private readonly CurrentUserSession _session;
    private readonly AdminWorkspaceStateStore _stateStore;

    public MemberBenefitPage(
        MemberAssetBenefitService assetService,
        MemberManagementService memberService,
        GoodsManagementService goodsService,
        CurrentUserSession session,
        AdminWorkspaceStateStore stateStore)
    {
        InitializeComponent();
        _assetService = assetService;
        _memberService = memberService;
        _goodsService = goodsService;
        _session = session;
        _stateStore = stateStore;

        KeywordBox.SearchSubmitted += () => _ = LoadCurrentTabAsync();
        KeywordBox.Cleared += () => _ = LoadCurrentTabAsync();

        Loaded += async (_, _) =>
        {
            PrimaryActionButton.IsEnabled = CanEdit;
            await LoadCurrentTabAsync();
        };
    }

    public string PageKey => AdminMenuTreeBuilder.KeyMemberBenefits;
    public bool HasUnsavedChanges => false;
    public string UnsavedChangesMessage => string.Empty;
    public void SaveState(AdminWorkspaceStateStore store) { }
    public void DisposePage() { }

    private bool CanEdit => _session.HasAdminPermission(PermissionCatalog.MemberEdit) || _session.HasAdminPermission(PermissionCatalog.MemberAdd);
    private string? SelectedStatus => ((StatusFilterCombo.SelectedItem as ComboBoxItem)?.Tag as string) is { Length: > 0 } s ? s : null;

    private async Task LoadCurrentTabAsync()
    {
        if (!IsLoaded) return;
        var kw = KeywordBox.Text.Trim();
        var status = SelectedStatus;

        try
        {
            using (_session.BeginAdminScope())
            {
                switch (BenefitTabControl.SelectedIndex)
                {
                    case 0:
                        QtyOverlay.ShowLoading("正在加载数量权益...");
                        var qRights = await _assetService.ListQuantityRightsAsync(kw, null, null, status);
                        QtyRightsGrid.ItemsSource = qRights;
                        if (qRights.Count == 0) QtyOverlay.ShowEmpty("暂无数量权益", "点击「新增」为会员办理品牌数量权益。");
                        else QtyOverlay.Hide();

                        var qPickups = await _assetService.ListQuantityPickupsAsync();
                        QtyPickupsGrid.ItemsSource = qPickups.Select(x => new QtyPickupRow(x)).ToList();
                        break;

                    case 1:
                        AmtOverlay.ShowLoading("正在加载金额权益...");
                        var aRights = await _assetService.ListAmountRightsAsync(kw, null, null, status);
                        AmtRightsGrid.ItemsSource = aRights;
                        if (aRights.Count == 0) AmtOverlay.ShowEmpty("暂无金额权益", "点击「新增」为会员办理品牌金额权益包。");
                        else AmtOverlay.Hide();

                        var aPickups = await _assetService.ListAmountPickupsAsync();
                        AmtPickupsGrid.ItemsSource = aPickups;
                        break;

                    default:
                        TargetOverlay.ShowLoading("正在加载目标升级计划...");
                        var plans = await _assetService.ListTargetPlansAsync(kw, null, null, status);
                        TargetPlansGrid.ItemsSource = plans.Select(x => new TargetPlanRow(x)).ToList();
                        if (plans.Count == 0) TargetOverlay.ShowEmpty("暂无目标升级计划", "点击「新增」为会员开通累计消费升级计划。");
                        else TargetOverlay.Hide();
                        break;
                }
            }
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"加载权益数据失败：{ex.Message}");
        }
    }

    private void OnTabChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || !ReferenceEquals(e.Source, BenefitTabControl)) return;
        _ = LoadCurrentTabAsync();
    }

    private void OnFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        _ = LoadCurrentTabAsync();
    }

    private void OnSearchClick(object sender, RoutedEventArgs e) => _ = LoadCurrentTabAsync();
    private void OnRefreshClick(object sender, RoutedEventArgs e) => _ = LoadCurrentTabAsync();

    private void OnPrimaryActionClick(object sender, RoutedEventArgs e)
    {
        var kind = BenefitTabControl.SelectedIndex switch
        {
            0 => MemberBenefitActionKind.PurchaseQuantity,
            1 => MemberBenefitActionKind.PurchaseAmount,
            _ => MemberBenefitActionKind.CreateTargetPlan
        };

        var win = new MemberBenefitActionWindow(kind, _assetService, _memberService, _goodsService, _session)
        {
            Owner = Window.GetWindow(this)
        };
        if (win.ShowDialog() == true)
        {
            FeedbackBar.Show(FeedbackLevel.Success, win.ResultMessage ?? "办理成功。");
            _ = LoadCurrentTabAsync();
        }
    }

    private async void OnQtyRightSelected(object sender, SelectionChangedEventArgs e)
    {
        if (QtyRightsGrid.SelectedItem is MemberQuantityRightDto dto)
        {
            using (_session.BeginAdminScope())
            {
                var pickups = await _assetService.ListQuantityPickupsAsync(dto.Id);
                QtyPickupsGrid.ItemsSource = pickups.Select(x => new QtyPickupRow(x)).ToList();
            }
        }
    }

    private async void OnAmtRightSelected(object sender, SelectionChangedEventArgs e)
    {
        if (AmtRightsGrid.SelectedItem is MemberAmountRightDto dto)
        {
            using (_session.BeginAdminScope())
            {
                AmtPickupsGrid.ItemsSource = await _assetService.ListAmountPickupsAsync(dto.Id);
            }
        }
    }

    private void OnQtyPickupClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: MemberQuantityRightDto right }) return;
        var win = new MemberBenefitActionWindow(
            MemberBenefitActionKind.PickupQuantity, _assetService, _memberService, _goodsService, _session,
            targetRecordId: right.Id, fixedBrandId: right.BrandId,
            headerTitle: $"{right.MemberName} · {right.TierName}",
            headerSub: $"品牌：{right.BrandName} · 当前剩余：{right.RemainingQty:0.##} 件")
        {
            Owner = Window.GetWindow(this)
        };
        if (win.ShowDialog() == true)
        {
            FeedbackBar.Show(FeedbackLevel.Success, win.ResultMessage ?? "提货成功。");
            _ = LoadCurrentTabAsync();
        }
    }

    private async void OnQtyCancelClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: MemberQuantityRightDto right }) return;
        if (MessageBox.Show($"确定作废【{right.MemberName} - {right.TierName}】的数量权益吗？", "作废确认", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        try
        {
            using (_session.BeginAdminScope())
            {
                await _assetService.CancelQuantityRightAsync(right.Id, "管理员作废");
            }
            FeedbackBar.Show(FeedbackLevel.Success, "已作废该数量权益。");
            await LoadCurrentTabAsync();
        }
        catch (BusinessException ex) { FeedbackBar.Show(FeedbackLevel.Error, ex.Message); }
    }

    private async void OnQtyReturnPickupClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: QtyPickupRow row }) return;
        if (row.Source.ReturnableQuantity <= 0m)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, "该提货单已全部退回，无可退数量。");
            return;
        }

        if (MessageBox.Show($"确定退回提货单【{row.PickupNo}】的 {row.Source.ReturnableQuantity:0.##} 件【{row.GoodsName}】吗？\n退回后将同步回补商品库存与会员权益余量。",
            "提货退回确认", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        try
        {
            using (_session.BeginAdminScope())
            {
                await _assetService.ReturnQuantityPickupAsync(new ReturnQuantityPickupRequest(row.Source.Id, row.Source.ReturnableQuantity, "后台退回", null));
            }
            FeedbackBar.Show(FeedbackLevel.Success, $"提货单【{row.PickupNo}】退回成功，库存与权益已同步回补。");
            await LoadCurrentTabAsync();
        }
        catch (BusinessException ex) { FeedbackBar.Show(FeedbackLevel.Error, ex.Message); }
    }

    private void OnAmtPickupClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: MemberAmountRightDto right }) return;
        var win = new MemberBenefitActionWindow(
            MemberBenefitActionKind.PickupAmount, _assetService, _memberService, _goodsService, _session,
            targetRecordId: right.Id, fixedBrandId: right.BrandId,
            headerTitle: $"{right.MemberName} · {right.PackageName}",
            headerSub: $"品牌：{right.BrandName} · 剩余额度：¥{right.RemainingAmount:0.00}（超额部分自动计算补差）")
        {
            Owner = Window.GetWindow(this)
        };
        if (win.ShowDialog() == true)
        {
            FeedbackBar.Show(FeedbackLevel.Success, win.ResultMessage ?? "提货成功。");
            _ = LoadCurrentTabAsync();
        }
    }

    private async void OnAmtCancelClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: MemberAmountRightDto right }) return;
        if (MessageBox.Show($"确定作废【{right.MemberName} - {right.PackageName}】的金额权益包吗？", "作废确认", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        try
        {
            using (_session.BeginAdminScope())
            {
                await _assetService.CancelAmountRightAsync(right.Id, "管理员作废");
            }
            FeedbackBar.Show(FeedbackLevel.Success, "已作废该金额权益包。");
            await LoadCurrentTabAsync();
        }
        catch (BusinessException ex) { FeedbackBar.Show(FeedbackLevel.Error, ex.Message); }
    }

    private async void OnAmtRefundPickupClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: MemberAmountPickupDto pickup }) return;
        if (MessageBox.Show($"确定整单退回金额权益提货单【{pickup.PickupNo}】吗？\n将返还权益额度 ¥{pickup.DeductedRightAmount:0.00} 并回补商品库存。",
            "整单退回确认", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        try
        {
            using (_session.BeginAdminScope())
            {
                await _assetService.RefundAmountPickupAsync(pickup.Id, "后台整单退回");
            }
            FeedbackBar.Show(FeedbackLevel.Success, $"金额权益提货单【{pickup.PickupNo}】已全额退回。");
            await LoadCurrentTabAsync();
        }
        catch (BusinessException ex) { FeedbackBar.Show(FeedbackLevel.Error, ex.Message); }
    }

    private void OnTargetContributeClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: TargetPlanRow row }) return;
        var win = new MemberBenefitActionWindow(
            MemberBenefitActionKind.RecordTargetContribution, _assetService, _memberService, _goodsService, _session,
            targetRecordId: row.Source.Id,
            headerTitle: $"{row.MemberName} · {row.PlanName}",
            headerSub: $"当前累计：¥{row.CurrentAmount:0.00} / 目标：¥{row.TargetAmount:0.00}（达标自动晋升 {row.UpgradeLevelName}）")
        {
            Owner = Window.GetWindow(this)
        };
        if (win.ShowDialog() == true)
        {
            FeedbackBar.Show(FeedbackLevel.Success, win.ResultMessage ?? "进度已录入。");
            _ = LoadCurrentTabAsync();
        }
    }

    private async void OnTargetCancelClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: TargetPlanRow row }) return;
        if (MessageBox.Show($"确定作废【{row.MemberName} - {row.PlanName}】的升级计划吗？", "作废确认", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        try
        {
            using (_session.BeginAdminScope())
            {
                await _assetService.CancelTargetPlanAsync(row.Source.Id, "管理员作废");
            }
            FeedbackBar.Show(FeedbackLevel.Success, "已作废该升级计划。");
            await LoadCurrentTabAsync();
        }
        catch (BusinessException ex) { FeedbackBar.Show(FeedbackLevel.Error, ex.Message); }
    }

    private sealed class QtyPickupRow
    {
        public QtyPickupRow(MemberQuantityPickupDto source) => Source = source;
        public MemberQuantityPickupDto Source { get; }
        public string PickupNo => Source.PickupNo;
        public string MemberName => Source.MemberName;
        public string GoodsName => Source.GoodsName;
        public decimal Quantity => Source.Quantity;
        public decimal ReturnedQuantity => Source.ReturnedQuantity;
        public string StatusText => Source.StatusText;
        public string CreateTimeText => Source.CreateTime.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
    }

    private sealed class TargetPlanRow
    {
        public TargetPlanRow(MemberTargetPlanDto source) => Source = source;
        public MemberTargetPlanDto Source { get; }
        public string MemberName => Source.MemberName;
        public string MemberPhone => Source.MemberPhone;
        public string BrandName => Source.BrandName;
        public string PlanName => Source.PlanName;
        public decimal TargetAmount => Source.TargetAmount;
        public decimal CurrentAmount => Source.CurrentAmount;
        public string ProgressText => $"{Source.ProgressPercent:0.#}%";
        public string UpgradeLevelName => Source.UpgradeLevelName;
        public string StatusText => Source.StatusText;
    }
}
