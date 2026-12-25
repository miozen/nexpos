using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using NexPOS.Application.Inventory;
using NexPOS.Application.System;
using NexPOS.Desktop.Controls;
using NexPOS.Desktop.Inventory;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;

namespace NexPOS.Desktop.Admin.Pages;

public enum InventoryDocMode
{
    Inbound,
    Check,
    Outbound
}

/// <summary>
/// R3.4 库存单据操作页（采购入库 / 库存盘点 / 报损出库），复用 SmartGoodsSelector、InventoryConfirmWindow 与 InventoryManagementService。
/// </summary>
public partial class InventoryDocPage : UserControl, IAdminPage
{
    private readonly InventoryDocMode _mode;
    private readonly InventoryManagementService _inventoryService;
    private readonly CurrentUserSession _session;
    private readonly bool _useCashierSession;

    private readonly ObservableCollection<InboundRow> _inboundRows = [];
    private readonly ObservableCollection<CheckRow> _checkRows = [];
    private readonly ObservableCollection<OutboundRow> _outboundRows = [];

    public InventoryDocPage(
        InventoryDocMode mode,
        InventoryManagementService inventoryService,
        CurrentUserSession session,
        bool useCashierSession = false)
    {
        InitializeComponent();
        _mode = mode;
        _inventoryService = inventoryService;
        _session = session;
        _useCashierSession = useCashierSession;

        GoodsSelector.SearchAsync = async (kw, ct) =>
        {
            using var _ = _useCashierSession ? null : _session.BeginAdminScope();
            return await _inventoryService.SearchGoodsAsync(kw, ct);
        };
        GoodsSelector.GoodsSelected += OnGoodsSelected;
        GoodsSelector.Notification += (_, msg) => FeedbackBar.Show(FeedbackLevel.Warning, msg, autoHide: true);

        ConfigureMode();
        Loaded += (_, _) => ApplyPermissions();
    }

    public string PageKey => _mode switch
    {
        InventoryDocMode.Inbound => AdminMenuTreeBuilder.KeyStockInbound,
        InventoryDocMode.Check => AdminMenuTreeBuilder.KeyStockCheck,
        _ => AdminMenuTreeBuilder.KeyStockOutbound
    };

    public bool HasUnsavedChanges => RowCount > 0;

    public string UnsavedChangesMessage => "当前单据清单尚未提交，离开将清空已选商品，确定离开吗？";

    public void SaveState(AdminWorkspaceStateStore store)
    {
    }

    public void DisposePage()
    {
        GoodsSelector.GoodsSelected -= OnGoodsSelected;
    }

    private bool CanEdit => _useCashierSession
        ? _session.HasPermission(PermissionCatalog.GoodsEdit)
        : _session.HasAdminPermission(PermissionCatalog.GoodsEdit);

    private int RowCount => _mode switch
    {
        InventoryDocMode.Inbound => _inboundRows.Count,
        InventoryDocMode.Check => _checkRows.Count,
        _ => _outboundRows.Count
    };

    private void ConfigureMode()
    {
        switch (_mode)
        {
            case InventoryDocMode.Inbound:
                InboundGrid.Visibility = Visibility.Visible;
                InboundGrid.ItemsSource = _inboundRows;
                SubmitButton.Content = "提交采购入库";
                ModeHintText.Text = "入库后自动按加权移动平均（WMA）更新商品成本均价";
                RemarkLabel.Text = "入库备注";
                break;
            case InventoryDocMode.Check:
                CheckGrid.Visibility = Visibility.Visible;
                CheckGrid.ItemsSource = _checkRows;
                SubmitButton.Content = "提交盘点单";
                ModeHintText.Text = "录入货架实盘数，系统自动计算盘盈/盘亏差额并写入流水";
                RemarkLabel.Text = "盘点备注";
                break;
            case InventoryDocMode.Outbound:
                OutboundGrid.Visibility = Visibility.Visible;
                OutboundGrid.ItemsSource = _outboundRows;
                SubmitButton.Content = "提交报损出库";
                SubmitButton.Style = TryFindResource("DangerButton") as Style ?? SubmitButton.Style;
                ModeHintText.Text = "报损出库采用防负库存保护，请务必填写报损原因";
                RemarkLabel.Text = "报损原因 *";
                break;
        }

        UpdateSummaryAndEmpty();
    }

    private void ApplyPermissions()
    {
        SubmitButton.IsEnabled = ClearButton.IsEnabled = GoodsSelector.IsEnabled = CanEdit;
    }

