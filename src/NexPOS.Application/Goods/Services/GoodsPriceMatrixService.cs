using NexPOS.Application.Abstractions;
using NexPOS.Application.System;
using NexPOS.Domain.Goods;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;

namespace NexPOS.Application.Goods.Services;

/// <summary>商品会员等级价矩阵子服务：矩阵上下文查询、等级价读写与差量同步。</summary>
internal sealed class GoodsPriceMatrixService(
    IPersistenceSessionFactory sessionFactory,
    IWriteCoordinator writeCoordinator,
    CurrentUserSession currentUser)
{
    public Task<List<LevelPriceView>> GetLevelPricesAsync(long skuId, CancellationToken ct = default)
    {
        currentUser.EnsurePermission(PermissionCatalog.GoodsView);
        return ReadAsync(async session =>
        {
            var prices = await session.ListLevelPricesBySkuAsync(skuId, ct);
            var product = await session.FindProductByIdAsync(skuId, ct);
            var couponEffective = await IsBrandCouponEnabledAsync(session, product?.BrandId, ct);
            return prices.OrderBy(x => x.LevelCode, StringComparer.Ordinal)
                .Select(x => new LevelPriceView(x.Id, x.SkuId, x.LevelCode, x.MemberPrice, x.MemberCoupon, couponEffective))
                .ToList();
        }, ct);
    }

    public Task<PriceMatrixContext> GetPriceMatrixContextAsync(long? brandId, long? productId, CancellationToken ct = default)
    {
        currentUser.EnsurePermission(PermissionCatalog.GoodsView);
        return ReadAsync(async session =>
        {
            if (brandId is null)
            {
                return new PriceMatrixContext(false, Array.Empty<MemberLevelView>(), new Dictionary<string, LevelPriceView>());
            }

            var brand = await session.FindProductBrandByIdAsync(brandId.Value, ct)
                ?? throw new BusinessException(BizErrorCode.ValidationFailed, "品牌不存在。");
            var openCodes = brand.GetOpenLevels().ToHashSet(StringComparer.Ordinal);
            var allLevels = await session.ListMemberLevelsAsync(ct);
            var openLevels = allLevels
                .Where(x => x.Enabled && openCodes.Contains(x.LevelCode))
                .OrderBy(x => x.SortOrder).ThenBy(x => x.LevelCode, StringComparer.Ordinal)
                .Select(x => new MemberLevelView(x.Id, x.LevelCode, x.DisplayName, x.SortOrder, x.Enabled))
                .ToList();

            var existing = new Dictionary<string, LevelPriceView>(StringComparer.Ordinal);
            if (productId.HasValue)
            {
                var prices = await session.ListLevelPricesBySkuAsync(productId.Value, ct);
                foreach (var p in prices.Where(p => openCodes.Contains(p.LevelCode)))
                {
                    existing[p.LevelCode] = new LevelPriceView(
                        p.Id, p.SkuId, p.LevelCode, p.MemberPrice, p.MemberCoupon, brand.CouponEnabled);
                }
            }

            return new PriceMatrixContext(brand.CouponEnabled, openLevels, existing);
        }, ct);
    }

    public Task UpsertLevelPriceAsync(long skuId, UpsertLevelPriceRequest request, CancellationToken ct = default)
    {
        currentUser.EnsurePermission(PermissionCatalog.GoodsEdit);
        ArgumentNullException.ThrowIfNull(request);
        return writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await sessionFactory.CreateSessionAsync(token);
            await session.BeginTransactionAsync(token);
            try
            {
                var product = await session.FindProductByIdAsync(skuId, token)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, "商品不存在。");

                var normalizedCode = request.LevelCode.Trim().ToUpperInvariant();
                var couponAmount = request.MemberCoupon;
                if (product.BrandId.HasValue)
                {
                    var brand = await session.FindProductBrandByIdAsync(product.BrandId.Value, token);
                    if (brand is not null)
                    {
                        var openLevels = brand.GetOpenLevels();
                        if (openLevels.Count > 0 && !openLevels.Contains(normalizedCode, StringComparer.OrdinalIgnoreCase))
                        {
                            throw new BusinessException(BizErrorCode.ValidationFailed, $"等级“{normalizedCode}”未在品牌“{brand.Name}”中开放。");
                        }

                        // 遵循 D-04：UpsertLevelPriceAsync 保留历史券额字段（由 CouponEffective 动态判定生效），仅钳制在 [0, SalePrice]
                        couponAmount = Math.Clamp(PosMath.RoundHalfUp(couponAmount, PosMath.MoneyScale), 0m, product.SalePrice);
                    }
                }

                var existing = await session.FindLevelPriceAsync(skuId, normalizedCode, token);
                if (existing is not null)
                {
                    existing.Update(normalizedCode, request.MemberPrice, couponAmount, DateTime.UtcNow);
                }
                else
                {
                    var price = SkuLevelPrice.Create(skuId, normalizedCode, request.MemberPrice, couponAmount, DateTime.UtcNow);
                    await session.AddLevelPriceAsync(price, token);
                }

                await session.SaveChangesAsync(token);
                await session.CommitAsync(token);
            }
            catch
            {
                await session.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    public Task RemoveLevelPriceAsync(long priceId, CancellationToken ct = default)
    {
        currentUser.EnsurePermission(PermissionCatalog.GoodsEdit);
        return writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await sessionFactory.CreateSessionAsync(token);
            await session.BeginTransactionAsync(token);
            try
            {
                var price = (await session.ListSkuLevelPricesAsync(token)).FirstOrDefault(x => x.Id == priceId)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, "等级价记录不存在。");
                await session.RemoveLevelPriceAsync(price, token);
                await session.SaveChangesAsync(token);
                await session.CommitAsync(token);
            }
            catch
            {
                await session.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    internal static async Task WriteLevelPricesAsync(
        IPersistenceSession session,
        Product product,
        IReadOnlyList<LevelPriceInput>? inputs,
        CancellationToken ct)
    {
        if (inputs is null)
        {
            return;
        }

        var brand = product.BrandId.HasValue
            ? await session.FindProductBrandByIdAsync(product.BrandId.Value, ct)
            : null;
        var openCodes = brand?.GetOpenLevels().ToHashSet(StringComparer.Ordinal)
            ?? new HashSet<string>(StringComparer.Ordinal);

        var desired = new Dictionary<string, (decimal Price, decimal Coupon)>(StringComparer.Ordinal);
        foreach (var input in inputs)
        {
            var code = (input.LevelCode ?? string.Empty).Trim().ToUpperInvariant();
            if (code.Length == 0)
            {
                throw new BusinessException(BizErrorCode.ValidationFailed, "会员等级编码不能为空。");
            }

            if (!openCodes.Contains(code))
            {
                throw new BusinessException(BizErrorCode.ValidationFailed, $"等级 {code} 未在品牌开放等级中。");
            }

            if (desired.ContainsKey(code))
            {
                throw new BusinessException(BizErrorCode.DuplicateLevelPrice, $"等级 {code} 重复配置。");
            }

            var price = PosMath.RoundHalfUp(input.MemberPrice, PosMath.MoneyScale);
            if (price < 0m)
            {
                throw new BusinessException(BizErrorCode.ValidationFailed, $"等级 {code} 会员价不能为负数。");
            }

            var coupon = brand?.CouponEnabled == true
                ? PosMath.RoundHalfUp(input.MemberCoupon, PosMath.MoneyScale)
                : 0m;
            if (coupon < 0m)
            {
                throw new BusinessException(BizErrorCode.ValidationFailed, $"等级 {code} 券额不能为负数。");
            }

            if (coupon > product.SalePrice)
            {
                coupon = product.SalePrice;
            }

            desired[code] = (price, coupon);
        }

        var existing = await session.ListLevelPricesBySkuAsync(product.Id, ct);
        foreach (var item in existing.Where(item => !desired.ContainsKey(item.LevelCode)))
        {
            await session.RemoveLevelPriceAsync(item, ct);
        }

        foreach (var (code, value) in desired)
        {
            var tracked = await session.FindLevelPriceAsync(product.Id, code, ct);
            if (tracked is not null)
            {
                tracked.Update(code, value.Price, value.Coupon, DateTime.UtcNow);
            }
            else
            {
                await session.AddLevelPriceAsync(
                    SkuLevelPrice.Create(product.Id, code, value.Price, value.Coupon, DateTime.UtcNow), ct);
            }
        }
    }

    private static async Task<bool> IsBrandCouponEnabledAsync(IPersistenceSession session, long? brandId, CancellationToken ct)
    {
        if (brandId is null)
        {
            return false;
        }

        var brand = await session.FindProductBrandByIdAsync(brandId.Value, ct);
        return brand?.CouponEnabled ?? false;
    }

    private async Task<T> ReadAsync<T>(Func<IPersistenceSession, Task<T>> action, CancellationToken ct)
    {
        await using var session = await sessionFactory.CreateSessionAsync(ct);
        return await action(session);
    }
}
