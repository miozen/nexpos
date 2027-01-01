using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using NexPOS.Application.Abstractions;
using NexPOS.Application.System;
using NexPOS.Domain.CloudSync;
using NexPOS.Domain.Goods;
using NexPOS.Domain.Members;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;

namespace NexPOS.Application.Members;

/// <summary>
/// 会员档案域用例：按 D-022/D-026 完整迁移旧版会员档案页后端能力。
/// 所有入口在 Application 层做权限校验；界面仅控制菜单与按钮可见性。
/// </summary>
public sealed class MemberManagementService
{
    private const int DefaultVoucherRuleId = 1;
    private static readonly string[] RankOrderFields = { "consumeAmount", "balance", "consumeTimes" };
    private static readonly string[] AllowedSortFields = { "consumeAmount", "consumeTimes", "cancelTimes", "updateTime" };

    private readonly IPersistenceSessionFactory _sessionFactory;
    private readonly IWriteCoordinator _writeCoordinator;
    private readonly CurrentUserSession _currentUser;
    private readonly ILogger<MemberManagementService> _logger;

    public MemberManagementService(
        IPersistenceSessionFactory sessionFactory,
        IWriteCoordinator writeCoordinator,
        CurrentUserSession currentUser,
        ILogger<MemberManagementService> logger)
    {
        _sessionFactory = sessionFactory;
        _writeCoordinator = writeCoordinator;
        _currentUser = currentUser;
        _logger = logger;
    }

    // ---------- 查询 ----------

