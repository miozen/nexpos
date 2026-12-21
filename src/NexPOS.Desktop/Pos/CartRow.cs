using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using System.Windows;

namespace NexPOS.Desktop.Pos;

/// <summary>收银台购物车行（进程内状态，替代旧版前端 cartList）。</summary>
public sealed class CartRow : INotifyPropertyChanged
{
    private decimal _quantity;
    private int _rowIndex;
    private decimal _salePrice;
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
            if (_quantity == value)
            {
                return;
            }

            _quantity = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SubTotal));
        }
    }

    public decimal SalePrice
    {
        get => _salePrice;
        set
        {
            if (_salePrice == value)
            {
                return;
            }

            _salePrice = value;
            OnPropertyChanged();
        }
    }

    public decimal MemberPrice { get; init; }
    public decimal CouponAmount { get; init; }

    public decimal Stock
    {
        get => _stock;
        set
        {
            if (_stock == value)
            {
                return;
            }

            _stock = value;
            OnPropertyChanged();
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
            if (_rowIndex == value)
            {
                return;
            }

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
    public decimal SubTotal => MemberPrice * Quantity;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

/// <summary>挂单快照（WPF 本地持久化，替代旧版 localStorage）。</summary>
public sealed class SuspendedCartSnapshot
{
    /// <summary>唯一标识，用于持久化后按 Id 精确取回/删除（旧版 localStorage 以时间戳为键）。</summary>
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
    public string GoodsSummary => string.Join("、", Cart.Select(x => x.GoodsName));
}