    private void OnGoodsSelected(object? sender, GoodsPickView goods)
    {
        if (!CanEdit)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, "当前账号没有编辑库存的权限。", autoHide: true);
            return;
        }

        switch (_mode)
        {
            case InventoryDocMode.Inbound:
                var existingIn = _inboundRows.FirstOrDefault(x => x.GoodsId == goods.Id);
                if (existingIn is not null)
                {
                    existingIn.Qty += 1;
                }
                else
                {
                    var row = new InboundRow(goods);
                    row.PropertyChanged += OnRowPropertyChanged;
                    _inboundRows.Add(row);
                    Reindex(_inboundRows);
                }
                break;

            case InventoryDocMode.Check:
                if (_checkRows.Any(x => x.GoodsId == goods.Id))
                {
                    FeedbackBar.Show(FeedbackLevel.Info, $"商品「{goods.Name}」已在盘点清单中。", autoHide: true);
                }
                else
                {
                    var row = new CheckRow(goods);
                    row.PropertyChanged += OnRowPropertyChanged;
                    _checkRows.Add(row);
                    Reindex(_checkRows);
                }
                break;

            case InventoryDocMode.Outbound:
                if (goods.Stock <= 0m)
                {
                    FeedbackBar.Show(FeedbackLevel.Warning, $"商品「{goods.Name}」当前库存为 0，无法报损出库。", autoHide: true);
                    return;
                }

                var existingOut = _outboundRows.FirstOrDefault(x => x.GoodsId == goods.Id);
                if (existingOut is not null)
                {
                    existingOut.Qty += 1;
                }
                else
                {
                    var row = new OutboundRow(goods);
                    row.PropertyChanged += OnRowPropertyChanged;
                    _outboundRows.Add(row);
                    Reindex(_outboundRows);
                }
                break;
        }

        GoodsSelector.Reset();
        UpdateSummaryAndEmpty();
    }

    private void OnRowPropertyChanged(object? sender, PropertyChangedEventArgs e) => UpdateSummaryAndEmpty();

    /// <summary>
    /// 批量录单键盘优化：在数量/单价输入框按回车后，自动跳转到下一行同列输入框并全选；
    /// 已在最后一行时，跳到下方备注/报损原因框，实现全程免鼠标键盘连录。
    /// </summary>
    private void OnCellTextBoxPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || sender is not TextBox currentBox)
        {
            return;
        }

        e.Handled = true;
        var tag = currentBox.Tag as string;
        var grid = FindAncestor<DataGrid>(currentBox);
        var currentRow = FindAncestor<DataGridRow>(currentBox);
        if (grid is null || currentRow is null || string.IsNullOrEmpty(tag))
        {
            return;
        }

        var rowIndex = grid.ItemContainerGenerator.IndexFromContainer(currentRow);
        var nextIndex = rowIndex + 1;
        if (nextIndex >= grid.Items.Count)
        {
            RemarkBox.Focus();
            RemarkBox.SelectAll();
            return;
        }

        grid.SelectedIndex = nextIndex;
        grid.ScrollIntoView(grid.Items[nextIndex]);
        grid.UpdateLayout();

        Dispatcher.BeginInvoke(() =>
        {
            if (grid.ItemContainerGenerator.ContainerFromIndex(nextIndex) is DataGridRow nextRow)
            {
                var nextBox = FindDescendantTextBoxByTag(nextRow, tag);
                if (nextBox is not null)
                {
                    nextBox.Focus();
                    nextBox.SelectAll();
                }
            }
        });
    }

    private static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current is not null)
        {
            if (current is T match) return match;
            current = VisualTreeHelper.GetParent(current);
        }

        return null;
    }

    private static TextBox? FindDescendantTextBoxByTag(DependencyObject parent, string tag)
    {
        var count = VisualTreeHelper.GetChildrenCount(parent);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is TextBox tb && string.Equals(tb.Tag as string, tag, StringComparison.Ordinal))
            {
                return tb;
            }

            var nested = FindDescendantTextBoxByTag(child, tag);
            if (nested is not null) return nested;
        }

        return null;
    }

    private void OnRemoveRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn) return;
        switch (btn.DataContext)
        {
            case InboundRow r:
                r.PropertyChanged -= OnRowPropertyChanged;
                _inboundRows.Remove(r);
                Reindex(_inboundRows);
                break;
            case CheckRow r:
                r.PropertyChanged -= OnRowPropertyChanged;
                _checkRows.Remove(r);
                Reindex(_checkRows);
                break;
            case OutboundRow r:
                r.PropertyChanged -= OnRowPropertyChanged;
                _outboundRows.Remove(r);
                Reindex(_outboundRows);
                break;
        }

        UpdateSummaryAndEmpty();
    }

    private void OnClearClick(object sender, RoutedEventArgs e)
    {
        if (RowCount == 0) return;
        ClearAllRows();
        FeedbackBar.Show(FeedbackLevel.Info, "已清空当前单据清单。", autoHide: true);
    }

    private async void OnSubmitClick(object sender, RoutedEventArgs e)
    {
        if (RowCount == 0)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, "请先通过上方搜索框添加商品到清单。", autoHide: true);
            return;
        }

        var remark = RemarkBox.Text.Trim();
        if (_mode == InventoryDocMode.Outbound && string.IsNullOrWhiteSpace(remark))
        {
            FeedbackBar.Show(FeedbackLevel.Warning, "请务必填写报损原因（如：过期、破损），方便日后查账。", autoHide: true);
            RemarkBox.Focus();
            return;
        }

        var confirmMsg = _mode switch
        {
            InventoryDocMode.Inbound => $"确认提交本次采购入库单？共 {_inboundRows.Count} 个品种，合计 {_inboundRows.Sum(x => x.Qty)} 件，总金额 ¥{_inboundRows.Sum(x => x.SubTotal):N2}。",
            InventoryDocMode.Check => $"确认提交本次库存盘点单？共 {_checkRows.Count} 个品种，系统将按实盘数覆盖账面库存并记入盘点流水。",
            _ => $"确认提交本次报损出库单？共 {_outboundRows.Count} 个品种，合计报损 {_outboundRows.Sum(x => x.Qty)} 件，报损金额 ¥{_outboundRows.Sum(x => x.SubTotal):N2}。"
        };

        var confirm = new InventoryConfirmWindow(
            "确认提交",
            confirmMsg,
            okText: "确认提交",
            cancelText: "取消",
            danger: _mode == InventoryDocMode.Outbound)
        {
            Owner = Window.GetWindow(this)
        };
        if (confirm.ShowDialog() != true) return;

        SubmitButton.IsEnabled = false;
        try
        {
            string docNo;
            using (_useCashierSession ? null : _session.BeginAdminScope())
            {
                docNo = _mode switch
                {
                    InventoryDocMode.Inbound => await _inventoryService.InboundAsync(
                        new CreateInboundRequest(
                            _inboundRows.Select(x => new InventoryLineInput(x.GoodsId, x.Qty, x.Price)).ToList(),
                            remark)),
                    InventoryDocMode.Check => await _inventoryService.CheckAsync(
                        new CreateCheckRequest(
                            _checkRows.Select(x => new InventoryLineInput(x.GoodsId, x.Qty, 0m)).ToList(),
                            remark)),
                    _ => await _inventoryService.OutboundAsync(
                        new CreateOutboundRequest(
                            _outboundRows.Select(x => new InventoryLineInput(x.GoodsId, x.Qty, x.Price)).ToList(),
                            remark))
                };
            }

            ClearAllRows();
            RemarkBox.Text = string.Empty;
            FeedbackBar.Show(FeedbackLevel.Success, $"单据提交成功，单号：{docNo}", autoHide: true);
        }
        catch (BusinessException ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, ex.Message);
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"提交失败：{ex.Message}");
        }
        finally
        {
            SubmitButton.IsEnabled = CanEdit;
        }
    }

    private void ClearAllRows()
    {
        foreach (var r in _inboundRows) r.PropertyChanged -= OnRowPropertyChanged;
        foreach (var r in _checkRows) r.PropertyChanged -= OnRowPropertyChanged;
        foreach (var r in _outboundRows) r.PropertyChanged -= OnRowPropertyChanged;
        _inboundRows.Clear();
        _checkRows.Clear();
        _outboundRows.Clear();
        UpdateSummaryAndEmpty();
    }

    private void UpdateSummaryAndEmpty()
    {
        SummaryText.Text = _mode switch
        {
            InventoryDocMode.Inbound => $"品种：{_inboundRows.Count}    总数量：{_inboundRows.Sum(x => x.Qty)}    总金额：¥{_inboundRows.Sum(x => x.SubTotal):N2}",
            InventoryDocMode.Check => $"品种：{_checkRows.Count}    盘盈：+{_checkRows.Where(x => x.Difference > 0).Sum(x => x.Difference)}    盘亏：{_checkRows.Where(x => x.Difference < 0).Sum(x => x.Difference)}",
            _ => $"品种：{_outboundRows.Count}    报损总数：{_outboundRows.Sum(x => x.Qty)}    报损总额：¥{_outboundRows.Sum(x => x.SubTotal):N2}"
        };

        if (RowCount == 0)
        {
            var title = _mode switch
            {
                InventoryDocMode.Inbound => "采购入库清单为空",
                InventoryDocMode.Check => "库存盘点清单为空",
                _ => "报损出库清单为空"
            };
            GridStateOverlay.ShowEmpty(title, "请在上方搜索或扫码商品加入清单。");
        }
        else
        {
            GridStateOverlay.Hide();
        }
    }

    private static void Reindex<T>(ObservableCollection<T> rows) where T : ObservableRow
    {
        for (var i = 0; i < rows.Count; i++)
        {
            rows[i].Index = i + 1;
        }
    }
}