    public Task<MemberCatalogView> GetCatalogAsync(CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.MemberView);
        return ReadAsync(async session =>
        {
            var brands = await session.ListProductBrandsAsync(ct);
            var levels = await session.ListMemberLevelsAsync(ct);
            return new MemberCatalogView(
                brands.OrderBy(x => x.Name, StringComparer.Ordinal)
                    .Select(x => new MemberBrandOptionView(x.Id.ToString(), x.Name, x.GetOpenLevels().ToList())).ToList(),
                levels.OrderBy(x => x.SortOrder).ThenBy(x => x.LevelCode, StringComparer.Ordinal)
                    .Select(x => new MemberLevelOptionView(x.LevelCode, x.DisplayName, x.Enabled)).ToList());
        }, ct);
    }

    public Task<MemberListResult> ListMembersAsync(MemberQuery query, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.MemberView);
        query ??= new MemberQuery(null, null, null, null);
        var page = Math.Max(1, query.Page);
        var size = Math.Clamp(query.Size, 1, 200);

        return ReadAsync(async session =>
        {
            var kw = query.Keyword?.Trim();
            var members = (await session.ListMembersAsync(ct))
                .Where(x => !x.Deleted)
                .Where(x => string.IsNullOrWhiteSpace(kw) ||
                            x.Name.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                            x.Phone.Contains(kw, StringComparison.OrdinalIgnoreCase))
                .Where(x => string.IsNullOrWhiteSpace(query.Code) || x.Code == query.Code.Trim())
                .Where(x => string.IsNullOrWhiteSpace(query.Name) || x.Name.Contains(query.Name.Trim(), StringComparison.OrdinalIgnoreCase))
                .Where(x => string.IsNullOrWhiteSpace(query.Phone) || x.Phone.Contains(query.Phone.Trim(), StringComparison.OrdinalIgnoreCase))
                .Where(x => string.IsNullOrWhiteSpace(query.Type) || x.Type == query.Type.Trim())
                .ToList();

            var field = NormalizeSortField(query.OrderBy);
            var desc = !string.Equals(query.OrderDirection, "asc", StringComparison.OrdinalIgnoreCase);
            members = field switch
            {
                "consumeamount" => (desc ? members.OrderByDescending(x => x.ConsumeAmount) : members.OrderBy(x => x.ConsumeAmount)).ToList(),
                "consumetimes" => (desc ? members.OrderByDescending(x => x.ConsumeTimes) : members.OrderBy(x => x.ConsumeTimes)).ToList(),
                "canceltimes" => (desc ? members.OrderByDescending(x => x.CancelTimes) : members.OrderBy(x => x.CancelTimes)).ToList(),
                _ => (desc ? members.OrderByDescending(x => x.UpdateTime) : members.OrderBy(x => x.UpdateTime)).ToList()
            };

            var total = members.Count;
            var paged = members.Skip((page - 1) * size).Take(size).ToList();
            var views = await BuildMemberViewsAsync(session, paged, ct);
            return new MemberListResult(views, total, page, size);
        }, ct);
    }

    public Task<MemberView?> GetDetailAsync(long id, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.MemberView);
        return ReadAsync(async session =>
        {
            var member = await session.FindMemberByIdAsync(id, ct);
            if (member is null)
            {
                return null;
            }
            var views = await BuildMemberViewsAsync(session, new[] { member }, ct);
            return views[0];
        }, ct);
    }

    // 对齐旧版 POS 搜会员 /ums/member/pos-search：
    // 仅按姓名或手机号模糊匹配（不查卡号），返回全部命中候选，不排序、不截断。
    // 纯数字最少 4 位的输入拦截属于旧版前端规则，放在 Desktop 层。
    public Task<List<MemberView>> SearchMembersAsync(string keyword, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.MemberView);
        var term = (keyword ?? string.Empty).Trim();
        return ReadAsync(async session =>
        {
            var members = (await session.ListMembersAsync(ct))
                .Where(x => !x.Deleted)
                .Where(x => term.Length == 0 || x.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                            x.Phone.Contains(term, StringComparison.OrdinalIgnoreCase))
                .OrderBy(x => x.Id)
                .ToList();
            return await BuildMemberViewsAsync(session, members, ct);
        }, ct);
    }

    public Task<List<MemberView>> GetDormantAsync(int days, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.MemberView);
        if (days <= 0)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "天数参数异常");
        }

        var threshold = DateTime.UtcNow.AddDays(-days);
        return ReadAsync(async session =>
        {
            var members = (await session.ListMembersAsync(ct))
                .Where(x => !x.Deleted)
                .Where(x => (x.LastVisitTime.HasValue && x.LastVisitTime.Value <= threshold) ||
                            (!x.LastVisitTime.HasValue && x.CreateTime <= threshold))
                .OrderByDescending(x => x.ConsumeAmount)
                .Take(100)
                .ToList();
            return await BuildMemberViewsAsync(session, members, ct);
        }, ct);
    }

    public Task<List<MemberRankView>> GetRanksAsync(string kind, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.MemberView);
        if (!RankOrderFields.Contains(kind, StringComparer.OrdinalIgnoreCase))
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "排行榜类型不支持。");
        }

        return ReadAsync(async session =>
        {
            var members = (await session.ListMembersAsync(ct)).Where(x => !x.Deleted).ToList();
            return kind.ToLowerInvariant() switch
            {
                "consumeamount" => members.OrderByDescending(x => x.ConsumeAmount).Take(50)
                    .Select(x => new MemberRankView(x.Id, x.Name, x.Phone, x.ConsumeAmount, x.ConsumeTimes)).ToList(),
                "balance" => members.OrderByDescending(x => x.Balance).Take(50)
                    .Select(x => new MemberRankView(x.Id, x.Name, x.Phone, x.Balance, x.ConsumeTimes)).ToList(),
                _ => members.OrderByDescending(x => x.ConsumeTimes).Take(50)
                    .Select(x => new MemberRankView(x.Id, x.Name, x.Phone, x.ConsumeAmount, x.ConsumeTimes)).ToList()
            };
        }, ct);
    }

    public Task<List<MemberConsumeOrderView>> GetConsumeOrdersAsync(long memberId, int take = 100, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.MemberView);
        var size = Math.Clamp(take, 1, 500);
        return ReadAsync(async session =>
        {
            return (await session.ListSalesOrdersAsync(ct))
                .Where(x => x.MemberId == memberId && x.Status != "CLOSED")
                .OrderByDescending(x => x.PaymentTime)
                .Take(size)
                .Select(x => new MemberConsumeOrderView(
                    x.OrderNo, x.PaymentTime, x.Status, x.TotalAmount,
                    x.PayAmount, x.FinalSalesAmount, x.ActualCouponDeduct, x.Remark))
                .ToList();
        }, ct);
    }

    public Task<List<MemberGoodsRankView>> GetTop20GoodsAsync(long memberId, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.MemberView);
        return ReadAsync(async session =>
        {
            var statuses = new[] { "PAID", "PARTIAL_REFUNDED", "REFUNDED", "RETURN" };
            var orders = (await session.ListSalesOrdersAsync(ct))
                .Where(x => x.MemberId == memberId && statuses.Contains(x.Status))
                .Select(x => x.OrderNo)
                .ToHashSet(StringComparer.Ordinal);
            return (await session.ListSalesOrderItemsAsync(ct))
                .Where(x => orders.Contains(x.OrderNo))
                .GroupBy(x => new { x.GoodsId, x.GoodsName })
                .Select(g => new MemberGoodsRankView(g.Key.GoodsName, (int)g.Sum(x => x.Quantity - x.ReturnQuantity)))
                .Where(x => x.BuyCount > 0)
                .OrderByDescending(x => x.BuyCount)
                .Take(20)
                .ToList();
        }, ct);
    }

    public Task<MemberLogResult> QueryLogsAsync(MemberLogQuery query, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.MemberView);
        query ??= new MemberLogQuery(null, null, null, null);
        var page = Math.Max(1, query.Page);
        var size = Math.Clamp(query.Size, 1, 200);

        return ReadAsync(async session =>
        {
            long? memberId = query.MemberId;
            if (!string.IsNullOrWhiteSpace(query.Phone))
            {
                var member = await session.FindMemberByPhoneAsync(query.Phone, ct);
                memberId = member?.Id ?? -1L;
            }

            var logs = (await session.ListMemberLogsAsync(ct))
                .Where(x => !memberId.HasValue || x.MemberId == memberId.Value)
                .Where(x => string.IsNullOrWhiteSpace(query.Type) || x.Type == query.Type.Trim())
                .Where(x => string.IsNullOrWhiteSpace(query.OperateType) || x.OperateType == query.OperateType.Trim())
                .OrderByDescending(x => x.CreateTime)
                .ToList();

            var total = logs.Count;
            var items = logs.Skip((page - 1) * size).Take(size)
                .Select(x => new MemberLogView(x.Id, x.MemberId, x.MemberName, x.MemberPhone, x.Type, x.OperateType,
                    x.Amount, x.AfterAmount, x.Remark, x.CreateBy, x.CreateTime, x.OrderNo, x.RealAmount))
                .ToList();
            return new MemberLogResult(items, total, page, size);
        }, ct);
    }

    // ---------- 写入 ----------

    public Task<long> UpsertAsync(MemberUpsertRequest request, CancellationToken ct = default)
    {
        var isEdit = request.Id.HasValue;
        _currentUser.EnsurePermission(isEdit ? PermissionCatalog.MemberEdit : PermissionCatalog.MemberAdd);
        var operatorName = CurrentOperator();

        return _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            await session.BeginTransactionAsync(token);
            try
            {
                MemberProfile member;
                if (request.Id.HasValue)
                {
                    member = await session.FindMemberByIdAsync(request.Id.Value, token)
                        ?? throw new BusinessException(BizErrorCode.MemberNotFound, "会员不存在或已被删除");
                    if (member.Deleted)
                    {
                        throw new BusinessException(BizErrorCode.StateConflict, "会员已被删除或合并，禁止编辑。");
                    }
                    member.Update(request.Name, request.Type, request.Phone, request.Province ?? string.Empty,
                        request.City ?? string.Empty, request.District ?? string.Empty, request.Address ?? string.Empty,
                        request.Coupon, request.Remark ?? string.Empty, operatorName, DateTime.UtcNow);
                }
                else
                {
                    var code = await GenerateCodeAsync(session, token);
                    member = MemberProfile.Create(code, request.Name, request.Type, request.Phone,
                        request.Province ?? string.Empty, request.City ?? string.Empty, request.District ?? string.Empty,
                        request.Address ?? string.Empty, 0m, request.Remark ?? string.Empty, operatorName, DateTime.UtcNow);
                    await session.AddMemberAsync(member, token);
                }

                await session.SaveChangesAsync(token);
                await SaveBrandLevelsAsync(session, member.Id, request.BrandLevels, token);
                await session.MarkCloudSyncOutboxAsync(member.Id, CloudMemberSyncOutbox.OpUpsert, DateTime.UtcNow, token);
                await session.SaveChangesAsync(token);
                await session.CommitAsync(token);
                return member.Id;
            }
            catch
            {
                await session.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    public Task DeleteAsync(IReadOnlyList<long> ids, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.MemberDelete);
        var operatorName = CurrentOperator();

        return _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            if (ids is null || ids.Count == 0)
            {
                return;
            }

            await using var session = await _sessionFactory.CreateSessionAsync(token);
            await session.BeginTransactionAsync(token);
            try
            {
                var idSet = ids.ToHashSet();
                var members = await session.FindMembersByIdsAsync(idSet, token);
                if (members.Count == 0)
                {
                    await session.CommitAsync(token);
                    return;
                }

                var coupons = await session.ListMemberCouponsAsync(token);
                var logs = await session.ListMemberLogsAsync(token);
                var rechargeOrders = await session.ListRechargeOrdersAsync(token);
                var brandLevels = await session.ListMemberBrandLevelsAsync(token);
                var quantityRights = await session.ListMemberQuantityRightsAsync(token);
                var amountRights = await session.ListMemberAmountRightsAsync(token);
                var targetPlans = await session.ListMemberTargetPlansAsync(token);
                var salesOrders = await session.ListSalesOrdersAsync(token);

                foreach (var member in members)
                {
                    RejectIfNeeded(member.HasNonZeroBalanceOrCoupon(), member.Id, "仍有余额或券额度");
                    RejectIfNeeded(rechargeOrders.Any(x => x.MemberId == member.Id) || logs.Any(x => x.MemberId == member.Id),
                        member.Id, "存在充值或资产流水");
                    RejectIfNeeded(coupons.Any(x => x.MemberId == member.Id), member.Id, "存在会员券记录");
                    RejectIfNeeded(brandLevels.Any(x => x.MemberId == member.Id), member.Id, "存在品牌等级记录");
                    RejectIfNeeded(quantityRights.Any(x => x.MemberId == member.Id) ||
                                   amountRights.Any(x => x.MemberId == member.Id) ||
                                   targetPlans.Any(x => x.MemberId == member.Id),
                        member.Id, "存在会员权益或目标计划");
                    RejectIfNeeded(salesOrders.Any(x => x.MemberId == member.Id), member.Id, "存在订单记录");
                }

                foreach (var member in members)
                {
                    member.MarkDeleted(operatorName, DateTime.UtcNow);
                    await session.MarkCloudSyncOutboxAsync(member.Id, CloudMemberSyncOutbox.OpTombstone, DateTime.UtcNow, token);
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

    public Task<string> ImportMembersAsync(IReadOnlyList<MemberImportRow> rows, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.MemberAdd);
        var operatorName = CurrentOperator();

        return _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            if (rows is null || rows.Count == 0)
            {
                return "未发现有效数据。若有空行，已自动跳过 0 条。";
            }

            await using var session = await _sessionFactory.CreateSessionAsync(token);
            await session.BeginTransactionAsync(token);
            try
            {
                var levels = await session.ListMemberLevelsAsync(token);
                // DEF-015: 容错构建等级反查映射，避免同名 DisplayName 抛 ArgumentException
                var reverseLevelMap = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var lv in levels.OrderBy(x => x.SortOrder).ThenBy(x => x.Id))
                {
                    if (!string.IsNullOrWhiteSpace(lv.DisplayName))
                    {
                        reverseLevelMap.TryAdd(lv.DisplayName, lv.LevelCode);
                    }
                }
                var validRows = new List<MemberImportRow>();
                var skipped = 0;
                foreach (var row in rows)
                {
                    if (string.IsNullOrWhiteSpace(row.Name) || string.IsNullOrWhiteSpace(row.Phone))
                    {
                        skipped++;
                        continue;
                    }
                    validRows.Add(row);
                }

                if (validRows.Count == 0)
                {
                    await session.CommitAsync(token);
                    return $"未发现有效数据。若有空行，已自动跳过 {skipped} 条。";
                }

                var inserted = 0;
                var updated = 0;
                var now = DateTime.UtcNow;

                foreach (var row in validRows)
                {
                    if (row.Balance < 0m || row.Coupon < 0m || row.VoucherCount < 0)
                    {
                        throw new BusinessException(BizErrorCode.ValidationFailed,
                            $"会员【{row.Name} / {row.Phone}】导入的余额、会员券或满减券张数不能为负数。");
                    }

                    var importedLevels = new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (var pair in row.BrandLevels)
                    {
                        var code = reverseLevelMap.TryGetValue(pair.Value, out var mapped) ? mapped : null;
                        if (!string.IsNullOrWhiteSpace(code))
                        {
                            importedLevels[pair.Key] = code;
                        }
                    }

                    var existing = await session.FindMemberByPhoneAsync(row.Phone, token);
                    // L-13: 禁止导入复活已被合并的源会员（若源会员已合并，引导至存活目标会员或拦截冲突）
                    if (existing is { Deleted: true, MergedToMemberId: > 0 })
                    {
                        var visited = new HashSet<long> { existing.Id };
                        var resolved = existing;
                        while (resolved is { Deleted: true, MergedToMemberId: > 0 } && visited.Add(resolved.MergedToMemberId.Value))
                        {
                            var next = await session.FindMemberByIdAsync(resolved.MergedToMemberId.Value, token);
                            if (next is null) break;
                            resolved = next;
                        }

                        if (resolved is null || resolved.Deleted)
                        {
                            throw new BusinessException(BizErrorCode.StateConflict,
                                $"手机号 {row.Phone} 对应的会员已被合并失效，无法通过导入复活。");
                        }
                        existing = resolved;
                    }
                    long targetId;
                    MemberProfile target;

                    if (existing is not null)
                    {
                        var balanceDelta = row.Balance;
                        var couponDelta = row.Coupon;
                        existing.ApplyImport(balanceDelta, couponDelta, operatorName, now);
                        targetId = existing.Id;
                        target = existing;
                        updated++;

                        var merged = (await session.ListMemberBrandLevelsByMemberAsync(existing.Id, token))
                            .ToDictionary(x => x.Brand, x => x.LevelCode, StringComparer.Ordinal);
                        foreach (var pair in importedLevels)
                        {
                            merged[pair.Key] = pair.Value;
                        }
                        await SaveBrandLevelsAsync(session, existing.Id, merged, token);
                        await session.SaveChangesAsync(token);

                        if (balanceDelta > 0m)
                        {
                            await session.AddMemberLogAsync(MemberLog.Create(existing.Id, existing.Name, existing.Phone,
                                "BALANCE", "IMPORT", balanceDelta, existing.Balance, "老客户再次导入叠加余额",
                                "SYS_IMPORT", now, "SYS_IMPORT", balanceDelta), token);
                        }
                        if (couponDelta > 0m)
                        {
                            await session.AddMemberLogAsync(MemberLog.Create(existing.Id, existing.Name, existing.Phone,
                                "COUPON", "IMPORT", couponDelta, existing.Coupon, "老客户再次导入叠加券额",
                                "SYS_IMPORT", now, "SYS_IMPORT", 0m), token);
                        }
                    }
                    else
                    {
                        var code = await GenerateCodeAsync(session, token);
                        target = MemberProfile.Create(code, row.Name, "MEMBER", row.Phone, string.Empty, string.Empty,
                            string.Empty, string.Empty, row.Coupon, string.Empty, operatorName, now);
                        target.ApplyImport(row.Balance, 0m, operatorName, now);
                        await session.AddMemberAsync(target, token);
                        await session.SaveChangesAsync(token);
                        targetId = target.Id;
                        inserted++;

                        await SaveBrandLevelsAsync(session, target.Id, importedLevels, token);
                        await session.SaveChangesAsync(token);

                        if (row.Balance > 0m)
                        {
                            await session.AddMemberLogAsync(MemberLog.Create(targetId, target.Name, target.Phone,
                                "BALANCE", "IMPORT", row.Balance, target.Balance, "新客导入初始余额",
                                "SYS_IMPORT", now, "SYS_IMPORT", row.Balance), token);
                        }
                        if (row.Coupon > 0m)
                        {
                            await session.AddMemberLogAsync(MemberLog.Create(targetId, target.Name, target.Phone,
                                "COUPON", "IMPORT", row.Coupon, target.Coupon, "新客导入初始券额",
                                "SYS_IMPORT", now, "SYS_IMPORT", 0m), token);
                        }
                    }

                    if (row.VoucherCount > 0)
                    {
                        for (var i = 0; i < row.VoucherCount; i++)
                        {
                            await session.AddMemberCouponAsync(MemberCoupon.Create(targetId, DefaultVoucherRuleId, now), token);
                        }
                        await session.SaveChangesAsync(token);
                        var afterUnused = await session.CountUnusedMemberCouponsAsync(targetId, token);
                        await session.AddMemberLogAsync(MemberLog.Create(targetId, target.Name, target.Phone,
                            "VOUCHER", "IMPORT", row.VoucherCount, afterUnused, "导入初始满减券",
                            "SYS_IMPORT", now, "SYS_IMPORT", 0m), token);
                    }

                    await session.MarkCloudSyncOutboxAsync(targetId, CloudMemberSyncOutbox.OpUpsert, now, token);
                }

                await session.SaveChangesAsync(token);
                await session.CommitAsync(token);

                var message = $"会员导入完成！成功新增 {inserted} 位，更新 {updated} 位老会员资产。";
                if (skipped > 0)
                {
                    message += $" 发现并自动跳过 {skipped} 条无效数据(缺少姓名或手机号)。";
                }
                _logger.LogInformation("{Message}", message);
                return message;
            }
            catch
            {
                await session.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    public Task<MemberExportView> BuildTemplateAsync(CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.MemberView);
        return ReadAsync(async session =>
        {
            var brands = await session.ListProductBrandsAsync(ct);
            var headers = BuildExportHeaders(brands);
            var rows = new List<List<object>>
            {
                new List<object> { "张老板", "13800138000", "500.00", "50.00", "2" }
                    .Concat(Enumerable.Repeat<object>(string.Empty, brands.Count)).ToList()
            };
            return new MemberExportView(headers, rows, "会员数据填写区", "智能会员导入模板.xlsx");
        }, ct);
    }

    public Task<MemberExportView> ExportAssetsAsync(CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.MemberView);
        return ReadAsync(async session =>
        {
            var brands = await session.ListProductBrandsAsync(ct);
            var levels = await session.ListMemberLevelsAsync(ct);
            var levelNames = levels.ToDictionary(x => x.LevelCode, x => x.DisplayName, StringComparer.OrdinalIgnoreCase);
            var members = await session.ListMembersAsync(ct);
            var coupons = await session.ListMemberCouponsAsync(ct);
            var brandLevels = await session.ListMemberBrandLevelsAsync(ct);

            var headers = BuildExportHeaders(brands);
            var rows = new List<List<object>>();
            foreach (var member in members)
            {
                var row = new List<object>
                {
                    member.Name,
                    member.Phone,
                    member.Balance.ToString("0.00"),
                    member.Coupon.ToString("0.00"),
                    coupons.Count(x => x.MemberId == member.Id && x.Status == "UNUSED").ToString()
                };

                var myLevels = brandLevels.Where(x => x.MemberId == member.Id)
                    .ToDictionary(x => x.Brand, x => x.LevelCode, StringComparer.Ordinal);
                foreach (var brand in brands)
                {
                    var code = myLevels.TryGetValue(brand.Id.ToString(), out var value) ? value : null;
                    row.Add(code is not null && levelNames.TryGetValue(code, out var name) ? name : string.Empty);
                }
                rows.Add(row);
            }

            return new MemberExportView(headers, rows, "老会员数据", "门店全量会员资产大表.xlsx");
        }, ct);
    }

    // ---------- 合并 ----------

    public Task<MemberMergePreviewView> MergePreviewAsync(long sourceId, long targetId, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.MemberEdit);
        if (sourceId == targetId)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "请选择两个不同的有效会员");
        }

        return ReadAsync(async session =>
        {
            var source = await ActiveMemberAsync(session, sourceId, ct);
            var target = await ActiveMemberAsync(session, targetId, ct);
            var blockers = await BuildMergeBlockersAsync(session, source, ct);
            var orders = (await session.ListSalesOrdersAsync(ct)).Count(x => x.MemberId == sourceId);
            var coupons = (await session.ListMemberCouponsAsync(ct)).Count(x => x.MemberId == sourceId && x.Status == "UNUSED");
            var sourceHasCouponCredit = source.Coupon != 0m;

            return new MemberMergePreviewView(
                ToSummary(source), ToSummary(target), orders, coupons, sourceHasCouponCredit, blockers, blockers.Count == 0);
        }, ct);
    }

    public Task MergeAsync(MemberMergeCommand command, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.MemberEdit);
        if (command is null || command.SourceMemberId == command.TargetMemberId ||
            string.IsNullOrWhiteSpace(command.RequestNo) || string.IsNullOrWhiteSpace(command.Reason))
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "合并请求不完整");
        }

        var operatorName = CurrentOperator();

        return _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            await session.BeginTransactionAsync(token);
            try
            {
                var existing = await session.FindMemberMergeByNoAsync(command.RequestNo, token);
                if (existing is not null)
                {
                    VerifyReplay(existing, command);
                    await session.CommitAsync(token);
                    return;
                }

                if (await session.FindMemberMergeBySourceAsync(command.SourceMemberId, token) is not null)
                {
                    throw new BusinessException(BizErrorCode.MemberMergeConflict, "来源会员已经合并，不能再次合并");
                }

                var source = await ActiveMemberAsync(session, command.SourceMemberId, token);
                var target = await ActiveMemberAsync(session, command.TargetMemberId, token);
                var blockers = await BuildMergeBlockersAsync(session, source, token);
                if (blockers.Count > 0)
                {
                    throw new BusinessException(BizErrorCode.MemberMergeConflict, blockers[0]);
                }

                var now = DateTime.UtcNow;
                var unusedCoupons = (await session.ListMemberCouponsAsync(token))
                    .Count(x => x.MemberId == source.Id && x.Status == "UNUSED");
                var sourceBalance = source.Balance;
                var targetBalance = target.Balance;

                var audit = MemberMerge.Create(command.RequestNo, source.Id, target.Id, command.Reason,
                    sourceBalance, targetBalance, unusedCoupons, operatorName, now);
                await session.AddMemberMergeAsync(audit, token);

                if (unusedCoupons > 0)
                {
                    await session.TransferUnusedMemberCouponsAsync(source.Id, target.Id, token);
                }

                target.ReceiveMergedBalance(
                    sourceBalance, operatorName, now,
                    source.ConsumeAmount, source.ConsumeCoupon, source.ConsumeTimes, source.CancelTimes);
                source.MarkMerged(target.Id, now);

                if (sourceBalance != 0m)
                {
                    await session.AddMemberLogAsync(MemberLog.Create(source.Id, source.Name, source.Phone,
                        "BALANCE", "MERGE", -sourceBalance, 0m, $"重复会员合并转出至会员 {target.Id}",
                        operatorName, now, command.RequestNo, 0m), token);
                    await session.AddMemberLogAsync(MemberLog.Create(target.Id, target.Name, target.Phone,
                        "BALANCE", "MERGE", sourceBalance, targetBalance + sourceBalance,
                        $"重复会员合并接收自会员 {source.Id}", operatorName, now, command.RequestNo, 0m), token);
                }

                audit.Complete(now);
                await session.MarkCloudSyncOutboxAsync(source.Id, CloudMemberSyncOutbox.OpTombstone, DateTime.UtcNow, token);
                await session.MarkCloudSyncOutboxAsync(target.Id, CloudMemberSyncOutbox.OpUpsert, DateTime.UtcNow, token);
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

    // ---------- 辅助 ----------

    private static List<string> BuildExportHeaders(IReadOnlyList<ProductBrand> brands)
    {
        var headers = new List<string>
        {
            "*会员姓名(必填)",
            "*手机号(必填11位)",
            "初始会员余额(本金)",
            "初始会员券(赠送)",
            "初始满减券(张数)"
        };
        headers.AddRange(brands.Select(x => "[品牌特权] " + x.Name));
        return headers;
    }

    private async Task<List<MemberView>> BuildMemberViewsAsync(
        IPersistenceSession session, IReadOnlyList<MemberProfile> members, CancellationToken ct)
    {
        if (members.Count == 0)
        {
            return new List<MemberView>();
        }

        var ids = members.Select(x => x.Id).ToHashSet();
        var nowUtc = DateTime.UtcNow;
        var rules = await session.ListCouponRulesAsync(ct);
        var ruleValidDays = rules.ToDictionary(r => r.Id, r => r.ValidDays);
        var coupons = await session.ListMemberCouponsAsync(ct);
        // D-042 / L-14: 过滤已过期满减券，与收银核销口径保持一致
        var voucherCounts = coupons.Where(x =>
            {
                if (x.Status != "UNUSED" || !ids.Contains(x.MemberId)) return false;
                if (ruleValidDays.TryGetValue(x.RuleId, out var vd) && vd > 0 && x.GetTime.AddDays(vd) < nowUtc)
                {
                    return false;
                }
                return true;
            })
            .GroupBy(x => x.MemberId)
            .ToDictionary(x => x.Key, x => x.Count());

        var brandLevels = (await session.ListMemberBrandLevelsAsync(ct))
            .Where(x => ids.Contains(x.MemberId)).ToList();
        var brands = await session.ListProductBrandsAsync(ct);
        var brandNames = brands.ToDictionary(x => x.Id.ToString(), x => x.Name, StringComparer.Ordinal);
        var levels = await session.ListMemberLevelsAsync(ct);
        var levelNames = levels.ToDictionary(x => x.LevelCode, x => x.DisplayName, StringComparer.OrdinalIgnoreCase);

        return members.Select(member =>
        {
            var rawLevels = brandLevels.Where(x => x.MemberId == member.Id)
                .ToDictionary(x => x.Brand, x => x.LevelCode, StringComparer.Ordinal);
            var descriptions = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var pair in rawLevels)
            {
                var brandName = brandNames.TryGetValue(pair.Key, out var bn) ? bn : $"未知品牌({pair.Key})";
                var safeCode = (pair.Value ?? string.Empty).Trim().ToUpperInvariant();
                var levelName = levelNames.TryGetValue(safeCode, out var ln) ? ln : pair.Value ?? string.Empty;
                descriptions[brandName] = levelName;
            }

            return new MemberView(
                member.Id, member.Code, member.Name, member.Type, member.Phone,
                member.Province, member.City, member.District, member.Address,
                member.Balance, member.Coupon, member.ConsumeAmount, member.ConsumeCoupon,
                member.ConsumeTimes, member.CancelTimes, member.Remark, member.Deleted,
                member.LastVisitTime, voucherCounts.GetValueOrDefault(member.Id), rawLevels, descriptions);
        }).ToList();
    }

    private static async Task SaveBrandLevelsAsync(
        IPersistenceSession session, long memberId, IReadOnlyDictionary<string, string>? levels, CancellationToken ct)
    {
        var existing = await session.ListMemberBrandLevelsByMemberAsync(memberId, ct);
        foreach (var item in existing)
        {
            await session.RemoveMemberBrandLevelAsync(item, ct);
        }

        if (levels is null)
        {
            return;
        }

        var now = DateTime.UtcNow;
        foreach (var pair in levels)
        {
            if (string.IsNullOrWhiteSpace(pair.Value))
            {
                continue;
            }
            await session.AddMemberBrandLevelAsync(MemberBrandLevel.Create(memberId, pair.Key, pair.Value, now), ct);
        }
    }

    private async Task<string> GenerateCodeAsync(IPersistenceSession session, CancellationToken ct)
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            var code = RandomNumberGenerator.GetInt32(0, 100_000_000).ToString("D8");
            if (await session.FindMemberByCodeAsync(code, ct) is null)
            {
                return code;
            }
        }
        throw new BusinessException(BizErrorCode.ConcurrencyConflict, "无法生成唯一会员卡号，请重试。");
    }

    private static async Task<MemberProfile> ActiveMemberAsync(IPersistenceSession session, long id, CancellationToken ct)
    {
        var member = await session.FindMemberByIdAsync(id, ct);
        if (member is null || member.Deleted)
        {
            throw new BusinessException(BizErrorCode.MemberNotFound, "会员不存在或不可合并");
        }
        return member;
    }

    private static async Task<List<string>> BuildMergeBlockersAsync(
        IPersistenceSession session, MemberProfile source, CancellationToken ct)
    {
        var blockers = new List<string>();
        if (source.Coupon != 0m)
        {
            blockers.Add("来源会员存在金额型券额度，请先人工处理");
        }
        if ((await session.ListMemberQuantityRightsAsync(ct)).Any(x => x.MemberId == source.Id))
        {
            blockers.Add("来源会员存在数量权益");
        }
        if ((await session.ListMemberAmountRightsAsync(ct)).Any(x => x.MemberId == source.Id))
        {
            blockers.Add("来源会员存在金额权益");
        }
        if ((await session.ListMemberTargetPlansAsync(ct)).Any(x => x.MemberId == source.Id))
        {
            blockers.Add("来源会员存在TARGET计划");
        }
        return blockers;
    }

    private static void VerifyReplay(MemberMerge existing, MemberMergeCommand command)
    {
        if (!existing.MatchesDirection(command.SourceMemberId, command.TargetMemberId))
        {
            throw new BusinessException(BizErrorCode.MemberMergeConflict, "合并请求号已用于其他会员");
        }
    }

    private static MemberSummaryView ToSummary(MemberProfile member)
        => new(member.Id, member.Name, member.Phone, member.Balance, member.Coupon);

    private static void RejectIfNeeded(bool shouldReject, long memberId, string reason)
    {
        if (shouldReject)
        {
            throw new BusinessException(BizErrorCode.MemberDeleteGuard,
                $"会员“{memberId}”不能删除：{reason}；请保留档案或使用会员合并");
        }
    }

    private static string NormalizeSortField(string? field)
        => AllowedSortFields.Contains(field ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            ? field!.ToLowerInvariant()
            : "updateTime";

    private string CurrentOperator() => _currentUser.Current?.Username ?? "System";

    private async Task<T> ReadAsync<T>(Func<IPersistenceSession, Task<T>> action, CancellationToken ct)
    {
        await using var session = await _sessionFactory.CreateSessionAsync(ct);
        return await action(session);
    }
}
