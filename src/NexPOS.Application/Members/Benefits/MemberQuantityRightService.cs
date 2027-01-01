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

/// <summary>会员数量权益与商品寄存（单品/批量提货、退回与作废）子服务。</summary>
internal sealed class MemberQuantityRightService(
    IPersistenceSessionFactory sessionFactory,
    IWriteCoordinator writeCoordinator,
    CurrentUserSession session)
{
    private readonly IPersistenceSessionFactory _sessionFactory = sessionFactory;
    private readonly IWriteCoordinator _writeCoordinator = writeCoordinator;
    private readonly CurrentUserSession _session = session;

    // ==================== 5. 会员数量权益 (QUANTITY) ====================

    public async Task<List<MemberQuantityRightDto>> ListQuantityRightsAsync(string? keyword = null, long? memberId = null, long? brandId = null, string? status = null, CancellationToken ct = default)
    {
        EnsureAnyPermission(_session, PermissionCatalog.MemberView, PermissionCatalog.PosCashier, PermissionCatalog.OrderList);
        await using var db = await _sessionFactory.CreateSessionAsync(ct);
        var list = await db.ListMemberQuantityRightsAsync(ct);
        var members = (await db.ListMembersAsync(ct)).ToDictionary(x => x.Id);
        var brands = (await db.ListProductBrandsAsync(ct)).ToDictionary(x => x.Id, x => x.Name);

        IEnumerable<MemberQuantityRight> q = list;
        if (memberId.HasValue && memberId.Value > 0) q = q.Where(x => x.MemberId == memberId.Value);
        if (brandId.HasValue && brandId.Value > 0) q = q.Where(x => x.BrandId == brandId.Value);
        if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.Status == status.Trim().ToUpperInvariant());

        var rows = q.OrderByDescending(x => x.CreateTime).ThenByDescending(x => x.Id).Select(x =>
        {
            members.TryGetValue(x.MemberId, out var m);
            var bName = brands.TryGetValue(x.BrandId, out var bn) ? bn : $"品牌#{x.BrandId}";
            return new MemberQuantityRightDto(
                x.Id, x.MemberId, m?.Name ?? $"会员#{x.MemberId}", m?.Phone ?? string.Empty,
                x.BrandId, bName, x.TierId, x.TierName, x.GoodsId, x.GoodsName,
                x.TotalQty, x.RemainingQty, x.SalePrice, x.PayAmount,
                x.Status, FormatRightStatus(x.Status), x.Remark, x.OperatorName, x.CreateTime);
        }).ToList();

        if (!string.IsNullOrWhiteSpace(keyword))
        {
            var kw = keyword.Trim();
            rows = rows.Where(x =>
                x.MemberName.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                x.MemberPhone.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                x.BrandName.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                x.TierName.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                x.GoodsName.Contains(kw, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        return rows;
    }

    public async Task<long> PurchaseQuantityRightAsync(PurchaseQuantityRightRequest request, CancellationToken ct = default)
    {
        EnsureAnyPermission(_session, PermissionCatalog.MemberEdit, PermissionCatalog.PosCashier);
        ArgumentNullException.ThrowIfNull(request);
        var op = ResolveOperator(_session, request.OperatorName);

        return await _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var db = await _sessionFactory.CreateSessionAsync(token);
            if (!string.IsNullOrWhiteSpace(request.RequestNo))
            {
                var existing = await db.FindMemberQuantityRightByRequestNoAsync(request.RequestNo.Trim(), token);
                if (existing is not null)
                {
                    return existing.Id;
                }
            }

            await db.BeginTransactionAsync(token);
            try
            {
                var member = await db.FindMemberByIdAsync(request.MemberId, token)
                    ?? throw new BusinessException(BizErrorCode.MemberNotFound, "未找到指定会员。");
                if (member.Deleted)
                {
                    throw new BusinessException(BizErrorCode.StateConflict, "已删除会员不可购买数量权益。");
                }

                string? goodsName = null;
                if (request.GoodsId.HasValue && request.GoodsId.Value > 0)
                {
                    var goods = await db.FindProductByIdAsync(request.GoodsId.Value, token);
                    goodsName = goods?.Name;
                }

                var now = DateTime.UtcNow;
                var right = MemberQuantityRight.Create(
                    member.Id, request.BrandId, request.TierId, request.TierName,
                    request.GoodsId, goodsName, request.TotalQty, request.SalePrice, request.PayAmount,
                    request.RequestNo, request.Remark, op, now);
                await db.AddMemberQuantityRightAsync(right, token);
                await db.SaveChangesAsync(token);

                await db.AddMemberQuantityRightLogAsync(MemberQuantityRightLog.Create(
                    right.Id, member.Id, "PURCHASE", right.TotalQty, right.RemainingQty,
                    request.RequestNo, op, request.Remark ?? "办理数量权益", now), token);
                await db.MarkCloudSyncOutboxAsync(member.Id, CloudMemberSyncOutbox.OpUpsert, now, token);
                await db.SaveChangesAsync(token);
                await db.CommitAsync(token);
                return right.Id;
            }
            catch
            {
                await db.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    public async Task<MemberQuantityPickupDto> PickupQuantityRightAsync(PickupQuantityRightRequest request, CancellationToken ct = default)
    {
        EnsureAnyPermission(_session, PermissionCatalog.MemberEdit, PermissionCatalog.PosCashier);
        ArgumentNullException.ThrowIfNull(request);
        var op = ResolveOperator(_session, request.OperatorName);

        return await _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var db = await _sessionFactory.CreateSessionAsync(token);
            await db.BeginTransactionAsync(token);
            try
            {
                var right = await db.FindMemberQuantityRightByIdAsync(request.RightId, token)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, "未找到指定的数量权益记录。");
                var member = await db.FindMemberByIdAsync(right.MemberId, token)
                    ?? throw new BusinessException(BizErrorCode.MemberNotFound, "未找到关联会员。");
                if (member.Deleted)
                {
                    throw new BusinessException(BizErrorCode.StateConflict, "该会员已被删除或合并，禁止执行提货。");
                }
                var goods = await db.FindProductByIdAsync(request.GoodsId, token)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, "未找到提货商品。");
                // L-03: 强校验数量权益与提货商品/品牌一致性，防止跨商品或跨品牌提货
                if (right.GoodsId is > 0 && goods.Id != right.GoodsId.Value)
                {
                    throw new BusinessException(BizErrorCode.ValidationFailed, $"提货商品【{goods.Name}】与数量权益绑定商品不一致。");
                }
                if (right.BrandId > 0 && goods.BrandId != right.BrandId)
                {
                    throw new BusinessException(BizErrorCode.ValidationFailed, $"提货商品【{goods.Name}】不属于该数量权益所属品牌。");
                }
                // L-12: 拦截已下架/停用商品提货
                EnsureGoodsActiveForPickup(goods);

                var now = DateTime.UtcNow;
                var qty = PosMath.RoundHalfUp(request.Quantity, PosMath.QuantityScale);
                right.Pickup(qty, now);

                var localNow = DateTime.Now;
                var seq = await db.NextDocumentSequenceAsync("QP", localNow.ToString("yyyyMMdd"), now, token);
                var pickupNo = DocumentSequence.ComposeOrderNo("QP", localNow, seq);

                // DEF-019: 统一写入 MP- 库存单据并展开组合套餐子品
                var mpDocNo = $"MP-{pickupNo}";
                var mpDoc = InventoryDoc.Create(mpDocNo, "MEMBER_PICKUP", op,
                    string.IsNullOrWhiteSpace(request.Remark) ? $"会员数量权益提货（{member.Name}）" : request.Remark, now);
                var (mpQty, mpCost) = await DeductBenefitPickupStockAsync(
                    db, mpDocNo, pickupNo, goods, qty, op,
                    string.IsNullOrWhiteSpace(request.Remark) ? $"会员数量权益提货（{member.Name}）" : request.Remark, now, token);
                mpDoc.SetTotals(mpQty, -mpCost, now);
                await db.AddInventoryDocAsync(mpDoc, token);

                var pickup = MemberQuantityPickup.Create(
                    pickupNo, right.Id, member.Id, goods.Id, goods.Name, goods.Barcode,
                    qty, op, request.Remark, now);
                await db.AddMemberQuantityPickupAsync(pickup, token);

                await db.AddMemberQuantityRightLogAsync(MemberQuantityRightLog.Create(
                    right.Id, member.Id, "PICKUP", -qty, right.RemainingQty,
                    pickupNo, op, $"提货 {goods.Name} ×{qty:0.##}", now), token);

                await db.MarkCloudSyncOutboxAsync(member.Id, CloudMemberSyncOutbox.OpUpsert, now, token);
                await db.SaveChangesAsync(token);
                await db.CommitAsync(token);

                return new MemberQuantityPickupDto(
                    pickup.Id, pickup.PickupNo, pickup.RightId, pickup.MemberId, member.Name,
                    pickup.GoodsId, pickup.GoodsName, pickup.GoodsBarcode,
                    pickup.Quantity, pickup.ReturnedQuantity, pickup.Quantity - pickup.ReturnedQuantity,
                    pickup.Status, "已提货", pickup.OperatorName, pickup.Remark, pickup.CreateTime);
            }
            catch
            {
                await db.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    public async Task ReturnQuantityPickupAsync(ReturnQuantityPickupRequest request, CancellationToken ct = default)
    {
        EnsureAnyPermission(_session, PermissionCatalog.MemberEdit, PermissionCatalog.PosCashier);
        ArgumentNullException.ThrowIfNull(request);
        var op = ResolveOperator(_session, request.OperatorName);

        await _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var db = await _sessionFactory.CreateSessionAsync(token);
            await db.BeginTransactionAsync(token);
            try
            {
                var pickup = await db.FindMemberQuantityPickupByIdAsync(request.PickupId, token)
                    ?? throw new BusinessException(BizErrorCode.RefundNotFound, "未找到该数量提货单。");
                var right = await db.FindMemberQuantityRightByIdAsync(pickup.RightId, token)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, "未找到关联的数量权益。");
                var goods = await db.FindProductByIdAsync(pickup.GoodsId, token)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, "未找到关联商品。");

                var now = DateTime.UtcNow;
                var retQty = PosMath.RoundHalfUp(request.ReturnQuantity, PosMath.QuantityScale);
                pickup.ApplyReturn(retQty, now);
                right.ReturnQty(retQty, now);

                // DEF-019: 统一写入 MPR- 退回单据并展开组合套餐子品回库（使用单据序列避免超 32 字符与同单多次退回冲突）
                var localNow = DateTime.Now;
                var retSeq = await db.NextDocumentSequenceAsync("MPR", localNow.ToString("yyyyMMdd"), now, token);
                var retDocNo = DocumentSequence.ComposeOrderNo("MPR", localNow, retSeq);
                var retDoc = InventoryDoc.Create(retDocNo, "MEMBER_PICKUP_RETURN", op,
                    string.IsNullOrWhiteSpace(request.Remark) ? "会员数量权益提货退回" : request.Remark, now);
                var (retDocQty, retDocCost) = await RestoreBenefitPickupStockAsync(
                    db, retDocNo, pickup.PickupNo, goods, retQty, op,
                    string.IsNullOrWhiteSpace(request.Remark) ? "会员数量权益提货退回" : request.Remark, now, token);
                retDoc.SetTotals(retDocQty, retDocCost, now);
                await db.AddInventoryDocAsync(retDoc, token);

                await db.AddMemberQuantityRightLogAsync(MemberQuantityRightLog.Create(
                    right.Id, right.MemberId, "RETURN", retQty, right.RemainingQty,
                    pickup.PickupNo, op, request.Remark ?? $"提货退回 {goods.Name} ×{retQty:0.##}", now), token);

                await db.MarkCloudSyncOutboxAsync(right.MemberId, CloudMemberSyncOutbox.OpUpsert, now, token);
                await db.SaveChangesAsync(token);
                await db.CommitAsync(token);
            }
            catch
            {
                await db.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    public async Task CancelQuantityRightAsync(long rightId, string? reason, string? operatorName = null, CancellationToken ct = default)
    {
        _session.EnsurePermission(PermissionCatalog.MemberEdit);
        var op = ResolveOperator(_session, operatorName);
        await _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var db = await _sessionFactory.CreateSessionAsync(token);
            await db.BeginTransactionAsync(token);
            try
            {
                var right = await db.FindMemberQuantityRightByIdAsync(rightId, token)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, "未找到指定的数量权益。");
                var now = DateTime.UtcNow;
                right.Cancel(reason, now);
                await db.AddMemberQuantityRightLogAsync(MemberQuantityRightLog.Create(
                    right.Id, right.MemberId, "CANCEL", 0m, right.RemainingQty, null, op, reason ?? "作废数量权益", now), token);
                await db.MarkCloudSyncOutboxAsync(right.MemberId, CloudMemberSyncOutbox.OpUpsert, now, token);
                await db.SaveChangesAsync(token);
                await db.CommitAsync(token);
            }
            catch
            {
                await db.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    public async Task<List<MemberQuantityPickupDto>> ListQuantityPickupsAsync(long? rightId = null, CancellationToken ct = default)
    {
        EnsureAnyPermission(_session, PermissionCatalog.MemberView, PermissionCatalog.PosCashier, PermissionCatalog.OrderList);
        await using var db = await _sessionFactory.CreateSessionAsync(ct);
        var list = await db.ListMemberQuantityPickupsAsync(rightId, ct);
        var members = (await db.ListMembersAsync(ct)).ToDictionary(x => x.Id, x => x.Name);
        return list.Select(x => new MemberQuantityPickupDto(
            x.Id, x.PickupNo, x.RightId, x.MemberId,
            members.TryGetValue(x.MemberId, out var mn) ? mn : $"会员#{x.MemberId}",
            x.GoodsId, x.GoodsName, x.GoodsBarcode,
            x.Quantity, x.ReturnedQuantity, x.Quantity - x.ReturnedQuantity,
            x.Status, x.Status == MemberQuantityPickup.StatusReturned ? "已全部退回" : (x.ReturnedQuantity > 0 ? "部分退回" : "已提货"),
            x.OperatorName, x.Remark, x.CreateTime)).ToList();
    }


    public async Task<QuantityPickupPreviewDto> PreviewQuantityPickupAsync(
        long memberId,
        IReadOnlyList<QuantityPickupLineInput> lines,
        CancellationToken ct = default)
    {
        EnsureAnyPermission(_session, PermissionCatalog.MemberView, PermissionCatalog.PosCashier, PermissionCatalog.OrderList);
        if (memberId <= 0 || lines is null || lines.Count == 0)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "请至少填写一项提货数量。");
        }

        await using var db = await _sessionFactory.CreateSessionAsync(ct);
        var previewLines = new List<QuantityPickupPreviewLineDto>(lines.Count);

        foreach (var line in lines)
        {
            var qty = PosMath.RoundHalfUp(line.Quantity, PosMath.QuantityScale);
            if (qty <= 0m) continue;

            var right = await db.FindMemberQuantityRightByIdAsync(line.RightId, ct)
                ?? throw new BusinessException(BizErrorCode.ValidationFailed, $"未找到寄存权益 #{line.RightId}。");
            if (right.MemberId != memberId)
            {
                throw new BusinessException(BizErrorCode.ValidationFailed, "寄存权益与当前会员不匹配。");
            }
            if (right.Status != MemberQuantityRight.StatusActive)
            {
                throw new BusinessException(BizErrorCode.StateConflict, $"寄存权益【{right.TierName}】当前状态不可提货。");
            }
            if (qty > right.RemainingQty)
            {
                throw new BusinessException(BizErrorCode.ValidationFailed, $"商品【{right.TierName}】提货数量超过剩余件数（剩余 {right.RemainingQty:0.##}）。");
            }

            var goodsId = right.GoodsId ?? 0L;
            var goods = goodsId > 0 ? await db.FindProductByIdAsync(goodsId, ct) : null;
            if (goods is null)
            {
                throw new BusinessException(BizErrorCode.ValidationFailed, $"寄存项【{right.TierName}】未关联具体商品，请使用行内「提货」指定商品。");
            }
            if (goods.Stock < qty)
            {
                throw new BusinessException(BizErrorCode.InsufficientStock, $"商品【{goods.Name}】当前实体库存不足（库存 {goods.Stock:0.##}，需提货 {qty:0.##}）。");
            }

            var picked = PosMath.RoundHalfUp(right.TotalQty - right.RemainingQty, PosMath.QuantityScale);
            var remainingAfter = PosMath.RoundHalfUp(right.RemainingQty - qty, PosMath.QuantityScale);
            previewLines.Add(new QuantityPickupPreviewLineDto(
                right.Id, goods.Id, goods.Name,
                right.TotalQty, picked, qty, remainingAfter, goods.Stock));
        }

        if (previewLines.Count == 0)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "请至少填写一项大于 0 的提货数量。");
        }

        return new QuantityPickupPreviewDto(previewLines);
    }

    /// <summary>1:1 复刻 V1.0.14 /pos/deferred-quantity/pickup：同事务批量扣减寄存权益与实体库存，生成统一提货单号。</summary>
    public async Task<BatchPickupQuantityResult> BatchPickupQuantityRightsAsync(
        BatchPickupQuantityRequest request,
        CancellationToken ct = default)
    {
        EnsureAnyPermission(_session, PermissionCatalog.MemberEdit, PermissionCatalog.PosCashier);
        ArgumentNullException.ThrowIfNull(request);
        var validLines = (request.Lines ?? []).Where(l => l.Quantity > 0m).ToList();
        if (request.MemberId <= 0 || validLines.Count == 0)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "请至少填写一项提货数量。");
        }

        var op = ResolveOperator(_session, request.OperatorName);

        return await _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var db = await _sessionFactory.CreateSessionAsync(token);
            await db.BeginTransactionAsync(token);
            try
            {
                var member = await db.FindMemberByIdAsync(request.MemberId, token)
                    ?? throw new BusinessException(BizErrorCode.MemberNotFound, "未找到指定会员。");
                if (member.Deleted)
                {
                    throw new BusinessException(BizErrorCode.StateConflict, "该会员已被删除或合并，禁止执行批量提货。");
                }
                var now = DateTime.UtcNow;
                var localNow = DateTime.Now;
                var seq = await db.NextDocumentSequenceAsync("QP", localNow.ToString("yyyyMMdd"), now, token);
                var batchPickupNo = DocumentSequence.ComposeOrderNo("QP", localNow, seq);

                var mpDocNo = $"MP-{batchPickupNo}";
                var mpDoc = InventoryDoc.Create(mpDocNo, "MEMBER_PICKUP", op,
                    string.IsNullOrWhiteSpace(request.Remark) ? $"会员商品寄存批量提货（{member.Name}）" : request.Remark, now);
                int mpTotalQty = 0;
                decimal mpTotalCost = 0m;

                var createdPickups = new List<MemberQuantityPickup>(validLines.Count);
                for (var i = 0; i < validLines.Count; i++)
                {
                    var line = validLines[i];
                    var qty = PosMath.RoundHalfUp(line.Quantity, PosMath.QuantityScale);
                    var right = await db.FindMemberQuantityRightByIdAsync(line.RightId, token)
                        ?? throw new BusinessException(BizErrorCode.ValidationFailed, $"未找到寄存权益 #{line.RightId}。");
                    if (right.MemberId != request.MemberId)
                    {
                        throw new BusinessException(BizErrorCode.ValidationFailed, "寄存权益与当前会员不匹配。");
                    }

                    var goodsId = right.GoodsId ?? 0L;
                    var goods = goodsId > 0 ? await db.FindProductByIdAsync(goodsId, token) : null;
                    if (goods is null)
                    {
                        throw new BusinessException(BizErrorCode.ValidationFailed, $"寄存项【{right.TierName}】未关联具体商品。");
                    }
                    EnsureGoodsActiveForPickup(goods);

                    right.Pickup(qty, now);
                    var rowPickupNo = validLines.Count == 1 ? batchPickupNo : $"{batchPickupNo}-{i + 1}";
                    var (lQty, lCost) = await DeductBenefitPickupStockAsync(
                        db, mpDocNo, batchPickupNo, goods, qty, op,
                        string.IsNullOrWhiteSpace(request.Remark) ? $"会员商品寄存批量提货（{member.Name}）" : request.Remark, now, token);
                    mpTotalQty += lQty;
                    mpTotalCost = PosMath.RoundHalfUp(mpTotalCost + lCost);

                    var pickup = MemberQuantityPickup.Create(
                        rowPickupNo, right.Id, member.Id, goods.Id, goods.Name, goods.Barcode,
                        qty, op, request.Remark, now);
                    await db.AddMemberQuantityPickupAsync(pickup, token);
                    createdPickups.Add(pickup);

                    await db.AddMemberQuantityRightLogAsync(MemberQuantityRightLog.Create(
                        right.Id, member.Id, "PICKUP", -qty, right.RemainingQty,
                        batchPickupNo, op, $"提货 {goods.Name} ×{qty:0.##}", now), token);
                }

                mpDoc.SetTotals(mpTotalQty, -mpTotalCost, now);
                await db.AddInventoryDocAsync(mpDoc, token);

                await db.MarkCloudSyncOutboxAsync(member.Id, CloudMemberSyncOutbox.OpUpsert, now, token);
                await db.SaveChangesAsync(token);
                await db.CommitAsync(token);

                var results = createdPickups.Select(pickup => new MemberQuantityPickupDto(
                    pickup.Id, pickup.PickupNo, pickup.RightId, pickup.MemberId, member.Name,
                    pickup.GoodsId, pickup.GoodsName, pickup.GoodsBarcode,
                    pickup.Quantity, 0m, pickup.Quantity,
                    pickup.Status, "已提货", pickup.OperatorName, pickup.Remark, pickup.CreateTime)).ToList();

                return new BatchPickupQuantityResult(batchPickupNo, results);
            }
            catch
            {
                await db.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    /// <summary>1:1 复刻 V1.0.14 /pos/amount-package/pickup-preview：选包 + 同品牌多品提货金额预览。</summary>
}