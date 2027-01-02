using System.Globalization;
using Microsoft.Extensions.Logging;
using NexPOS.Application.Abstractions;
using NexPOS.Application.System;
using NexPOS.Domain.Goods;
using NexPOS.Domain.Inventory;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;

namespace NexPOS.Application.Goods.Services;

/// <summary>商品 Excel 导入导出子服务：模板生成、全量资料导出与矩阵批量导入。</summary>
internal sealed class GoodsImportExportService(
    IPersistenceSessionFactory sessionFactory,
    IWriteCoordinator writeCoordinator,
    CurrentUserSession currentUser,
    ILogger logger)
{
    public Task<GoodsExportView> BuildExportTemplateAsync(CancellationToken ct = default)
    {
        currentUser.EnsurePermission(PermissionCatalog.GoodsView);
        return ReadAsync(async session =>
        {
            var brands = (await session.ListProductBrandsAsync(ct)).OrderBy(x => x.Name, StringComparer.Ordinal).ToList();
            var categories = (await session.ListProductCategoriesAsync(ct)).OrderBy(x => x.Name, StringComparer.Ordinal).ToList();
            var levels = (await session.ListMemberLevelsAsync(ct))
                .Where(x => x.Enabled)
                .OrderBy(x => x.SortOrder).ThenBy(x => x.LevelCode, StringComparer.Ordinal)
                .ToList();

            var headers = BuildGoodsExcelHeaders(levels);
            return new GoodsExportView(
                "商品导入模板",
                headers,
                [],
                brands.Select(x => x.Name).ToList(),
                categories.Select(x => x.Name).ToList(),
                ["在售", "售罄", "下架"]);
        }, ct);
    }

    public Task<GoodsExportView> ExportGoodsAsync(CancellationToken ct = default)
    {
        currentUser.EnsurePermission(PermissionCatalog.GoodsView);
        return ReadAsync(async session =>
        {
            var brands = (await session.ListProductBrandsAsync(ct)).OrderBy(x => x.Name, StringComparer.Ordinal).ToList();
            var categories = (await session.ListProductCategoriesAsync(ct)).OrderBy(x => x.Name, StringComparer.Ordinal).ToList();
            var levels = (await session.ListMemberLevelsAsync(ct))
                .Where(x => x.Enabled)
                .OrderBy(x => x.SortOrder).ThenBy(x => x.LevelCode, StringComparer.Ordinal)
                .ToList();
            var products = (await session.ListProductsAsync(ct)).OrderBy(x => x.Barcode, StringComparer.Ordinal).ToList();

            var brandById = brands.ToDictionary(x => x.Id, x => x.Name);
            var catById = categories.ToDictionary(x => x.Id, x => x.Name);
            var headers = BuildGoodsExcelHeaders(levels);
            var rows = new List<IReadOnlyList<object?>>(products.Count);

            foreach (var p in products)
            {
                var lpList = await session.ListLevelPricesBySkuAsync(p.Id, ct);
                var lpMap = lpList.ToDictionary(x => x.LevelCode, StringComparer.OrdinalIgnoreCase);
                var row = new List<object?>(headers.Count)
                {
                    p.Barcode,
                    p.Name,
                    p.BrandId.HasValue && brandById.TryGetValue(p.BrandId.Value, out var bn) ? bn : string.Empty,
                    p.CategoryId.HasValue && catById.TryGetValue(p.CategoryId.Value, out var cn) ? cn : string.Empty,
                    p.Unit ?? string.Empty,
                    p.Size ?? string.Empty,
                    p.PurchasePrice,
                    p.SalePrice,
                    p.Stock.ToString("0.###", CultureInfo.InvariantCulture),
                    FormatStatusText(p.Status),
                    p.IsDiscountParticipable ? "是" : "否",
                    p.Description ?? string.Empty
                };

                foreach (var lvl in levels)
                {
                    if (lpMap.TryGetValue(lvl.LevelCode, out var lp))
                    {
                        row.Add(lp.MemberPrice);
                        row.Add(lp.MemberCoupon);
                    }
                    else
                    {
                        row.Add(string.Empty);
                        row.Add(string.Empty);
                    }
                }

                rows.Add(row);
            }

            return new GoodsExportView(
                "商品资料导出",
                headers,
                rows,
                brands.Select(x => x.Name).ToList(),
                categories.Select(x => x.Name).ToList(),
                ["在售", "售罄", "下架"]);
        }, ct);
    }

    public Task<GoodsImportResult> ImportGoodsAsync(IReadOnlyList<GoodsImportRow> rows, CancellationToken ct = default)
    {
        currentUser.EnsurePermission(PermissionCatalog.GoodsEdit);
        ArgumentNullException.ThrowIfNull(rows);

        return writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await sessionFactory.CreateSessionAsync(token);
            await session.BeginTransactionAsync(token);
            try
            {
                var now = DateTime.UtcNow;
                var brands = (await session.ListProductBrandsAsync(token)).ToList();
                var brandByName = new Dictionary<string, ProductBrand>(StringComparer.OrdinalIgnoreCase);
                var brandById = new Dictionary<long, ProductBrand>();
                foreach (var b in brands)
                {
                    brandByName.TryAdd(b.Name, b);
                    brandById[b.Id] = b;
                }

                var categories = (await session.ListProductCategoriesAsync(token)).ToList();
                var catByName = new Dictionary<string, ProductCategory>(StringComparer.OrdinalIgnoreCase);
                foreach (var c in categories) catByName.TryAdd(c.Name, c);

                var levels = await session.ListMemberLevelsAsync(token);
                var levelByKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var l in levels)
                {
                    levelByKey.TryAdd(l.LevelCode, l.LevelCode);
                    if (!string.IsNullOrWhiteSpace(l.DisplayName))
                    {
                        levelByKey.TryAdd(l.DisplayName, l.LevelCode);
                    }
                }

                var created = 0;
                var updated = 0;
                var skipped = 0;
                var errors = new List<string>();

                for (var idx = 0; idx < rows.Count; idx++)
                {
                    var row = rows[idx];
                    var rowNo = idx + 2;
                    if (string.IsNullOrWhiteSpace(row.Barcode) || string.IsNullOrWhiteSpace(row.Name))
                    {
                        skipped++;
                        errors.Add($"第 {rowNo} 行缺少条码或商品名称，已跳过。");
                        continue;
                    }

                    if (row.PurchasePrice < 0m || row.SalePrice < 0m)
                    {
                        skipped++;
                        errors.Add($"第 {rowNo} 行（{row.Barcode}）进价或零售价为负数，已跳过。");
                        continue;
                    }

                    if (row.Stock.HasValue && row.Stock.Value < 0m)
                    {
                        skipped++;
                        errors.Add($"第 {rowNo} 行（{row.Barcode}）库存为负数，已跳过。");
                        continue;
                    }

                    ProductBrand? brand = null;
                    if (!string.IsNullOrWhiteSpace(row.BrandName))
                    {
                        var bn = row.BrandName.Trim();
                        if (!brandByName.TryGetValue(bn, out brand))
                        {
                            brand = ProductBrand.Create(bn, null, null, now);
                            await session.AddProductBrandAsync(brand, token);
                            await session.SaveChangesAsync(token);
                            brandByName[bn] = brand;
                            brandById[brand.Id] = brand;
                        }
                    }

                    ProductCategory? category = null;
                    if (!string.IsNullOrWhiteSpace(row.CategoryName))
                    {
                        var cn = row.CategoryName.Trim();
                        if (!catByName.TryGetValue(cn, out category))
                        {
                            category = ProductCategory.Create(ProductCategory.RootParentId, cn, null, now);
                            await session.AddProductCategoryAsync(category, token);
                            await session.SaveChangesAsync(token);
                            catByName[cn] = category;
                        }
                    }

                    var statusCode = ParseStatusCode(row.Status);
                    var existing = await session.FindProductByBarcodeAsync(row.Barcode.Trim(), token);
                    Product product;
                    if (existing is not null)
                    {
                        existing.Update(
                            brand?.Id ?? existing.BrandId,
                            category?.Id ?? existing.CategoryId,
                            row.Barcode,
                            row.Name,
                            row.PurchasePrice,
                            row.SalePrice,
                            existing.Pinyin,
                            existing.Pic,
                            row.Unit ?? existing.Unit,
                            row.Size ?? existing.Size,
                            row.Description ?? existing.Description,
                            existing.VipPrice,
                            existing.Coupon,
                            row.IsDiscountParticipable,
                            mnemonicCode: null,
                            existing.IsCombo,
                            existing.AvgCostPrice,
                            existing.LastPurchasePrice,
                            now);
                        if (statusCode is not null)
                        {
                            existing.SetStatus(statusCode, now);
                        }

                        product = existing;
                        updated++;
                    }
                    else
                    {
                        product = Product.Create(
                            brand?.Id,
                            category?.Id,
                            row.Barcode,
                            row.Name,
                            row.PurchasePrice,
                            row.SalePrice,
                            row.Unit,
                            row.Size,
                            row.Description,
                            row.IsDiscountParticipable,
                            isCombo: false,
                            now);
                        if (statusCode is not null)
                        {
                            product.SetStatus(statusCode, now);
                        }

                        await session.AddProductAsync(product, token);
                        await session.SaveChangesAsync(token);
                        created++;
                    }

                    // 库存同步：表格留空保持原库存不变；非套餐商品填了非负库存且有变动时更新并记 MANUAL 流水（D-024）
                    if (row.Stock.HasValue && !product.IsCombo)
                    {
                        var targetStock = PosMath.RoundHalfUp(row.Stock.Value, PosMath.QuantityScale);
                        var delta = PosMath.RoundHalfUp(targetStock - product.Stock, PosMath.QuantityScale);
                        if (delta != 0m)
                        {
                            product.SetStockManually(targetStock, now);
                            var costUnit = product.AvgCostPrice > 0m ? product.AvgCostPrice : product.PurchasePrice;
                            var impact = PosMath.RoundHalfUp(delta * costUnit, PosMath.MoneyScale);
                            var operatorName = currentUser.Current?.Username ?? "admin";
                            await session.AddStockLogAsync(StockLog.Create(
                                product.Id,
                                product.Name,
                                product.Barcode,
                                InventoryDoc.TypeManual,
                                delta,
                                targetStock,
                                null,
                                "商品Excel导入调整",
                                operatorName,
                                costUnit,
                                impact,
                                now), token);
                        }
                    }

                    if (row.LevelPrices.Count > 0)
                    {
                        var effectiveBrand = brand
                            ?? (product.BrandId.HasValue && brandById.TryGetValue(product.BrandId.Value, out var existingBrand)
                                ? existingBrand
                                : null);
                        var couponAllowed = effectiveBrand?.CouponEnabled == true;
                        foreach (var (rawKey, pair) in row.LevelPrices)
                        {
                            if (!levelByKey.TryGetValue(rawKey.Trim(), out var levelCode))
                            {
                                continue;
                            }

                            var memberPrice = PosMath.RoundHalfUp(Math.Max(0m, pair.MemberPrice), PosMath.MoneyScale);
                            var memberCoupon = couponAllowed
                                ? Math.Min(product.SalePrice, PosMath.RoundHalfUp(Math.Max(0m, pair.MemberCoupon), PosMath.MoneyScale))
                                : 0m;

                            var tracked = await session.FindLevelPriceAsync(product.Id, levelCode, token);
                            if (tracked is not null)
                            {
                                tracked.Update(levelCode, memberPrice, memberCoupon, now);
                            }
                            else
                            {
                                await session.AddLevelPriceAsync(
                                    SkuLevelPrice.Create(product.Id, levelCode, memberPrice, memberCoupon, now), token);
                            }
                        }

                        await session.SaveChangesAsync(token);
                    }
                }

                await session.SaveChangesAsync(token);
                await session.CommitAsync(token);
                logger.LogInformation("商品批量导入完成。Created={Created} Updated={Updated} Skipped={Skipped}", created, updated, skipped);
                return new GoodsImportResult(created, updated, skipped, errors);
            }
            catch
            {
                await session.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    private static List<string> BuildGoodsExcelHeaders(IReadOnlyList<MemberLevel> levels)
    {
        var headers = new List<string>
        {
            "条码", "商品名称", "品牌", "分类", "单位", "规格", "进价", "零售价", "库存", "状态", "参与满减", "描述"
        };
        foreach (var l in levels)
        {
            var label = string.IsNullOrWhiteSpace(l.DisplayName) ? l.LevelCode : l.DisplayName;
            headers.Add($"[{label}] 会员价");
            headers.Add($"[{label}] 用券额");
        }

        return headers;
    }

    private static string FormatStatusText(string status) => status.ToUpperInvariant() switch
    {
        Product.StatusSale => "在售",
        Product.StatusSoldOut => "售罄",
        Product.StatusUnShelve or Product.StatusDisabled => "下架",
        _ => status
    };

    private static string? ParseStatusCode(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        return text.Trim().ToUpperInvariant() switch
        {
            "在售" or Product.StatusSale => Product.StatusSale,
            "售罄" or Product.StatusSoldOut => Product.StatusSoldOut,
            "下架" or "停售" or "停用" or Product.StatusUnShelve => Product.StatusUnShelve,
            Product.StatusDisabled => Product.StatusDisabled,
            _ => null
        };
    }

    private async Task<T> ReadAsync<T>(Func<IPersistenceSession, Task<T>> action, CancellationToken ct)
    {
        await using var session = await sessionFactory.CreateSessionAsync(ct);
        return await action(session);
    }
}
