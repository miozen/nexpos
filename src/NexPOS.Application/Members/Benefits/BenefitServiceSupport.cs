using System.Text.Json;
using NexPOS.Application.Abstractions;
using NexPOS.Application.System;
using NexPOS.Domain.Inventory;
using NexPOS.Domain.Members;
using NexPOS.Domain.Shared;

namespace NexPOS.Application.Members.Benefits;

/// <summary>会员资产与权益子服务公共辅助：权限校验、操作人解析、权益提货扣库/回库与展示文案格式化。</summary>
internal static class BenefitServiceSupport
{
    internal static string ResolveOperator(CurrentUserSession session, string? operatorName)
    {
        if (!string.IsNullOrWhiteSpace(operatorName))
        {
            return operatorName.Trim();
        }
        return session.Current?.Username ?? "system";
    }

    internal static void EnsureAnyPermission(CurrentUserSession session, params string[] perms)
    {
        session.EnsureAuthenticated();
        if (session.Current!.IsAdmin)
        {
            return;
        }
        if (perms.Any(session.HasPermission))
        {
            return;
        }
        throw new BusinessException(BizErrorCode.Forbidden, "当前账号缺少执行该会员资产/权益操作的权限。");
    }

    internal static string ExtractBasePickupNo(string pickupNo)
    {
        var dash = pickupNo.LastIndexOf('-');
        return dash > 0 && int.TryParse(pickupNo[(dash + 1)..], out _) ? pickupNo[..dash] : pickupNo;
    }

