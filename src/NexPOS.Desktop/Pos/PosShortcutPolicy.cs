using NexPOS.Domain.Goods;

namespace NexPOS.Desktop.Pos;

/// <summary>
/// 收银台快捷键、焦点保护与后台返回数据核对策略（UI-016 / UI-017）。
/// </summary>
public static class PosShortcutPolicy
{
    public static bool CanTriggerSpaceCheckout(
        bool isWindowActive,
        bool isModalOrAdminOpen,
        bool isCheckoutInProgress,
        bool isScanBoxFocused,
        bool isOtherTextInputFocused,
        string? scanText)
    {
        if (!isWindowActive || isModalOrAdminOpen || isCheckoutInProgress)
        {
            return false;
        }

        if (isOtherTextInputFocused && !isScanBoxFocused)
        {
            return false;
        }

        return string.IsNullOrWhiteSpace(scanText);
    }

    public static bool ShouldRestoreScanFocus(
        bool isWindowActive,
        bool isModalOrAdminOpen,
        bool isEditingQuantity)
        => isWindowActive && !isModalOrAdminOpen && !isEditingQuantity;

    /// <summary>
    /// 从后台返回后核对购物车商品的最新售价、库存与上架状态，防止使用已失效数据直接结算。
    /// </summary>
    public static CartRefreshReport ReconcileCartWithCatalog(
        IList<CartRow> cart,
        IReadOnlyDictionary<long, (decimal SalePrice, decimal Stock, bool IsOnSale)> latestCatalog)
    {
        var priceChanged = 0;
        var stockChanged = 0;
        var offShelfNames = new List<string>();

        foreach (var row in cart)
        {
            if (!latestCatalog.TryGetValue(row.GoodsId, out var latest) || !latest.IsOnSale)
            {
                offShelfNames.Add(row.GoodsName);
                continue;
            }

            if (row.SalePrice != latest.SalePrice)
            {
                row.SalePrice = latest.SalePrice;
                priceChanged++;
            }

            if (row.Stock != latest.Stock)
            {
                row.Stock = latest.Stock;
                stockChanged++;
            }
        }

        return new CartRefreshReport(priceChanged, stockChanged, offShelfNames);
    }
}

public sealed record CartRefreshReport(
    int PriceChangedCount,
    int StockChangedCount,
    IReadOnlyList<string> OffShelfGoodsNames)
{
    public bool HasAnyChange => PriceChangedCount > 0 || StockChangedCount > 0 || OffShelfGoodsNames.Count > 0;
}
