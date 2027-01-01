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

/// <summary>会员金额权益包（购包、单品/同品牌多品补差提货、整单退回与作废）子服务。</summary>
internal sealed class MemberAmountRightService(
    IPersistenceSessionFactory sessionFactory,
    IWriteCoordinator writeCoordinator,
    CurrentUserSession session)
{
    private readonly IPersistenceSessionFactory _sessionFactory = sessionFactory;
    private readonly IWriteCoordinator _writeCoordinator = writeCoordinator;
    private readonly CurrentUserSession _session = session;

    // ==================== 6. 会员金额权益 (AMOUNT) ====================

    public async Task<List<MemberAmountRightDto>> ListAmountRightsAsync(string? keyword = null, long? memberId = null, long? brandId = null, string? status = null, CancellationToken ct = default)
    {
        EnsureAnyPermission(_session, PermissionCatalog.MemberView, PermissionCatalog.PosCashier, PermissionCatalog.OrderList);
        await using var db = await _sessionFactory.CreateSessionAsync(ct);
        var list = await db.ListMemberAmountRightsAsync(ct);
        var members = (await db.ListMembersAsync(ct)).ToDictionary(x => x.Id);
        var brands = (await db.ListProductBrandsAsync(ct)).ToDictionary(x => x.Id, x => x.Name);

        IEnumerable<MemberAmountRight> q = list;
        if (memberId.HasValue && memberId.Value > 0) q = q.Where(x => x.MemberId == memberId.Value);
        if (brandId.HasValue && brandId.Value > 0) q = q.Where(x => x.BrandId == brandId.Value);
        if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.Status == status.Trim().ToUpperInvariant());

        var rows = q.OrderByDescending(x => x.CreateTime).ThenByDescending(x => x.Id).Select(x =>
        {
            members.TryGetValue(x.MemberId, out var m);
            var bName = brands.TryGetValue(x.BrandId, out var bn) ? bn : $"品牌#{x.BrandId}";
            return new MemberAmountRightDto(
                x.Id, x.MemberId, m?.Name ?? $"会员#{x.MemberId}", m?.Phone ?? string.Empty,
                x.BrandId, bName, x.PackageId, x.PackageName,
                x.TotalAmount, x.RemainingAmount, x.SalePrice, x.PayAmount,
                x.Status, FormatRightStatus(x.Status), x.Remark, x.OperatorName, x.CreateTime);
        }).ToList();

        if (!string.IsNullOrWhiteSpace(keyword))
        {
            var kw = keyword.Trim();
            rows = rows.Where(x =>
                x.MemberName.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                x.MemberPhone.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                x.BrandName.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                x.PackageName.Contains(kw, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        return rows;
    }

    public async Task<long> PurchaseAmountRightAsync(PurchaseAmountRightRequest request, CancellationToken ct = default)
    {
        EnsureAnyPermission(_session, PermissionCatalog.MemberEdit, PermissionCatalog.PosCashier);
        ArgumentNullException.ThrowIfNull(request);
        var op = ResolveOperator(_session, request.OperatorName);

        return await _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var db = await _sessionFactory.CreateSessionAsync(token);
            if (!string.IsNullOrWhiteSpace(request.RequestNo))
            {
                var existing = await db.FindMemberAmountRightByRequestNoAsync(request.RequestNo.Trim(), token);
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
                    throw new BusinessException(BizErrorCode.StateConflict, "已删除会员不可购买金额权益包。");
                }

                var now = DateTime.UtcNow;
                var localNow = DateTime.Now;
                var receiptNo = string.IsNullOrWhiteSpace(request.RequestNo)
                    ? DocumentSequence.ComposeOrderNo("AR", localNow, await db.NextDocumentSequenceAsync("AR", localNow.ToString("yyyyMMdd"), now, token))
                    : request.RequestNo.Trim();

                string? paymentsJson = null;
                if (request.Payments is { Count: > 0 })
                {
                    var norm = PaymentNormalizer.Normalize(
                        request.Payments.Select(p => new PaymentNormalizer.PaymentInput
                        {
                            PayMethodCode = p.PayMethodCode,
                            PayTag = p.PayTag,
                            OriginalAmount = p.Amount
                        }).ToList(),
                        PosMath.RoundHalfUp(request.PayAmount),
                        requireMemberForAsset: true);

                    var balancePaid = norm.Payments
                        .Where(x => x.PayMethodCode == PaymentMethod.Balance)
                        .Sum(x => x.NetAmount);
                    if (balancePaid > 0m)
                    {
                        var affected = await db.AdjustMemberBalanceAtomicallyAsync(member.Id, -balancePaid, token);
                        if (affected == 0)
                        {
                            throw new BusinessException(BizErrorCode.InsufficientBalance, "会员余额不足以支付该权益包。");
                        }

                        var balAfter = await db.GetMemberBalanceAsync(member.Id, token);
                        await db.AddMemberTransactionAsync(
                            MemberTransaction.Create(member.Id, MemberTransaction.TypeConsume, balancePaid, balAfter,
                                receiptNo, $"购买金额权益包【{request.PackageName}】", now), token);
                        await db.AddMemberLogAsync(MemberLog.Create(
                            member.Id, member.Name, member.Phone, "BALANCE", "CONSUME",
                            -balancePaid, balAfter, $"购买金额权益包【{request.PackageName}】", op, now, receiptNo, 0m), token);
                    }

                    paymentsJson = JsonSerializer.Serialize(norm.Payments.Select(p => new StoredBenefitPayment(
                        p.PayMethodCode, p.PayMethodName, p.PayTag, p.NetAmount)).ToList());
                }

                var right = MemberAmountRight.Create(
                    member.Id, request.BrandId, request.PackageId, request.PackageName,
                    request.TotalAmount, request.SalePrice, request.PayAmount,
                    receiptNo, request.Remark, op, now, paymentsJson);
                await db.AddMemberAmountRightAsync(right, token);
                await db.SaveChangesAsync(token);

                await db.AddMemberAmountRightLogAsync(MemberAmountRightLog.Create(
                    right.Id, member.Id, "PURCHASE", right.TotalAmount, right.RemainingAmount,
                    receiptNo, op, request.Remark ?? "办理金额权益包", now), token);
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

    public async Task<MemberAmountPickupDto> PickupAmountRightAsync(PickupAmountRightRequest request, CancellationToken ct = default)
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
                var right = await db.FindMemberAmountRightByIdAsync(request.RightId, token)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, "未找到指定的金额权益包。");
                var member = await db.FindMemberByIdAsync(right.MemberId, token)
                    ?? throw new BusinessException(BizErrorCode.MemberNotFound, "未找到关联会员。");
                if (member.Deleted)
                {
                    throw new BusinessException(BizErrorCode.MemberNotFound, "关联会员已删除或已合并，禁止提货。");
                }
                var goods = await db.FindProductByIdAsync(request.GoodsId, token)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, "未找到提货商品。");
                EnsureGoodsActiveForPickup(goods);
                if (right.BrandId > 0 && goods.BrandId != right.BrandId)
                {
                    throw new BusinessException(BizErrorCode.ValidationFailed, $"商品【{goods.Name}】不属于该权益包所属品牌。");
                }

                var qty = PosMath.RoundHalfUp(request.Quantity, PosMath.QuantityScale);
                var goodsAmount = PosMath.RoundHalfUp(request.GoodsAmount);
                if (qty <= 0m || goodsAmount <= 0m)
                {
                    throw new BusinessException(BizErrorCode.ValidationFailed, "提货数量与商品金额必须大于 0。");
                }

                var deductRight = Math.Min(right.RemainingAmount, goodsAmount);
                var makeupPay = PosMath.RoundHalfUp(goodsAmount - deductRight);
                var now = DateTime.UtcNow;

                right.Consume(deductRight, now);

                var localNow = DateTime.Now;
                var seq = await db.NextDocumentSequenceAsync("AP", localNow.ToString("yyyyMMdd"), now, token);
                var pickupNo = DocumentSequence.ComposeOrderNo("AP", localNow, seq);

                // STAB-14: 若补差采用会员余额支付，必须原子扣减余额并写流水，杜绝退回时凭空造余额！
                var effectiveMakeupMethod = makeupPay > 0m ? (request.MakeupPayMethod ?? "CASH") : null;
                if (makeupPay > 0m && string.Equals(effectiveMakeupMethod, PaymentMethod.Balance, StringComparison.OrdinalIgnoreCase))
                {
                    var balRows = await db.AdjustMemberBalanceAtomicallyAsync(member.Id, -makeupPay, token);
                    if (balRows == 0)
                    {
                        throw new BusinessException(BizErrorCode.InsufficientBalance, $"会员余额不足以支付补差 ¥{makeupPay:0.00}。");
                    }

                    var balAfter = await db.GetMemberBalanceAsync(member.Id, token);
                    await db.AddMemberTransactionAsync(MemberTransaction.Create(
                        member.Id, MemberTransaction.TypeConsume, makeupPay, balAfter,
                        pickupNo, $"金额权益提货补差（{goods.Name}）", now), token);
                    await db.AddMemberLogAsync(MemberLog.Create(
                        member.Id, member.Name, member.Phone, "BALANCE", "CONSUME",
                        -makeupPay, balAfter, $"金额权益提货余额补差（{pickupNo}）",
                        op, now, pickupNo, 0m), token);
                }

                // DEF-019: 写入 MP- 库存单据并展开套餐子品
                var mpDocNo = $"MP-{pickupNo}";
                var mpDoc = InventoryDoc.Create(mpDocNo, "MEMBER_PICKUP", op,
                    string.IsNullOrWhiteSpace(request.Remark) ? $"会员金额权益提货（{member.Name}）" : request.Remark, now);
                var (mpQty, mpCost) = await DeductBenefitPickupStockAsync(
                    db, mpDocNo, pickupNo, goods, qty, op,
                    string.IsNullOrWhiteSpace(request.Remark) ? $"会员金额权益提货（{member.Name}）" : request.Remark, now, token);
                mpDoc.SetTotals(mpQty, -mpCost, now);
                await db.AddInventoryDocAsync(mpDoc, token);

                var pickup = MemberAmountPickup.Create(
                    pickupNo, right.Id, member.Id, goods.Id, goods.Name, goods.Barcode,
                    qty, goodsAmount, deductRight, makeupPay,
                    effectiveMakeupMethod,
                    op, request.Remark, now);
                await db.AddMemberAmountPickupAsync(pickup, token);

                await db.AddMemberAmountRightLogAsync(MemberAmountRightLog.Create(
                    right.Id, member.Id, "PICKUP", -deductRight, right.RemainingAmount,
                    pickupNo, op, $"提货 {goods.Name}（扣权益¥{deductRight:0.00}，补差¥{makeupPay:0.00}）", now), token);

                await db.MarkCloudSyncOutboxAsync(member.Id, CloudMemberSyncOutbox.OpUpsert, now, token);
                await db.SaveChangesAsync(token);
                await db.CommitAsync(token);

                return new MemberAmountPickupDto(
                    pickup.Id, pickup.PickupNo, pickup.RightId, pickup.MemberId, member.Name,
                    pickup.GoodsId, pickup.GoodsName, pickup.GoodsBarcode,
                    pickup.Quantity, pickup.GoodsAmount, pickup.DeductedRightAmount,
                    pickup.MakeupPayAmount, pickup.MakeupPayMethod,
                    pickup.Status, "已提货", pickup.OperatorName, pickup.Remark, pickup.CreateTime);
            }
            catch
            {
                await db.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    /// <summary>DEF-019 / DEF-020: AMOUNT 提货单整单退回（按整张提货单号原子回滚全部明细、权益抵扣、补差余额及库存单据 MPR-）。</summary>
    public async Task RefundAmountPickupAsync(long pickupId, string? reason, string? operatorName = null, CancellationToken ct = default)
    {
        _session.EnsurePermission(PermissionCatalog.MemberEdit);
        var op = ResolveOperator(_session, operatorName);
        await _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var db = await _sessionFactory.CreateSessionAsync(token);
            await db.BeginTransactionAsync(token);
            try
            {
                var anchor = await db.FindMemberAmountPickupByIdAsync(pickupId, token)
                    ?? throw new BusinessException(BizErrorCode.RefundNotFound, "未找到该金额权益提货单。");
                var basePickupNo = ExtractBasePickupNo(anchor.PickupNo);
                var batchPickups = await db.ListMemberAmountPickupsByBatchNoAsync(basePickupNo, token);
                if (batchPickups.Count == 0)
                {
                    batchPickups = [anchor];
                }

                var right = await db.FindMemberAmountRightByIdAsync(anchor.RightId, token)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, "未找到关联的金额权益包。");
                var member = await db.FindMemberByIdAsync(right.MemberId, token);

                var now = DateTime.UtcNow;
                var localNow = DateTime.Now;
                // L-12: 使用独立文档序列号生成 MPR 单据号，避免复用旧提货单号发生唯一索引冲突
                var mprSeq = await db.NextDocumentSequenceAsync("MPR", localNow.ToString("yyyyMMdd"), now, token);
                var returnDocNo = DocumentSequence.ComposeOrderNo("MPR", localNow, mprSeq);
                var returnDoc = InventoryDoc.Create(returnDocNo, "MEMBER_PICKUP_RETURN", op,
                    string.IsNullOrWhiteSpace(reason) ? $"金额权益提货整单退回({basePickupNo})" : reason, now);
                decimal totalDocCost = 0m;
                int totalDocQty = 0;
                decimal totalRightRestore = 0m;
                var trackedBatch = new List<MemberAmountPickup>(batchPickups.Count);

                foreach (var item in batchPickups)
                {
                    var tracked = item.Id == anchor.Id ? anchor : await db.FindMemberAmountPickupByIdAsync(item.Id, token);
                    if (tracked is null) continue;
                    tracked.MarkFullRefunded(reason, now); // 重复退回抛 RefundRepeat
                    trackedBatch.Add(tracked);
                    totalRightRestore = PosMath.RoundHalfUp(totalRightRestore + tracked.DeductedRightAmount);

                    var goods = await db.FindProductByIdAsync(tracked.GoodsId, token)
                        ?? throw new BusinessException(BizErrorCode.ValidationFailed, "未找到关联商品。");
                    var (lineQty, lineCost) = await RestoreBenefitPickupStockAsync(
                        db, returnDocNo, basePickupNo, goods, tracked.Quantity, op,
                        string.IsNullOrWhiteSpace(reason) ? "金额权益提货整单退回" : reason, now, token);
                    totalDocQty += lineQty;
                    totalDocCost = PosMath.RoundHalfUp(totalDocCost + lineCost);
                }

                // DEF-020: 按整批提货单去重解析补差余额支付（多品批次仅首行存整单 PaymentsJson，禁止逐行重复累加）
                decimal balanceRefund = 0m;
                var batchPaymentsJson = trackedBatch.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x.PaymentsJson))?.PaymentsJson;
                if (!string.IsNullOrWhiteSpace(batchPaymentsJson))
                {
                    try
                    {
                        var pays = JsonSerializer.Deserialize<List<StoredBenefitPayment>>(batchPaymentsJson);
                        if (pays is not null)
                        {
                            balanceRefund = PosMath.RoundHalfUp(pays
                                .Where(p => string.Equals(p.PayMethodCode, PaymentMethod.Balance, StringComparison.OrdinalIgnoreCase))
                                .Sum(p => p.Amount));
                        }
                    }
                    catch { /* ignore malformed json */ }
                }
                else
                {
                    foreach (var tracked in trackedBatch)
                    {
                        if (tracked.MakeupPayAmount > 0m && string.Equals(tracked.MakeupPayMethod, PaymentMethod.Balance, StringComparison.OrdinalIgnoreCase))
                        {
                            balanceRefund = PosMath.RoundHalfUp(balanceRefund + tracked.MakeupPayAmount);
                        }
                    }
                }

                returnDoc.SetTotals(totalDocQty, totalDocCost, now);
                await db.AddInventoryDocAsync(returnDoc, token);

                if (totalRightRestore > 0m)
                {
                    right.RestoreAmount(totalRightRestore, now);
                }

                // DEF-020: 退回提货时扣除的会员余额补差资金
                if (balanceRefund > 0m)
                {
                    await db.AdjustMemberBalanceAtomicallyAsync(right.MemberId, balanceRefund, token);
                    var balAfter = await db.GetMemberBalanceAsync(right.MemberId, token);
                    await db.AddMemberTransactionAsync(MemberTransaction.Create(
                        right.MemberId, MemberTransaction.TypeRefund, balanceRefund, balAfter,
                        basePickupNo, "金额权益提货整单退回返还余额补差", now), token);
                    if (member is not null)
                    {
                        await db.AddMemberLogAsync(MemberLog.Create(
                            member.Id, member.Name, member.Phone, "BALANCE", "REFUND",
                            balanceRefund, balAfter, $"金额权益提货整单退回（{basePickupNo}）返还补差余额",
                            op, now, basePickupNo, 0m), token);
                    }
                }

                await db.AddMemberAmountRightLogAsync(MemberAmountRightLog.Create(
                    right.Id, right.MemberId, "REFUND", totalRightRestore, right.RemainingAmount,
                    basePickupNo, op, reason ?? $"金额权益提货整单退回（返还权益¥{totalRightRestore:0.00}，返还余额¥{balanceRefund:0.00}）", now), token);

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


    public async Task CancelAmountRightAsync(long rightId, string? reason, string? operatorName = null, CancellationToken ct = default)
    {
        EnsureAnyPermission(_session, PermissionCatalog.MemberEdit);
        var op = ResolveOperator(_session, operatorName);
        await _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var db = await _sessionFactory.CreateSessionAsync(token);
            await db.BeginTransactionAsync(token);
            try
            {
                var right = await db.FindMemberAmountRightByIdAsync(rightId, token)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, "未找到指定的金额权益包。");
                var now = DateTime.UtcNow;
                right.Cancel(reason, now);
                await db.AddMemberAmountRightLogAsync(MemberAmountRightLog.Create(
                    right.Id, right.MemberId, "CANCEL", 0m, right.RemainingAmount, null, op, reason ?? "作废金额权益包", now), token);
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

    public async Task<List<MemberAmountPickupDto>> ListAmountPickupsAsync(long? rightId = null, CancellationToken ct = default)
    {
        EnsureAnyPermission(_session, PermissionCatalog.MemberView, PermissionCatalog.PosCashier, PermissionCatalog.OrderList);
        await using var db = await _sessionFactory.CreateSessionAsync(ct);
        var list = await db.ListMemberAmountPickupsAsync(rightId, ct);
        var members = (await db.ListMembersAsync(ct)).ToDictionary(x => x.Id, x => x.Name);
        return list.Select(x => new MemberAmountPickupDto(
            x.Id, x.PickupNo, x.RightId, x.MemberId,
            members.TryGetValue(x.MemberId, out var mn) ? mn : $"会员#{x.MemberId}",
            x.GoodsId, x.GoodsName, x.GoodsBarcode,
            x.Quantity, x.GoodsAmount, x.DeductedRightAmount, x.MakeupPayAmount, x.MakeupPayMethod,
            x.Status, x.Status == MemberAmountPickup.StatusRefunded ? "已全额退回" : "已提货",
            x.OperatorName, x.Remark, x.CreateTime)).ToList();
    }


    public async Task<AmountPickupPreviewDto> PreviewAmountPickupAsync(
        long memberId,
        long amountRightId,
        IReadOnlyList<AmountPickupLineInput> lines,
        CancellationToken ct = default)
    {
        EnsureAnyPermission(_session, PermissionCatalog.MemberView, PermissionCatalog.PosCashier, PermissionCatalog.OrderList);
        await using var db = await _sessionFactory.CreateSessionAsync(ct);
        return await BuildAmountPickupPreviewAsync(db, memberId, amountRightId, lines, ct);
    }

    /// <summary>1:1 复刻 V1.0.14 /pos/amount-package/pickup：同品牌多品原子出库 + 权益抵扣 + 补差组合支付。</summary>
    public async Task<BatchPickupAmountResult> BatchPickupAmountRightAsync(
        BatchPickupAmountRequest request,
        CancellationToken ct = default)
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
                var preview = await BuildAmountPickupPreviewAsync(db, request.MemberId, request.AmountRightId, request.Lines, token);
                var right = await db.FindMemberAmountRightByIdAsync(request.AmountRightId, token)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, "未找到指定的金额权益包。");
                var member = await db.FindMemberByIdAsync(request.MemberId, token)
                    ?? throw new BusinessException(BizErrorCode.MemberNotFound, "未找到关联会员。");
                if (member.Deleted)
                {
                    throw new BusinessException(BizErrorCode.StateConflict, "该会员已被删除或合并，禁止执行批量提货。");
                }

                var now = DateTime.UtcNow;
                var localNow = DateTime.Now;
                var seq = await db.NextDocumentSequenceAsync("AP", localNow.ToString("yyyyMMdd"), now, token);
                var batchPickupNo = DocumentSequence.ComposeOrderNo("AP", localNow, seq);

                string? paymentsJson = null;
                string? primaryPayMethod = null;
                if (preview.SupplementAmount > 0m)
                {
                    if (request.Payments is null || request.Payments.Count == 0)
                    {
                        throw new BusinessException(BizErrorCode.ValidationFailed, $"本次提货需补差 ¥{preview.SupplementAmount:0.00}，请录入支付明细。");
                    }

                    var norm = PaymentNormalizer.Normalize(
                        request.Payments.Select(p => new PaymentNormalizer.PaymentInput
                        {
                            PayMethodCode = p.PayMethodCode,
                            PayTag = p.PayTag,
                            OriginalAmount = p.Amount
                        }).ToList(),
                        preview.SupplementAmount,
                        requireMemberForAsset: true);

                    primaryPayMethod = norm.Payments.FirstOrDefault()?.PayMethodCode;
                    paymentsJson = JsonSerializer.Serialize(norm.Payments.Select(p => new StoredBenefitPayment(
                        p.PayMethodCode, p.PayMethodName, p.PayTag, p.NetAmount)).ToList());

                    var balancePaid = norm.Payments
                        .Where(x => x.PayMethodCode == PaymentMethod.Balance)
                        .Sum(x => x.NetAmount);
                    if (balancePaid > 0m)
                    {
                        var affected = await db.AdjustMemberBalanceAtomicallyAsync(member.Id, -balancePaid, token);
                        if (affected == 0)
                        {
                            throw new BusinessException(BizErrorCode.InsufficientBalance, "会员余额不足以支付补差金额。");
                        }

                        var balAfter = await db.GetMemberBalanceAsync(member.Id, token);
                        await db.AddMemberTransactionAsync(
                            MemberTransaction.Create(member.Id, MemberTransaction.TypeConsume, balancePaid, balAfter,
                                batchPickupNo, "金额权益提货余额补差", now), token);
                        await db.AddMemberLogAsync(MemberLog.Create(
                            member.Id, member.Name, member.Phone, "BALANCE", "CONSUME",
                            -balancePaid, balAfter, $"金额权益提货补差（{batchPickupNo}）", op, now, batchPickupNo, 0m), token);
                    }
                }

                if (preview.RightDeductAmount > 0m)
                {
                    right.Consume(preview.RightDeductAmount, now);
                }

                var mpDocNo = $"MP-{batchPickupNo}";
                var mpDoc = InventoryDoc.Create(mpDocNo, "MEMBER_PICKUP", op,
                    string.IsNullOrWhiteSpace(request.Remark) ? $"会员金额权益提货（{member.Name}）" : request.Remark, now);
                int mpTotalQty = 0;
                decimal mpTotalCost = 0m;

                var remainingDeductToAllocate = preview.RightDeductAmount;
                var createdPickups = new List<MemberAmountPickup>(preview.Lines.Count);
                for (var i = 0; i < preview.Lines.Count; i++)
                {
                    var line = preview.Lines[i];
                    var goods = await db.FindProductByIdAsync(line.GoodsId, token)
                        ?? throw new BusinessException(BizErrorCode.ValidationFailed, $"未找到商品 #{line.GoodsId}。");
                    EnsureGoodsActiveForPickup(goods);
                    var (lQty, lCost) = await DeductBenefitPickupStockAsync(
                        db, mpDocNo, batchPickupNo, goods, line.Quantity, op,
                        string.IsNullOrWhiteSpace(request.Remark) ? $"会员金额权益提货（{member.Name}）" : request.Remark, now, token);
                    mpTotalQty += lQty;
                    mpTotalCost = PosMath.RoundHalfUp(mpTotalCost + lCost);

                    var lineDeduct = Math.Min(remainingDeductToAllocate, line.LineAmount);
                    remainingDeductToAllocate = PosMath.RoundHalfUp(remainingDeductToAllocate - lineDeduct);
                    var lineMakeup = PosMath.RoundHalfUp(line.LineAmount - lineDeduct);
                    var rowPickupNo = preview.Lines.Count == 1 ? batchPickupNo : $"{batchPickupNo}-{i + 1}";

                    var pickup = MemberAmountPickup.Create(
                        rowPickupNo, right.Id, member.Id, goods.Id, goods.Name, goods.Barcode,
                        line.Quantity, line.LineAmount, lineDeduct, lineMakeup,
                        lineMakeup > 0m ? primaryPayMethod : null,
                        op, request.Remark, now,
                        i == 0 ? paymentsJson : null);
                    await db.AddMemberAmountPickupAsync(pickup, token);
                    createdPickups.Add(pickup);
                }

                mpDoc.SetTotals(mpTotalQty, -mpTotalCost, now);
                await db.AddInventoryDocAsync(mpDoc, token);

                await db.AddMemberAmountRightLogAsync(MemberAmountRightLog.Create(
                    right.Id, member.Id, "PICKUP", -preview.RightDeductAmount, right.RemainingAmount,
                    batchPickupNo, op,
                    $"提货 {preview.Lines.Count} 项商品（扣权益¥{preview.RightDeductAmount:0.00}，补差¥{preview.SupplementAmount:0.00}）", now), token);

                await db.MarkCloudSyncOutboxAsync(member.Id, CloudMemberSyncOutbox.OpUpsert, now, token);
                await db.SaveChangesAsync(token);
                await db.CommitAsync(token);

                var results = createdPickups.Select(pickup => new MemberAmountPickupDto(
                    pickup.Id, pickup.PickupNo, pickup.RightId, pickup.MemberId, member.Name,
                    pickup.GoodsId, pickup.GoodsName, pickup.GoodsBarcode,
                    pickup.Quantity, pickup.GoodsAmount, pickup.DeductedRightAmount,
                    pickup.MakeupPayAmount, pickup.MakeupPayMethod,
                    pickup.Status, "已提货", pickup.OperatorName, pickup.Remark, pickup.CreateTime)).ToList();

                return new BatchPickupAmountResult(
                    batchPickupNo, preview.GoodsAmount, preview.RightDeductAmount,
                    preview.SupplementAmount, right.RemainingAmount, results);
            }
            catch
            {
                await db.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    private static async Task<AmountPickupPreviewDto> BuildAmountPickupPreviewAsync(
        IPersistenceSession db,
        long memberId,
        long amountRightId,
        IReadOnlyList<AmountPickupLineInput> lines,
        CancellationToken ct)
    {
        if (memberId <= 0 || amountRightId <= 0 || lines is null || lines.Count == 0)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "请选择权益包并添加至少一件同品牌商品。");
        }

        var right = await db.FindMemberAmountRightByIdAsync(amountRightId, ct)
            ?? throw new BusinessException(BizErrorCode.ValidationFailed, "未找到指定的品牌权益包。");
        if (right.MemberId != memberId)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "权益包与当前会员不匹配。");
        }
        if (right.Status != MemberAmountRight.StatusActive || right.RemainingAmount <= 0m)
        {
            throw new BusinessException(BizErrorCode.StateConflict, "该品牌权益包当前不可使用或余额为 0。");
        }

        // 获取会员在该品牌的等级价（如有配置则按品牌等级价，否则按零售价）
        var memberLevels = await db.ListMemberBrandLevelsByMemberAsync(memberId, ct);
        var brandLevelCode = memberLevels
            .FirstOrDefault(x => string.Equals(x.Brand, right.BrandId.ToString(), StringComparison.OrdinalIgnoreCase))
            ?.LevelCode;
        var allSkuPrices = !string.IsNullOrWhiteSpace(brandLevelCode)
            ? await db.ListSkuLevelPricesAsync(ct)
            : [];

        var previewLines = new List<AmountPickupPreviewLineDto>(lines.Count);
        decimal goodsAmount = 0m;
        foreach (var line in lines)
        {
            var qty = PosMath.RoundHalfUp(line.Quantity, PosMath.QuantityScale);
            if (qty <= 0m) continue;

            var goods = await db.FindProductByIdAsync(line.GoodsId, ct)
                ?? throw new BusinessException(BizErrorCode.ValidationFailed, $"未找到商品 #{line.GoodsId}。");
            if (right.BrandId > 0 && goods.BrandId != right.BrandId)
            {
                throw new BusinessException(BizErrorCode.ValidationFailed, $"商品【{goods.Name}】不属于所选权益包品牌，不可使用该权益包提货。");
            }
            if (goods.Stock < qty)
            {
                throw new BusinessException(BizErrorCode.InsufficientStock, $"商品【{goods.Name}】库存不足（当前 {goods.Stock:0.##}，需提货 {qty:0.##}）。");
            }

            var unitPrice = goods.SalePrice;
            if (!string.IsNullOrWhiteSpace(brandLevelCode))
            {
                var lp = allSkuPrices.FirstOrDefault(x => x.SkuId == goods.Id &&
                    string.Equals(x.LevelCode, brandLevelCode, StringComparison.OrdinalIgnoreCase));
                if (lp is not null && lp.MemberPrice > 0m && lp.MemberPrice <= goods.SalePrice)
                {
                    unitPrice = lp.MemberPrice;
                }
            }

            var lineAmt = PosMath.RoundHalfUp(unitPrice * qty);
            goodsAmount = PosMath.RoundHalfUp(goodsAmount + lineAmt);
            previewLines.Add(new AmountPickupPreviewLineDto(
                goods.Id, goods.Name, goods.Barcode, qty, unitPrice, lineAmt, goods.Stock));
        }

        if (previewLines.Count == 0)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "请至少添加一件大于 0 的提货商品。");
        }

        var rightDeduct = Math.Min(right.RemainingAmount, goodsAmount);
        var supplement = PosMath.RoundHalfUp(Math.Max(0m, goodsAmount - rightDeduct));
        var remainingAfter = PosMath.RoundHalfUp(right.RemainingAmount - rightDeduct);

        return new AmountPickupPreviewDto(
            right.Id, goodsAmount, rightDeduct, supplement, remainingAfter, previewLines);
    }

}