    internal static void EnsureGoodsActiveForPickup(Domain.Goods.Product goods)
    {
        if (string.Equals(goods.Status, Domain.Goods.Product.StatusUnShelve, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(goods.Status, Domain.Goods.Product.StatusDisabled, StringComparison.OrdinalIgnoreCase))
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, $"商品【{goods.Name}】已下架或停用，不可提货。");
        }
    }

    /// <summary>DEF-019 / STAB-21 / L-04: 统一会员权益提货扣库（实时回查扣后库存防 EF 缓存脏读 + 套餐主品成本置零避免双重计入）。</summary>
    internal static async Task<(int Qty, decimal Cost)> DeductBenefitPickupStockAsync(
        IPersistenceSession db, string docNo, string pickupNo, Domain.Goods.Product goods, decimal qty,
        string op, string remark, DateTime utcNow, CancellationToken ct)
    {
        var deducted = await db.DeductStockAtomicallyAsync(goods.Id, qty, ct);
        if (deducted == 0)
        {
            throw new BusinessException(BizErrorCode.InsufficientStock, $"商品【{goods.Name}】库存不足（需提货 {qty:0.##}）。");
        }

        // STAB-21: ExecuteUpdateAsync 绕过 EF ChangeTracker，必须通过 AsNoTracking 读库获取真实扣后库存
        var latestMain = (await db.FindProductsByIdsAsync([goods.Id], ct)).FirstOrDefault();
        var afterStock = latestMain?.Stock ?? PosMath.RoundHalfUp(goods.Stock - qty, PosMath.QuantityScale);
        var preStock = PosMath.RoundHalfUp(afterStock + qty, PosMath.QuantityScale);
        var intQty = Math.Max(1, (int)Math.Truncate(qty));
        // L-04: 套餐主品仅扣配额，成本按 0 记账，真实成本由套餐子品逐一计入，与普通收银保持一致
        var cost = goods.IsCombo ? 0m : (goods.AvgCostPrice > 0m ? goods.AvgCostPrice : goods.PurchasePrice);
        await db.AddStockLogAsync(StockLog.Create(
            goods.Id, goods.Name, goods.Barcode, "MEMBER_PICKUP",
            -qty, afterStock, pickupNo, remark, op, cost, PosMath.RoundHalfUp(-qty * cost), utcNow), ct);
        await db.AddInventoryDocItemAsync(InventoryDocItem.Create(
            docNo, goods.Id, goods.Name, goods.Barcode, -intQty, cost, (long)preStock, (long)afterStock, utcNow), ct);

        var totalQty = intQty;
        var totalCost = PosMath.RoundHalfUp(cost * qty);

        if (goods.IsCombo)
        {
            var combos = await db.ListCombosByGoodsIdAsync(goods.Id, ct);
            if (combos.Count == 0)
            {
                throw new BusinessException(BizErrorCode.ValidationFailed, $"套餐商品【{goods.Name}】未配置子商品，无法提货。");
            }
            foreach (var combo in combos)
            {
                var sub = await db.FindProductByIdAsync(combo.SubGoodsId, ct)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, $"套餐子商品不存在：{combo.SubGoodsId}");
                var subQty = PosMath.RoundHalfUp(qty * combo.SubGoodsQty, PosMath.QuantityScale);
                var subDed = await db.DeductStockAtomicallyAsync(sub.Id, subQty, ct);
                if (subDed == 0)
                {
                    throw new BusinessException(BizErrorCode.InsufficientStock, $"套餐子商品【{sub.Name}】库存不足。");
                }
                var latestSub = (await db.FindProductsByIdsAsync([sub.Id], ct)).FirstOrDefault();
                var subAfter = latestSub?.Stock ?? PosMath.RoundHalfUp(sub.Stock - subQty, PosMath.QuantityScale);
                var subPre = PosMath.RoundHalfUp(subAfter + subQty, PosMath.QuantityScale);
                var subCost = sub.AvgCostPrice > 0m ? sub.AvgCostPrice : sub.PurchasePrice;
                var subInt = Math.Max(1, (int)Math.Truncate(subQty));
                await db.AddStockLogAsync(StockLog.Create(
                    sub.Id, sub.Name, sub.Barcode, "MEMBER_PICKUP",
                    -subQty, subAfter, pickupNo, $"{remark}（套餐子品）", op, subCost, PosMath.RoundHalfUp(-subQty * subCost), utcNow), ct);
                await db.AddInventoryDocItemAsync(InventoryDocItem.Create(
                    docNo, sub.Id, sub.Name, sub.Barcode, -subInt, subCost, (long)subPre, (long)subAfter, utcNow), ct);
                totalQty += subInt;
                totalCost = PosMath.RoundHalfUp(totalCost + subCost * subQty);
            }
        }

        return (totalQty, totalCost);
    }

    /// <summary>DEF-019 / STAB-21 / L-04: 统一会员权益提货退货回库（实时回查回库后库存 + 套餐主品成本置零避免双重计入）。</summary>
    internal static async Task<(int Qty, decimal Cost)> RestoreBenefitPickupStockAsync(
        IPersistenceSession db, string docNo, string pickupNo, Domain.Goods.Product goods, decimal qty,
        string op, string remark, DateTime utcNow, CancellationToken ct)
    {
        await db.AddStockAtomicallyAsync(goods.Id, qty, ct);
        var latestMain = (await db.FindProductsByIdsAsync([goods.Id], ct)).FirstOrDefault();
        var afterStock = latestMain?.Stock ?? PosMath.RoundHalfUp(goods.Stock + qty, PosMath.QuantityScale);
        var preStock = Math.Max(0m, PosMath.RoundHalfUp(afterStock - qty, PosMath.QuantityScale));
        var intQty = Math.Max(1, (int)Math.Truncate(qty));
        // L-04: 套餐主品仅回补配额，成本按 0 记账，真实成本由套餐子品逐一计入
        var cost = goods.IsCombo ? 0m : (goods.AvgCostPrice > 0m ? goods.AvgCostPrice : goods.PurchasePrice);
        await db.AddStockLogAsync(StockLog.Create(
            goods.Id, goods.Name, goods.Barcode, "MEMBER_PICKUP_RETURN",
            qty, afterStock, pickupNo, remark, op, cost, PosMath.RoundHalfUp(qty * cost), utcNow), ct);
        await db.AddInventoryDocItemAsync(InventoryDocItem.Create(
            docNo, goods.Id, goods.Name, goods.Barcode, intQty, cost, (long)preStock, (long)afterStock, utcNow), ct);

        var totalQty = intQty;
        var totalCost = PosMath.RoundHalfUp(cost * qty);

        if (goods.IsCombo)
        {
            var combos = await db.ListCombosByGoodsIdAsync(goods.Id, ct);
            foreach (var combo in combos)
            {
                var sub = await db.FindProductByIdAsync(combo.SubGoodsId, ct);
                if (sub is null) continue;
                var subQty = PosMath.RoundHalfUp(qty * combo.SubGoodsQty, PosMath.QuantityScale);
                await db.AddStockAtomicallyAsync(sub.Id, subQty, ct);
                var latestSub = (await db.FindProductsByIdsAsync([sub.Id], ct)).FirstOrDefault();
                var subAfter = latestSub?.Stock ?? PosMath.RoundHalfUp(sub.Stock + subQty, PosMath.QuantityScale);
                var subPre = Math.Max(0m, PosMath.RoundHalfUp(subAfter - subQty, PosMath.QuantityScale));
                var subCost = sub.AvgCostPrice > 0m ? sub.AvgCostPrice : sub.PurchasePrice;
                var subInt = Math.Max(1, (int)Math.Truncate(subQty));
                await db.AddStockLogAsync(StockLog.Create(
                    sub.Id, sub.Name, sub.Barcode, "MEMBER_PICKUP_RETURN",
                    subQty, subAfter, pickupNo, $"{remark}（套餐子品）", op, subCost, PosMath.RoundHalfUp(subQty * subCost), utcNow), ct);
                await db.AddInventoryDocItemAsync(InventoryDocItem.Create(
                    docNo, sub.Id, sub.Name, sub.Barcode, subInt, subCost, (long)subPre, (long)subAfter, utcNow), ct);
                totalQty += subInt;
                totalCost = PosMath.RoundHalfUp(totalCost + subCost * subQty);
            }
        }

        return (totalQty, totalCost);
    }


    internal sealed record StoredBenefitPayment(string PayMethodCode, string PayMethodName, string? PayTag, decimal Amount);

    internal static List<BenefitReceiptPaymentDto> DeserializePayments(string json, Dictionary<string, string> dictMap)
    {
        try
        {
            var stored = JsonSerializer.Deserialize<List<StoredBenefitPayment>>(json);
            if (stored is null || stored.Count == 0) return [];
            return stored.Select(p => new BenefitReceiptPaymentDto(
                p.PayMethodCode,
                ResolvePayLabel(dictMap, p.PayMethodCode),
                p.PayTag,
                string.IsNullOrWhiteSpace(p.PayTag) ? "—" : ResolvePayLabel(dictMap, p.PayTag),
                p.Amount)).ToList();
        }
        catch
        {
            return [];
        }
    }

    internal static async Task<Dictionary<string, string>> LoadPaymentDictMapAsync(IPersistenceSession db, CancellationToken ct)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var methods = await db.ListSysDictDetailsAsync("pos_payment_method", ct);
        foreach (var d in methods) map[d.Value] = d.CnDesc;
        var tags = await db.ListSysDictDetailsAsync("paySubTag", ct);
        foreach (var d in tags) map[d.Value] = d.CnDesc;
        return map;
    }

    internal static string ResolvePayLabel(Dictionary<string, string> dictMap, string code)
    {
        if (dictMap.TryGetValue(code, out var desc) && !string.IsNullOrWhiteSpace(desc))
        {
            return desc;
        }
        return code.ToUpperInvariant() switch
        {
            "CASH" => "现金支付",
            "BALANCE" => "会员余额",
            "AGGREGATE" => "聚合扫码",
            "NONGXIN" => "农信扫码",
            "WECHAT" => "微信支付",
            "ALIPAY" => "支付宝",
            "ABC" => "农行扫码",
            "WEIDIAN" => "微店支付",
            _ => code
        };
    }

    internal static string FormatRechargeType(string type, decimal amount) => (type, amount < 0m) switch
    {
        (RechargeOrder.TypeBalance, false) => "余额充值",
        (RechargeOrder.TypeBalance, true) => "余额负数扣减",
        (RechargeOrder.TypeCoupon, false) => "直充会员券",
        (RechargeOrder.TypeCoupon, true) => "会员券负数扣减",
        (RechargeOrder.TypeVoucher, false) => "发放满减券",
        (RechargeOrder.TypeVoucher, true) => "满减券负数扣减",
        _ => type
    };

    internal static string FormatRightStatus(string status) => status switch
    {
        "ACTIVE" => "使用中",
        "EXHAUSTED" => "已用完",
        "CANCELLED" => "已作废",
        _ => status
    };

    internal static string FormatTargetStatus(string status) => status switch
    {
        "ACTIVE" => "进行中",
        "ACHIEVED" => "已达标晋升",
        "CANCELLED" => "已作废",
        _ => status
    };
}