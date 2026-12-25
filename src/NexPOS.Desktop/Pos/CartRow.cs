using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using System.Windows;

namespace NexPOS.Desktop.Pos;

/// <summary>购物车展示行：支持会员价/会员券实时刷新、数量加减与库存不足行内补货。</summary>
public sealed class CartRow : INotifyPropertyChanged
{
    private decimal _quantity;
    private int _rowIndex;
    private decimal _salePrice;
    private decimal _memberPrice;
    private decimal _couponAmount;
    private decimal _stock;

    public event PropertyChangedEventHandler? PropertyChanged;

    public long GoodsId { get; init; }
    public string GoodsName { get; init; } = string.Empty;
    public long? BrandId { get; init; }
    public string Barcode { get; init; } = string.Empty;

    public decimal Quantity
    {
        get => _quantity;
        set
        {
            if (_quantity == value) return;
            _quantity = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SubTotal));
            OnPropertyChanged(nameof(IsLowStock));
            OnPropertyChanged(nameof(LowStockText));
            OnPropertyChanged(nameof(LowStockVisibility));
        }
    }

    public decimal SalePrice
    {
        get => _salePrice;
        set
        {
            if (_salePrice == value) return;
            _salePrice = value;
            OnPropertyChanged();
        }
    }

    public decimal MemberPrice
    {
        get => _memberPrice;
        set
        {
            if (_memberPrice == value) return;
            _memberPrice = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SubTotal));
        }
    }

    public decimal CouponAmount
    {
        get => _couponAmount;
        set
        {
            if (_couponAmount == value) return;
            _couponAmount = value;
            OnPropertyChanged();
        }
    }

    public decimal Stock
    {
        get => _stock;
        set
        {
            if (_stock == value) return;
            _stock = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsLowStock));
            OnPropertyChanged(nameof(LowStockText));
            OnPropertyChanged(nameof(LowStockVisibility));
        }
    }

    public bool IsDiscountParticipable { get; init; }
    public bool IsCombo { get; init; }
    public long? CategoryId { get; init; }
    public string? CategoryName { get; init; }

    [JsonIgnore]
    public int RowIndex
    {
        get => _rowIndex;
        set
        {
            if (_rowIndex == value) return;
            _rowIndex = value;
            OnPropertyChanged();
        }
    }

    [JsonIgnore]
    public string Tags => (IsCombo ? "套餐" : string.Empty)
        + (IsCombo && IsDiscountParticipable ? " " : string.Empty)
        + (IsDiscountParticipable ? "满减" : string.Empty);

    [JsonIgnore]
    public Visibility TagsVisibility => string.IsNullOrEmpty(Tags) ? Visibility.Collapsed : Visibility.Visible;

    [JsonIgnore]
    public bool IsLowStock => Quantity > Stock;

    [JsonIgnore]
    public string LowStockText => $"库存不足：现有 {Stock:0.###}，已选 {Quantity:0.###}";

    [JsonIgnore]
    public Visibility LowStockVisibility => IsLowStock ? Visibility.Visible : Visibility.Collapsed;

    [JsonIgnore]
    public decimal SubTotal => MemberPrice * Quantity;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

/// <summary>挂单快照（WPF 本地持久化，替代旧版 localStorage）。</summary>
public sealed class SuspendedCartSnapshot
{
    public string Id { get; init; } = string.Empty;
    public string Time { get; init; } = string.Empty;
    public long MemberId { get; init; }
    public string MemberName { get; init; } = string.Empty;
    public string MemberPhone { get; init; } = string.Empty;
    public string MemberLevelDesc { get; init; } = string.Empty;
    public decimal MemberBalance { get; init; }
    public decimal MemberCoupon { get; init; }
    public int MemberVoucherCount { get; init; }
    public decimal Total { get; init; }
    public List<CartRow> Cart { get; init; } = [];
    [JsonIgnore]
    public string GoodsSummary => string.Join("、", Cart.Select(x => $"{x.GoodsName}×{x.Quantity:0.###}"));
    [JsonIgnore]
    public string DisplaySummary =>
        $"[{Time}] {(string.IsNullOrWhiteSpace(MemberName) ? "散客" : MemberName)}  ·  {Cart.Sum(x => x.Quantity):0} 件  ·  ¥{Total:N2}";
}
