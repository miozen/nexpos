using System.Windows;
using System.Windows.Controls;
using WanxiangPOS.Application.Pos;

namespace WanxiangPOS.Desktop.Pos;

public partial class PartialRefundDialog : Window
{
    private readonly List<(long DetailId, decimal Max, TextBox Box)> _rows = [];

    public IReadOnlyList<RefundLineRequest>? Result { get; private set; }

    public PartialRefundDialog(IReadOnlyList<OrderDetailLineView> lines)
    {
        InitializeComponent();

        var panel = new StackPanel();
        foreach (var line in lines)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            var label = new TextBlock
            {
                Text = $"{line.GoodsName}（可退 {line.Quantity - line.ReturnQuantity:N0}）",
                Width = 260, VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(label, Dock.Left);
            var box = new TextBox { Width = 80, Text = "0", VerticalContentAlignment = VerticalAlignment.Center };
            row.Children.Add(label);
            row.Children.Add(box);
            panel.Children.Add(row);
            _rows.Add((line.Id, line.Quantity - line.ReturnQuantity, box));
        }

        LineList.ItemsSource = new[] { panel };
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        Result = null;
        DialogResult = false;
        Close();
    }

    private void OnConfirm(object sender, RoutedEventArgs e)
    {
        var result = new List<RefundLineRequest>();
        foreach (var (id, max, box) in _rows)
        {
            if (!decimal.TryParse(box.Text, out var qty) || qty <= 0m)
            {
                continue;
            }

            if (qty > max)
            {
                MessageBox.Show("退货数量不得超过可退数量。", "部分退款", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            result.Add(new RefundLineRequest(id, qty));
        }

        if (result.Count == 0)
        {
            MessageBox.Show("请至少填写一条退货数量。", "部分退款", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        Result = result;
        DialogResult = true;
        Close();
    }
}
