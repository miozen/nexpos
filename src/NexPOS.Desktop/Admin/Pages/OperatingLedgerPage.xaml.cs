using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using NexPOS.Application.Finance;
using NexPOS.Application.System;
using NexPOS.Desktop.Controls;
using NexPOS.Desktop.Inventory;
using NexPOS.Domain.Finance;

namespace NexPOS.Desktop.Admin.Pages;

public partial class OperatingLedgerPage : UserControl, IAdminPage
{
    private readonly OperatingLedgerService _ledger;
    private readonly CurrentUserSession _session;
    private OperatingLedgerSummaryDto? _summary;
    private List<OperatingCategoryDto> _categories = [];

    public OperatingLedgerPage(OperatingLedgerService ledger, CurrentUserSession session)
    {
        InitializeComponent();
        _ledger = ledger;
        _session = session;
        StartDatePicker.SelectedDate = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        EndDatePicker.SelectedDate = DateTime.Today;
        GridStateOverlay.RetryRequested += () => _ = LoadAsync();
        Loaded += async (_, _) => await LoadAsync();
    }

    public string PageKey => AdminMenuTreeBuilder.KeyOperatingLedger;
    public bool HasUnsavedChanges => false;
    public string UnsavedChangesMessage => string.Empty;
    public void SaveState(AdminWorkspaceStateStore store) { }
    public void DisposePage() { }

    private async Task LoadAsync()
    {
        var start = StartDatePicker.SelectedDate ?? new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        var end = EndDatePicker.SelectedDate ?? DateTime.Today;
        var dir = (DirectionFilterCombo.SelectedItem as ComboBoxItem)?.Tag as string;

        GridStateOverlay.ShowLoading("正在加载经营收支流水...");
        try
        {
            using (_session.BeginAdminScope())
            {
                _categories = await _ledger.ListCategoriesAsync();
                _summary = await _ledger.QueryEntriesAsync(start, end, string.IsNullOrWhiteSpace(dir) ? null : dir);
            }

            KpiIncomeText.Text = $"¥{_summary.OtherIncome:N2}";
            KpiExpenseText.Text = $"¥{_summary.OperatingExpense:N2}";
            KpiNetText.Text = _summary.NetOtherOperating >= 0m
                ? $"+¥{_summary.NetOtherOperating:N2}"
                : $"-¥{Math.Abs(_summary.NetOtherOperating):N2}";

            var incomeBrush = new SolidColorBrush(Color.FromRgb(5, 150, 105));
            var expenseBrush = new SolidColorBrush(Color.FromRgb(220, 38, 38));
            incomeBrush.Freeze();
            expenseBrush.Freeze();

            EntriesGrid.ItemsSource = _summary.Entries.Select(x => new EntryRow(
                x,
                x.BusinessDate.ToString("yyyy-MM-dd"),
                x.Direction == OperatingCategory.DirectionIncome ? "经营收入" : "经营费用",
                x.CategoryName,
                x.Summary,
                x.Direction == OperatingCategory.DirectionIncome ? $"+¥{x.Amount:N2}" : $"-¥{x.Amount:N2}",
                x.Direction == OperatingCategory.DirectionIncome ? incomeBrush : expenseBrush,
                x.PayMethod,
                x.OperatorName,
                x.Remark ?? string.Empty)).ToList();

            if (_summary.Entries.Count == 0)
                GridStateOverlay.ShowEmpty("暂无经营收支记录", "点击右上角「+ 新增收支」登记房租、水电、工资等日常经营收支。");
            else
                GridStateOverlay.Hide();
        }
        catch (Exception ex)
        {
            GridStateOverlay.ShowError("加载失败", ex.Message, showRetry: true);
            FeedbackBar.Show(FeedbackLevel.Error, ex.Message);
        }
    }

    private void OnAddClick(object sender, RoutedEventArgs e) => OpenEntryDialog(null);

