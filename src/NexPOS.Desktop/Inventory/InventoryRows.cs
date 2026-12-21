using System.ComponentModel;
using System.Windows.Media;
using NexPOS.Application.Inventory;

namespace NexPOS.Desktop.Inventory;

internal static class InventoryPalette
{
    public static readonly Brush Primary = Create(0x25, 0x63, 0xEB);
    public static readonly Brush Positive = Create(0x15, 0x80, 0x3D);
    public static readonly Brush Negative = Create(0xB9, 0x1C, 0x1C);
    public static readonly Brush Muted = Create(0x64, 0x74, 0x8B);

    private static Brush Create(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}

public abstract class ObservableRow : INotifyPropertyChanged
{
    private int _index;
    public event PropertyChangedEventHandler? PropertyChanged;

    public int Index
    {
        get => _index;
        set
        {
            _index = value;
            Raise(nameof(Index));
        }
    }

    protected void Raise(params string[] names)
    {
        foreach (var name in names)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }
}

public sealed class InboundRow : ObservableRow
{
    private decimal _price;
    private int _qty;

    public InboundRow(GoodsPickView goods)
    {
        GoodsId = goods.Id;
        Barcode = goods.Barcode;
        Name = goods.Name;
        CurrentStock = goods.Stock;
        _price = goods.PurchasePrice;
        _qty = 1;
    }

    public long GoodsId { get; }
    public string Barcode { get; }
    public string Name { get; }
    public decimal CurrentStock { get; }

    public decimal Price
    {
        get => _price;
        set
        {
            _price = value < 0m ? 0m : value;
            Raise(nameof(Price), nameof(SubTotal));
        }
    }

    public int Qty
    {
        get => _qty;
        set
        {
            _qty = value < 1 ? 1 : value;
            Raise(nameof(Qty), nameof(SubTotal));
        }
    }

    public decimal SubTotal => Price * Qty;
}

public sealed class CheckRow : ObservableRow
{
    private int _qty;

    public CheckRow(GoodsPickView goods)
    {
        GoodsId = goods.Id;
        Barcode = goods.Barcode;
        Name = goods.Name;
        CurrentStock = goods.Stock;
        _qty = (int)goods.Stock;
    }

    public long GoodsId { get; }
    public string Barcode { get; }
    public string Name { get; }
    public decimal CurrentStock { get; }

    public int Qty
    {
        get => _qty;
        set
        {
            _qty = value < 0 ? 0 : value;
            Raise(nameof(Qty), nameof(DifferenceText), nameof(DifferenceBrush));
        }
    }

    public int Difference => Qty - (int)CurrentStock;
    public string DifferenceText => Difference > 0 ? $"+{Difference}" : Difference.ToString();
    public Brush DifferenceBrush => Difference > 0
        ? InventoryPalette.Positive
        : Difference < 0
            ? InventoryPalette.Negative
            : InventoryPalette.Muted;
}

public sealed class OutboundRow : ObservableRow
{
    private decimal _price;
    private int _qty;

    public OutboundRow(GoodsPickView goods)
    {
        GoodsId = goods.Id;
        Barcode = goods.Barcode;
        Name = goods.Name;
        CurrentStock = goods.Stock;
        _price = goods.PurchasePrice;
        _qty = 1;
    }

    public long GoodsId { get; }
    public string Barcode { get; }
    public string Name { get; }
    public decimal CurrentStock { get; }

    public decimal Price
    {
        get => _price;
        set
        {
            _price = value < 0m ? 0m : value;
            Raise(nameof(Price), nameof(SubTotal));
        }
    }

    public int Qty
    {
        get => _qty;
        set
        {
            _qty = Math.Clamp(value, 1, Math.Max(1, (int)CurrentStock));
            Raise(nameof(Qty), nameof(SubTotal));
        }
    }

    public decimal SubTotal => Price * Qty;
}

public sealed class StockLogRowView
{
    public StockLogRowView(StockLogView source)
    {
        Source = source;
        TimeText = source.CreatedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
        GoodsName = source.GoodsName;
        Barcode = source.GoodsBarcode ?? "-";
        OrderNo = source.OrderNo ?? "-";
        Remark = source.Remark ?? string.Empty;
        TypeText = InventoryUiText.TypeLabel(source.Type);
        QuantityText = source.Quantity > 0m ? $"+{source.Quantity:0.###}" : source.Quantity.ToString("0.###");
        AfterQuantityText = source.AfterQuantity.ToString("0.###");
        CostText = $"￥{source.CostPriceSnapshot:N2}";
        ImpactText = $"{(source.ImpactAmount >= 0m ? "+" : string.Empty)}￥{source.ImpactAmount:N2}";
        QuantityBrush = source.Quantity > 0m
            ? InventoryPalette.Positive
            : source.Quantity < 0m ? InventoryPalette.Negative : InventoryPalette.Muted;
        ImpactBrush = source.ImpactAmount >= 0m ? InventoryPalette.Positive : InventoryPalette.Negative;
    }

    public StockLogView Source { get; }
    public string TimeText { get; }
    public string GoodsName { get; }
    public string Barcode { get; }
    public string OrderNo { get; }
    public string Remark { get; }
    public string TypeText { get; }
    public string QuantityText { get; }
    public string AfterQuantityText { get; }
    public string CostText { get; }
    public string ImpactText { get; }
    public Brush QuantityBrush { get; }
    public Brush ImpactBrush { get; }
}

public sealed class StockAnalysisRowView
{
    public StockAnalysisRowView(StockAnalysisRow source)
    {
        Source = source;
        InboundText = source.InboundQty > 0 ? $"+{source.InboundQty}" : "-";
        ReturnText = source.ReturnQty > 0 ? $"+{source.ReturnQty}" : "-";
        SaleText = source.SaleQty > 0 ? $"-{source.SaleQty}" : "-";
        ScrapText = source.ScrapQty > 0 ? $"-{source.ScrapQty}" : "-";
        CheckText = source.CheckQty > 0 ? $"+{source.CheckQty} (盈)"
            : source.CheckQty < 0 ? $"{source.CheckQty} (亏)" : "-";
        NetText = $"{(source.NetChangeQty > 0 ? "+" : string.Empty)}{source.NetChangeQty} 件";
        PurchasePriceText = $"¥ {source.PurchasePrice:N2}";
        LossText = source.LossAmount > 0m ? $"- ¥ {source.LossAmount:N2}" : "安全";
    }

    public StockAnalysisRow Source { get; }
    public string InboundText { get; }
    public string ReturnText { get; }
    public string SaleText { get; }
    public string ScrapText { get; }
    public string CheckText { get; }
    public string NetText { get; }
    public string PurchasePriceText { get; }
    public string LossText { get; }
}

public sealed class TurnoverRowView
{
    public TurnoverRowView(TurnoverWarningRow source, int index)
    {
        Source = source;
        Index = index;
        LastSaleText = source.LastSaleTime?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "-";
        DeadDaysText = $"{source.DeadDays} 天";
        SuggestedText = $"+{source.SuggestedQty:0.###}";
        StockText = source.CurrentStock <= 0m ? "售罄" : source.CurrentStock.ToString("0.###");
    }

    public TurnoverWarningRow Source { get; }
    public int Index { get; }
    public string LastSaleText { get; }
    public string DeadDaysText { get; }
    public string SuggestedText { get; }
    public string StockText { get; }
}
