using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using NexPOS.Application.Pos;
using NexPOS.Domain.Shared;

namespace NexPOS.Desktop.Pos;

/// <summary>
/// 前后台统一星云风格部分退货弹窗（支持单品指定数量与多品批量退货，内置退款原因与预计退款实时汇总）。
/// </summary>
public partial class PartialRefundDialog : Window
{
    private readonly List<(long DetailId, decimal Max, decimal UnitPrice, TextBox Box)> _rows = [];
    private readonly decimal? _maxRefundableAmount;

    public IReadOnlyList<RefundLineRequest>? Result { get; private set; }
    public string? RefundReason { get; private set; }

    public PartialRefundDialog(
        IReadOnlyList<OrderDetailLineView> lines,
        bool defaultSingleToOne = false,
        string? defaultReason = null,
        decimal? maxRefundableAmount = null)
    {
        InitializeComponent();
        _maxRefundableAmount = maxRefundableAmount;

        if (!string.IsNullOrWhiteSpace(defaultReason))
        {
            ReasonBox.Text = defaultReason;
        }

        if (lines.Count == 1 && defaultSingleToOne)
        {
            Title = "单品退货";
            TitleText.Text = "单品退货";
            SubtitleText.Text = "请确认本次退货数量（1 ~ 可退数量），并可填写退款原因";
        }

        var rowBg = Freeze("#F8FAFC");
        var rowBorder = Freeze("#E2E8F0");
        var textPrimary = Freeze("#0F172A");
        var textMuted = Freeze("#64748B");

        foreach (var line in lines)
        {
            var max = Math.Max(0m, line.Quantity - line.ReturnQuantity);
            var initQty = (lines.Count == 1 && defaultSingleToOne && max >= 1m) ? 1m : 0m;

            var card = new Border
            {
                Background = rowBg,
                BorderBrush = rowBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 8, 12, 8),
                Margin = new Thickness(0, 0, 0, 8)
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            info.Children.Add(new TextBlock
            {
                Text = line.GoodsName,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = textPrimary,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            info.Children.Add(new TextBlock
            {
                Text = $"实付单价 ¥{line.GoodsPrice:N2}  ·  可退 {max:0.###} 件",
                FontSize = 11.5,
                Foreground = textMuted,
                Margin = new Thickness(0, 2, 0, 0)
            });
            Grid.SetColumn(info, 0);

            var stepper = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 0, 0)
            };

            var box = new TextBox
            {
                Width = 68,
                Height = 32,
                Text = initQty.ToString("0.###", CultureInfo.InvariantCulture),
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                Style = (Style)FindResource("AppTextBox"),
                Margin = new Thickness(4, 0, 4, 0)
            };

            var minusBtn = new Button
            {
                Content = "−",
                Width = 30,
                Height = 32,
                Padding = new Thickness(0),
                Style = (Style)FindResource("OutlineButton")
            };
            var plusBtn = new Button
            {
                Content = "+",
                Width = 30,
                Height = 32,
                Padding = new Thickness(0),
                Style = (Style)FindResource("OutlineButton")
            };

            minusBtn.Click += (_, _) =>
            {
                var cur = decimal.TryParse(box.Text, out var v) ? v : 0m;
                var next = Math.Max(0m, cur - 1m);
                box.Text = next.ToString("0.###", CultureInfo.InvariantCulture);
            };
            plusBtn.Click += (_, _) =>
            {
                var cur = decimal.TryParse(box.Text, out var v) ? v : 0m;
                var next = Math.Min(max, cur + 1m);
                box.Text = next.ToString("0.###", CultureInfo.InvariantCulture);
            };
            box.TextChanged += (_, _) => RefreshEstimatedTotal();

            stepper.Children.Add(minusBtn);
            stepper.Children.Add(box);
            stepper.Children.Add(plusBtn);
            Grid.SetColumn(stepper, 1);

            grid.Children.Add(info);
            grid.Children.Add(stepper);
            card.Child = grid;
            LinesHost.Children.Add(card);
            _rows.Add((line.Id, max, line.GoodsPrice, box));
        }

        RefreshEstimatedTotal();
    }