    private void OnEditRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is EntryRow row)
        {
            OpenEntryDialog(row.Source);
        }
    }

    private async void OnDeleteRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not EntryRow row) return;
        var ok = NebulaConfirmDialog.Confirm(
            Window.GetWindow(this),
            "删除经营收支记录",
            $"确定删除「{row.DateText} {row.CategoryName} — {row.Summary}（{row.AmountText}）」吗？",
            confirmText: "确认删除",
            isDanger: true);
        if (!ok) return;

        try
        {
            using (_session.BeginAdminScope())
            {
                await _ledger.DeleteEntryAsync(row.Source.Id);
            }
            FeedbackBar.Show(FeedbackLevel.Success, "已删除经营收支记录。");
            await LoadAsync();
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"删除失败：{ex.Message}");
        }
    }

    private async void OnCopyPrevFixedClick(object sender, RoutedEventArgs e)
    {
        var anchor = StartDatePicker.SelectedDate ?? DateTime.Today;
        var targetLabel = $"{anchor:yyyy年MM月}";
        var ok = NebulaConfirmDialog.Confirm(
            Window.GetWindow(this),
            "复制上月固定费用",
            $"将从上月复制已标记为「月度固定费用」（如房租物业、人工工资、水电通信）的支出记录到 {targetLabel}，已存在的同分类费用会自动跳过。是否继续？",
            confirmText: "确认复制");
        if (!ok) return;

        try
        {
            int count;
            using (_session.BeginAdminScope())
            {
                count = await _ledger.CopyPreviousMonthFixedExpensesAsync(anchor);
            }
            if (count > 0)
            {
                FeedbackBar.Show(FeedbackLevel.Success, $"已成功复制 {count} 条上月固定费用到 {targetLabel}，您可直接点击「编辑」微调金额。");
                await LoadAsync();
            }
            else
            {
                FeedbackBar.Show(FeedbackLevel.Info, $"上月无新的可复制固定费用（或 {targetLabel} 同分类费用均已登记）。");
            }
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"复制失败：{ex.Message}");
        }
    }

    private void OpenEntryDialog(OperatingEntryDto? existing)
    {
        var win = new Window
        {
            Title = existing is null ? "新增经营收支" : "编辑经营收支",
            Width = 460,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = Window.GetWindow(this),
            Background = (Brush)FindResource("AdminBackgroundBrush")
        };

        var card = new Border { Style = (Style)FindResource("SurfaceCard"), Margin = new Thickness(16), Padding = new Thickness(20) };
        var stack = new StackPanel();

        var dirCombo = new ComboBox { Style = (Style)FindResource("AppComboBox"), Height = 36, Margin = new Thickness(0, 4, 0, 10) };
        dirCombo.Items.Add(new ComboBoxItem { Content = "经营费用（支出）", Tag = OperatingCategory.DirectionExpense });
        dirCombo.Items.Add(new ComboBoxItem { Content = "其他经营收入", Tag = OperatingCategory.DirectionIncome });
        dirCombo.SelectedIndex = existing?.Direction == OperatingCategory.DirectionIncome ? 1 : 0;

        var catCombo = new ComboBox { Style = (Style)FindResource("AppComboBox"), Height = 36, DisplayMemberPath = "Name", Margin = new Thickness(0, 4, 0, 10) };
        void BindCategories(string dir, long? selectId)
        {
            var list = _categories.Where(c => c.Enabled && c.Direction == dir).ToList();
            catCombo.ItemsSource = list;
            if (selectId.HasValue)
                catCombo.SelectedItem = list.FirstOrDefault(c => c.Id == selectId.Value) ?? list.FirstOrDefault();
            else
                catCombo.SelectedIndex = list.Count > 0 ? 0 : -1;
        }
        BindCategories(existing?.Direction ?? OperatingCategory.DirectionExpense, existing?.CategoryId);
        dirCombo.SelectionChanged += (_, _) =>
        {
            var dir = (dirCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? OperatingCategory.DirectionExpense;
            BindCategories(dir, null);
        };

        var datePicker = new DatePicker { Style = (Style)FindResource("AppDatePicker"), SelectedDate = existing?.BusinessDate ?? DateTime.Today, Margin = new Thickness(0, 4, 0, 10) };
        var amountBox = new TextBox { Style = (Style)FindResource("AppTextBox"), Height = 36, Text = existing is not null ? existing.Amount.ToString("0.00") : string.Empty, Margin = new Thickness(0, 4, 0, 10) };
        var payCombo = new ComboBox { Style = (Style)FindResource("AppComboBox"), IsEditable = true, Height = 36, Margin = new Thickness(0, 4, 0, 10) };
        foreach (var p in new[] { "微信转账", "支付宝", "银行卡/网银", "现金", "其他" }) payCombo.Items.Add(p);
        payCombo.Text = existing?.PayMethod ?? "微信转账";

        var summaryBox = new TextBox { Style = (Style)FindResource("AppTextBox"), Height = 36, Text = existing?.Summary ?? string.Empty, Margin = new Thickness(0, 4, 0, 10) };
        var remarkBox = new TextBox { Style = (Style)FindResource("AppTextBox"), Height = 58, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Text = existing?.Remark ?? string.Empty, Margin = new Thickness(0, 4, 0, 12) };
        var errText = new TextBlock { Foreground = (Brush)FindResource("DangerBrush"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };

        void AddField(string label, UIElement ctrl)
        {
            stack.Children.Add(new TextBlock { Text = label, Style = (Style)FindResource("FieldLabelText") });
            stack.Children.Add(ctrl);
        }

        AddField("收支类型", dirCombo);
        AddField("收支分类", catCombo);
        AddField("业务日期", datePicker);
        AddField("金额（元）", amountBox);
        AddField("支付方式", payCombo);
        AddField("摘要（如：12月房租、员工工资）", summaryBox);
        AddField("备注（选填）", remarkBox);
        stack.Children.Add(errText);

        var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancelBtn = new Button { Content = "取消", Style = (Style)FindResource("OutlineButton"), Width = 84, Margin = new Thickness(0, 0, 8, 0), IsCancel = true };
        var saveBtn = new Button { Content = "保存", Style = (Style)FindResource("PrimaryButton"), Width = 96, IsDefault = true };
        cancelBtn.Click += (_, _) => win.Close();
        saveBtn.Click += async (_, _) =>
        {
            errText.Text = string.Empty;
            if (!decimal.TryParse(amountBox.Text.Trim(), out var amt) || amt <= 0m)
            {
                errText.Text = "请输入大于 0 的有效金额。";
                return;
            }
            if (catCombo.SelectedItem is not OperatingCategoryDto cat)
            {
                errText.Text = "请选择收支分类。";
                return;
            }
            var dir = (dirCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? OperatingCategory.DirectionExpense;
            saveBtn.IsEnabled = false;
            try
            {
                using (_session.BeginAdminScope())
                {
                    await _ledger.SaveEntryAsync(new SaveOperatingEntryRequest(
                        existing?.Id,
                        datePicker.SelectedDate ?? DateTime.Today,
                        dir,
                        cat.Id,
                        amt,
                        payCombo.Text,
                        summaryBox.Text,
                        remarkBox.Text));
                }
                win.DialogResult = true;
                win.Close();
            }
            catch (Exception ex)
            {
                errText.Text = ex.Message;
            }
            finally
            {
                saveBtn.IsEnabled = true;
            }
        };
        btns.Children.Add(cancelBtn);
        btns.Children.Add(saveBtn);
        stack.Children.Add(btns);

        card.Child = stack;
        win.Content = card;
        if (win.ShowDialog() == true)
        {
            FeedbackBar.Show(FeedbackLevel.Success, existing is null ? "经营收支已登记。" : "经营收支已更新。");
            _ = LoadAsync();
        }
    }

    private void OnManageCategoriesClick(object sender, RoutedEventArgs e)
    {
        var win = new Window
        {
            Title = "经营收支分类管理",
            Width = 560,
            Height = 460,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = Window.GetWindow(this),
            Background = (Brush)FindResource("AdminBackgroundBrush")
        };

        var root = new Grid { Margin = new Thickness(14) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var addBar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        var dirCombo = new ComboBox { Style = (Style)FindResource("AppComboBox"), Width = 110, Margin = new Thickness(0, 0, 6, 0) };
        dirCombo.Items.Add(new ComboBoxItem { Content = "经营费用", Tag = OperatingCategory.DirectionExpense, IsSelected = true });
        dirCombo.Items.Add(new ComboBoxItem { Content = "经营收入", Tag = OperatingCategory.DirectionIncome });
        var nameBox = new TextBox { Style = (Style)FindResource("AppTextBox"), Width = 170, Margin = new Thickness(0, 0, 6, 0), ToolTip = "输入自定义分类名称" };
        var fixedCheck = new CheckBox { Content = "月度固定", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        var addBtn = new Button { Content = "+ 添加分类", Style = (Style)FindResource("PrimaryButton"), Height = 32 };
        addBar.Children.Add(dirCombo);
        addBar.Children.Add(nameBox);
        addBar.Children.Add(fixedCheck);
        addBar.Children.Add(addBtn);
        Grid.SetRow(addBar, 0);
        root.Children.Add(addBar);

        var dg = new DataGrid { Style = (Style)FindResource("AppDataGrid"), AutoGenerateColumns = false, IsReadOnly = true };
        dg.Columns.Add(new DataGridTextColumn { Header = "类型", Binding = new System.Windows.Data.Binding("DirectionText"), Width = 82 });
        dg.Columns.Add(new DataGridTextColumn { Header = "分类名称", Binding = new System.Windows.Data.Binding("Name"), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        dg.Columns.Add(new DataGridTextColumn { Header = "月度固定", Binding = new System.Windows.Data.Binding("FixedText"), Width = 78 });
        dg.Columns.Add(new DataGridTextColumn { Header = "来源", Binding = new System.Windows.Data.Binding("SourceText"), Width = 72 });
        Grid.SetRow(dg, 1);
        root.Children.Add(dg);

        async Task RefreshCatsAsync()
        {
            try
            {
                using (_session.BeginAdminScope())
                {
                    _categories = await _ledger.ListCategoriesAsync();
                }
                dg.ItemsSource = _categories.Select(c => new
                {
                    c.Id,
                    c.Name,
                    DirectionText = c.Direction == OperatingCategory.DirectionIncome ? "经营收入" : "经营费用",
                    FixedText = c.IsFixedMonthly ? "是" : "否",
                    SourceText = c.IsSystem ? "内置" : "自定义"
                }).ToList();
            }
            catch (Exception ex)
            {
                FeedbackBar.Show(FeedbackLevel.Error, $"加载收支分类失败：{ex.Message}");
            }
        }

        addBtn.Click += async (_, _) =>
        {
            addBtn.IsEnabled = false;
            var dir = (dirCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? OperatingCategory.DirectionExpense;
            try
            {
                using (_session.BeginAdminScope())
                {
                    await _ledger.SaveCategoryAsync(new SaveOperatingCategoryRequest(null, nameBox.Text, dir, fixedCheck.IsChecked == true, 100, true));
                }
                nameBox.Clear();
                fixedCheck.IsChecked = false;
                await RefreshCatsAsync();
            }
            catch (Exception ex)
            {
                FeedbackBar.Show(FeedbackLevel.Error, ex.Message);
            }
            finally
            {
                addBtn.IsEnabled = true;
            }
        };

        var closeBtn = new Button { Content = "关闭", Style = (Style)FindResource("OutlineButton"), Width = 84, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0), IsCancel = true };
        closeBtn.Click += (_, _) => win.Close();
        Grid.SetRow(closeBtn, 2);
        root.Children.Add(closeBtn);

        win.Content = root;
        win.Loaded += async (_, _) => await RefreshCatsAsync();
        win.ShowDialog();
    }

    private void OnExportClick(object sender, RoutedEventArgs e)
    {
        if (_summary is null || _summary.Entries.Count == 0)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, "当前区间暂无经营收支记录可导出。");
            return;
        }

        var dlg = new SaveFileDialog
        {
            Title = "导出经营收支明细",
            Filter = "Excel 工作簿 (*.xlsx)|*.xlsx",
            FileName = $"经营收支明细_{_summary.StartDate:yyyyMMdd}_{_summary.EndDate:yyyyMMdd}.xlsx"
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            var headers = new[] { "业务日期", "收支类型", "收支分类", "摘要", "金额", "支付方式", "操作人", "备注" };
            var rows = _summary.Entries.Select(x => (IReadOnlyList<string>)new[]
            {
                x.BusinessDate.ToString("yyyy-MM-dd"),
                x.Direction == OperatingCategory.DirectionIncome ? "经营收入" : "经营费用",
                x.CategoryName, x.Summary,
                (x.Direction == OperatingCategory.DirectionIncome ? x.Amount : -x.Amount).ToString("0.00"),
                x.PayMethod, x.OperatorName, x.Remark ?? string.Empty
            }).ToList();
            XlsxExport.Write(dlg.FileName, "经营收支明细", headers, rows);
            FeedbackBar.Show(FeedbackLevel.Success, $"已导出至：{dlg.FileName}");
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"导出失败：{ex.Message}");
        }
    }

    private void SetQuickActive(Button? active)
    {
        var soft = (Style)FindResource("SoftPrimaryButton");
        var outline = (Style)FindResource("OutlineButton");
        BtnMonth.Style = ReferenceEquals(active, BtnMonth) ? soft : outline;
        BtnPrevMonth.Style = ReferenceEquals(active, BtnPrevMonth) ? soft : outline;
        BtnYear.Style = ReferenceEquals(active, BtnYear) ? soft : outline;
    }

    private void OnMonthClick(object sender, RoutedEventArgs e) { SetQuickActive(BtnMonth); StartDatePicker.SelectedDate = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1); EndDatePicker.SelectedDate = DateTime.Today; _ = LoadAsync(); }
    private void OnPrevMonthClick(object sender, RoutedEventArgs e)
    {
        SetQuickActive(BtnPrevMonth);
        var f = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1).AddMonths(-1);
        StartDatePicker.SelectedDate = f;
        EndDatePicker.SelectedDate = new DateTime(f.Year, f.Month, DateTime.DaysInMonth(f.Year, f.Month));
        _ = LoadAsync();
    }
    private void OnYearClick(object sender, RoutedEventArgs e) { SetQuickActive(BtnYear); StartDatePicker.SelectedDate = new DateTime(DateTime.Today.Year, 1, 1); EndDatePicker.SelectedDate = DateTime.Today; _ = LoadAsync(); }
    private void OnFilterChanged(object sender, SelectionChangedEventArgs e) { if (IsLoaded) _ = LoadAsync(); }
    private void OnRefreshClick(object sender, RoutedEventArgs e) { SetQuickActive(null); _ = LoadAsync(); }

    private sealed record EntryRow(
        OperatingEntryDto Source,
        string DateText,
        string DirectionLabel,
        string CategoryName,
        string Summary,
        string AmountText,
        Brush AmountBrush,
        string PayMethod,
        string OperatorName,
        string Remark);
}
