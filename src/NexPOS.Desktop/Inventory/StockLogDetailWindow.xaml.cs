using System.Windows;
using NexPOS.Application.Inventory;

namespace NexPOS.Desktop.Inventory;

public partial class StockLogDetailWindow : Window
{
    public StockLogDetailWindow(string orderNo, string type, IReadOnlyList<StockLogView> logs)
    {
        InitializeComponent();
        TitleText.Text = $"{InventoryUiText.AuditTitle(type)}{InventoryUiText.StockLogAuditSuffix}{orderNo}";
        var rows = logs.Select(x => new StockLogRowView(x)).ToList();
        DetailGrid.ItemsSource = rows;
        var impact = logs.Sum(x => x.ImpactAmount);
        TotalImpactText.Text = $"{(impact >= 0m ? "+" : string.Empty)}￥{impact:N2}";
        TotalImpactText.Foreground = impact >= 0m ? InventoryPalette.Positive : InventoryPalette.Negative;
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
