using System.Text.Json;
using NexPOS.Application.Abstractions;
using NexPOS.Application.Pos;
using NexPOS.Application.Shared;
using NexPOS.Application.System;
using NexPOS.Domain.CloudSync;
using NexPOS.Domain.Inventory;
using NexPOS.Domain.Members;
using NexPOS.Domain.Pos;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;
using static NexPOS.Application.Members.Benefits.BenefitServiceSupport;

namespace NexPOS.Application.Members.Benefits;

/// <summary>品牌权益档位与金额权益包模板配置 CRUD 子服务。</summary>
internal sealed class BrandBenefitConfigService(
    IPersistenceSessionFactory sessionFactory,
    IWriteCoordinator writeCoordinator,
    CurrentUserSession session)
{
    private readonly IPersistenceSessionFactory _sessionFactory = sessionFactory;
    private readonly IWriteCoordinator _writeCoordinator = writeCoordinator;
    private readonly CurrentUserSession _session = session;

    // ==================== 3. 品牌权益档位 CRUD ====================

    public async Task<List<BrandBenefitTierDto>> ListBenefitTiersAsync(string? keyword = null, long? brandId = null, string? benefitType = null, CancellationToken ct = default)
    {
        EnsureAnyPermission(_session, PermissionCatalog.MemberView, PermissionCatalog.PosCashier, PermissionCatalog.OrderList);
        await using var db = await _sessionFactory.CreateSessionAsync(ct);
        var tiers = await db.ListBrandBenefitTiersAsync(ct);
        var brands = (await db.ListProductBrandsAsync(ct)).ToDictionary(x => x.Id, x => x.Name);
        var levels = (await db.ListMemberLevelsAsync(ct)).ToDictionary(x => x.LevelCode, x => x.DisplayName, StringComparer.OrdinalIgnoreCase);

        IEnumerable<BrandBenefitTier> query = tiers;
        if (brandId.HasValue && brandId.Value > 0)
        {
            query = query.Where(x => x.BrandId == brandId.Value);
        }

        if (!string.IsNullOrWhiteSpace(benefitType))
        {
            var t = benefitType.Trim().ToUpperInvariant();
            query = query.Where(x => x.BenefitType == t);
        }

        var result = query.Select(x =>
        {
            var bName = brands.TryGetValue(x.BrandId, out var bn) ? bn : $"品牌#{x.BrandId}";
            var lName = !string.IsNullOrWhiteSpace(x.UpgradeLevelCode) && levels.TryGetValue(x.UpgradeLevelCode, out var ln)
                ? ln
                : x.UpgradeLevelCode ?? string.Empty;
            return new BrandBenefitTierDto(
                x.Id, x.BrandId, bName, x.BenefitType,
                x.BenefitType == BrandBenefitTier.TypeQuantity ? "数量权益" : "目标升级",
                x.Name, x.TargetQuantity, x.TargetAmount, x.SalePrice,
                x.UpgradeLevelCode, lName, x.Enabled, x.SortOrder, x.Remark, x.UpdateTime);
        }).ToList();

        if (!string.IsNullOrWhiteSpace(keyword))
        {
            var kw = keyword.Trim();
            result = result.Where(x =>
                x.Name.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                x.BrandName.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                x.UpgradeLevelName.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                (x.Remark?.Contains(kw, StringComparison.OrdinalIgnoreCase) ?? false)).ToList();
        }

        return result;
    }

    public async Task<long> SaveBenefitTierAsync(SaveBenefitTierRequest request, CancellationToken ct = default)
    {
        _session.EnsurePermission(PermissionCatalog.MemberEdit);
        ArgumentNullException.ThrowIfNull(request);
        return await _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var db = await _sessionFactory.CreateSessionAsync(token);
            var now = DateTime.UtcNow;
            if (request.Id.HasValue && request.Id.Value > 0)
            {
                var entity = await db.FindBrandBenefitTierByIdAsync(request.Id.Value, token)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, "未找到指定的权益档位。");
                entity.Update(request.BrandId, request.BenefitType, request.Name, request.TargetQuantity, request.TargetAmount,
                    request.SalePrice, request.UpgradeLevelCode, request.Enabled, request.SortOrder, request.Remark, now);
                await db.SaveChangesAsync(token);
                return entity.Id;
            }
            else
            {
                var entity = BrandBenefitTier.Create(request.BrandId, request.BenefitType, request.Name, request.TargetQuantity, request.TargetAmount,
                    request.SalePrice, request.UpgradeLevelCode, request.Enabled, request.SortOrder, request.Remark, now);
                await db.AddBrandBenefitTierAsync(entity, token);
                await db.SaveChangesAsync(token);
                return entity.Id;
            }
        }, ct);
    }

    public async Task DeleteBenefitTierAsync(long id, CancellationToken ct = default)
    {
        _session.EnsurePermission(PermissionCatalog.MemberEdit);
        await _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var db = await _sessionFactory.CreateSessionAsync(token);
            var entity = await db.FindBrandBenefitTierByIdAsync(id, token)
                ?? throw new BusinessException(BizErrorCode.ValidationFailed, "未找到指定的权益档位。");
            await db.RemoveBrandBenefitTierAsync(entity, token);
            await db.SaveChangesAsync(token);
        }, ct);
    }

    // ==================== 4. 金额权益包 CRUD ====================

    public async Task<List<BrandAmountPackageDto>> ListAmountPackagesAsync(string? keyword = null, long? brandId = null, CancellationToken ct = default)
    {
        EnsureAnyPermission(_session, PermissionCatalog.MemberView, PermissionCatalog.PosCashier, PermissionCatalog.OrderList);
        await using var db = await _sessionFactory.CreateSessionAsync(ct);
        var pkgs = await db.ListBrandAmountPackagesAsync(ct);
        var brands = (await db.ListProductBrandsAsync(ct)).ToDictionary(x => x.Id, x => x.Name);

        IEnumerable<BrandAmountPackage> query = pkgs;
        if (brandId.HasValue && brandId.Value > 0)
        {
            query = query.Where(x => x.BrandId == brandId.Value);
        }

        var result = query.Select(x =>
        {
            var bName = brands.TryGetValue(x.BrandId, out var bn) ? bn : $"品牌#{x.BrandId}";
            return new BrandAmountPackageDto(x.Id, x.BrandId, bName, x.Name, x.FaceAmount, x.SalePrice, x.Enabled, x.SortOrder, x.Remark, x.UpdateTime);
        }).ToList();

        if (!string.IsNullOrWhiteSpace(keyword))
        {
            var kw = keyword.Trim();
            result = result.Where(x =>
                x.Name.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                x.BrandName.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                (x.Remark?.Contains(kw, StringComparison.OrdinalIgnoreCase) ?? false)).ToList();
        }

        return result;
    }

    public async Task<long> SaveAmountPackageAsync(SaveAmountPackageRequest request, CancellationToken ct = default)
    {
        _session.EnsurePermission(PermissionCatalog.MemberEdit);
        ArgumentNullException.ThrowIfNull(request);
        return await _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var db = await _sessionFactory.CreateSessionAsync(token);
            var now = DateTime.UtcNow;
            if (request.Id.HasValue && request.Id.Value > 0)
            {
                var entity = await db.FindBrandAmountPackageByIdAsync(request.Id.Value, token)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, "未找到指定的金额权益包。");
                entity.Update(request.BrandId, request.Name, request.FaceAmount, request.SalePrice, request.Enabled, request.SortOrder, request.Remark, now);
                await db.SaveChangesAsync(token);
                return entity.Id;
            }
            else
            {
                var entity = BrandAmountPackage.Create(request.BrandId, request.Name, request.FaceAmount, request.SalePrice, request.Enabled, request.SortOrder, request.Remark, now);
                await db.AddBrandAmountPackageAsync(entity, token);
                await db.SaveChangesAsync(token);
                return entity.Id;
            }
        }, ct);
    }

    public async Task DeleteAmountPackageAsync(long id, CancellationToken ct = default)
    {
        _session.EnsurePermission(PermissionCatalog.MemberEdit);
        await _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var db = await _sessionFactory.CreateSessionAsync(token);
            var entity = await db.FindBrandAmountPackageByIdAsync(id, token)
                ?? throw new BusinessException(BizErrorCode.ValidationFailed, "未找到指定的金额权益包。");
            await db.RemoveBrandAmountPackageAsync(entity, token);
            await db.SaveChangesAsync(token);
        }, ct);
    }

}