    private void RefreshEstimatedTotal()
    {
        decimal total = 0m;
        foreach (var (_, max, unitPrice, box) in _rows)
        {
            if (decimal.TryParse(box.Text, out var qty) && qty > 0m && qty <= max)
            {
                total = PosMath.RoundHalfUp(total + unitPrice * qty);
            }
        }

        if (_maxRefundableAmount is { } cap && total > cap)
        {
            var capped = Math.Max(0m, PosMath.RoundHalfUp(cap));
            EstimatedTotalText.Text = $"预计退回：¥{capped:N2}（已按剩余实付封顶）";
        }
        else
        {
            EstimatedTotalText.Text = $"预计退回：¥{total:N2}";
        }
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            OnCancel(sender, e);
        }
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        Result = null;
        DialogResult = false;
        Close();
    }

    private void OnConfirm(object sender, RoutedEventArgs e)
    {
        ErrorText.Visibility = Visibility.Collapsed;
        var result = new List<RefundLineRequest>();
        foreach (var (id, max, _, box) in _rows)
        {
            var raw = (box.Text ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(raw)) continue;
            if (!decimal.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, out var qty) || qty < 0m)
            {
                ShowError("退货数量格式不正确，请输入非负数字。");
                return;
            }

            if (qty == 0m) continue;
            if (qty > max)
            {
                ShowError($"退货数量（{qty:0.###}）不得超过可退数量（{max:0.###}）。");
                return;
            }

            result.Add(new RefundLineRequest(id, qty));
        }

        if (result.Count == 0)
        {
            ShowError("请至少填写一条大于 0 的退货数量。");
            return;
        }

        Result = result;
        RefundReason = string.IsNullOrWhiteSpace(ReasonBox.Text) ? null : ReasonBox.Text.Trim();
        DialogResult = true;
        Close();
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    /// <summary>前后台统一星云风格整单退款确认弹窗（内嵌退款原因，取代原生 MessageBox 与 PromptReason）。</summary>
    public static bool ConfirmFullRefund(
        Window? owner,
        string orderNo,
        decimal? refundableAmount,
        out string? refundReason,
        string? defaultReason = null)
    {
        var win = new Window
        {
            Title = "整单退款",
            Width = 460,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = owner is not null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            ResizeMode = ResizeMode.NoResize,
            Owner = owner,
            Background = (Brush)System.Windows.Application.Current.FindResource("AdminBackgroundBrush"),
            FontFamily = (FontFamily)System.Windows.Application.Current.FindResource("DefaultFont")
        };

        var card = new Border
        {
            Margin = new Thickness(18),
            Padding = new Thickness(20),
            Style = (Style)System.Windows.Application.Current.FindResource("SurfaceCard")
        };

        var root = new StackPanel();
        root.Children.Add(new TextBlock
        {
            Text = "确认整单退款",
            Style = (Style)System.Windows.Application.Current.FindResource("SectionTitleText"),
            FontSize = 16,
            Margin = new Thickness(0, 0, 0, 8)
        });

        var amountLine = refundableAmount.HasValue ? $"\n预计退回金额：¥{refundableAmount.Value:N2}" : string.Empty;
        root.Children.Add(new TextBlock
        {
            Text = $"确定对订单「{orderNo}」执行整单退款吗？{amountLine}\n系统将自动回退商品库存、会员储值/会员券及本单核销的满减券。",
            FontSize = 13,
            Foreground = Freeze("#334155"),
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 20,
            Margin = new Thickness(0, 0, 0, 14)
        });

        root.Children.Add(new TextBlock
        {
            Text = "退款原因（可选）",
            Style = (Style)System.Windows.Application.Current.FindResource("FieldLabelText"),
            Margin = new Thickness(0, 0, 0, 6)
        });

        var reasonBox = new TextBox
        {
            Style = (Style)System.Windows.Application.Current.FindResource("AppTextBox"),
            Height = 34,
            Text = defaultReason ?? string.Empty
        };
        root.Children.Add(reasonBox);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 18, 0, 0)
        };
        var cancelBtn = new Button
        {
            Content = "取消",
            Style = (Style)System.Windows.Application.Current.FindResource("OutlineButton"),
            Width = 86,
            Margin = new Thickness(0, 0, 8, 0),
            IsCancel = true
        };
        var okBtn = new Button
        {
            Content = "确认退款",
            Style = (Style)System.Windows.Application.Current.FindResource("DangerButton"),
            Width = 100,
            IsDefault = true
        };
        okBtn.Click += (_, _) => { win.DialogResult = true; win.Close(); };
        cancelBtn.Click += (_, _) => { win.DialogResult = false; win.Close(); };
        win.PreviewKeyDown += (_, args) =>
        {
            if (args.Key == Key.Escape)
            {
                args.Handled = true;
                win.DialogResult = false;
                win.Close();
            }
        };

        buttons.Children.Add(cancelBtn);
        buttons.Children.Add(okBtn);
        root.Children.Add(buttons);
        card.Child = root;
        win.Content = card;

        if (win.ShowDialog() == true)
        {
            refundReason = string.IsNullOrWhiteSpace(reasonBox.Text) ? null : reasonBox.Text.Trim();
            return true;
        }

        refundReason = null;
        return false;
    }

    private static SolidColorBrush Freeze(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }
}
