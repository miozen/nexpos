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

/// <summary>会员目标升级计划（创建、消费累计贡献、只升不降自动晋升与作废）子服务。</summary>
internal sealed class MemberTargetPlanService(
    IPersistenceSessionFactory sessionFactory,
    IWriteCoordinator writeCoordinator,
    CurrentUserSession session)
{
    private readonly IPersistenceSessionFactory _sessionFactory = sessionFactory;
    private readonly IWriteCoordinator _writeCoordinator = writeCoordinator;
    private readonly CurrentUserSession _session = session;

    // ==================== 7. 会员目标升级计划 (TARGET) ====================

    public async Task<List<MemberTargetPlanDto>> ListTargetPlansAsync(string? keyword = null, long? memberId = null, long? brandId = null, string? status = null, CancellationToken ct = default)
    {
        EnsureAnyPermission(_session, PermissionCatalog.MemberView, PermissionCatalog.PosCashier, PermissionCatalog.OrderList);
        await using var db = await _sessionFactory.CreateSessionAsync(ct);
        var list = await db.ListMemberTargetPlansAsync(ct);
        var members = (await db.ListMembersAsync(ct)).ToDictionary(x => x.Id);
        var brands = (await db.ListProductBrandsAsync(ct)).ToDictionary(x => x.Id, x => x.Name);
        var levels = (await db.ListMemberLevelsAsync(ct)).ToDictionary(x => x.LevelCode, x => x.DisplayName, StringComparer.OrdinalIgnoreCase);

        IEnumerable<MemberTargetPlan> q = list;
        if (memberId.HasValue && memberId.Value > 0) q = q.Where(x => x.MemberId == memberId.Value);
        if (brandId.HasValue && brandId.Value > 0) q = q.Where(x => x.BrandId == brandId.Value);
        if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.Status == status.Trim().ToUpperInvariant());

        var rows = q.OrderByDescending(x => x.CreateTime).ThenByDescending(x => x.Id).Select(x =>
        {
            members.TryGetValue(x.MemberId, out var m);
            var bName = brands.TryGetValue(x.BrandId, out var bn) ? bn : $"品牌#{x.BrandId}";
            var lName = levels.TryGetValue(x.UpgradeLevelCode, out var ln) ? ln : x.UpgradeLevelCode;
            var pct = x.TargetAmount > 0m ? Math.Min(100m, PosMath.RoundHalfUp(x.CurrentAmount / x.TargetAmount * 100m, 1)) : 0m;
            return new MemberTargetPlanDto(
                x.Id, x.MemberId, m?.Name ?? $"会员#{x.MemberId}", m?.Phone ?? string.Empty,
                x.BrandId, bName, x.TierId, x.PlanName,
                x.TargetAmount, x.CurrentAmount, pct,
                x.UpgradeLevelCode, lName, x.Status, FormatTargetStatus(x.Status),
                x.AchievedTime, x.Remark, x.OperatorName, x.CreateTime);
        }).ToList();

        if (!string.IsNullOrWhiteSpace(keyword))
        {
            var kw = keyword.Trim();
            rows = rows.Where(x =>
                x.MemberName.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                x.MemberPhone.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                x.BrandName.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                x.PlanName.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                x.UpgradeLevelName.Contains(kw, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        return rows;
    }

    public async Task<long> CreateTargetPlanAsync(CreateTargetPlanRequest request, CancellationToken ct = default)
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
                var member = await db.FindMemberByIdAsync(request.MemberId, token)
                    ?? throw new BusinessException(BizErrorCode.MemberNotFound, "未找到指定会员。");
                if (member.Deleted)
                {
                    throw new BusinessException(BizErrorCode.StateConflict, "已删除会员不可开通升级计划。");
                }

                var now = DateTime.UtcNow;
                var plan = MemberTargetPlan.Create(
                    member.Id, request.BrandId, request.TierId, request.PlanName,
                    request.TargetAmount, request.UpgradeLevelCode, request.Remark, op, now,
                    initialProgress: request.InitialProgress);
                await db.AddMemberTargetPlanAsync(plan, token);
                await db.SaveChangesAsync(token);

                var remark = string.IsNullOrWhiteSpace(request.Remark)
                    ? (request.InitialProgress > 0m ? $"建立升级计划（初始进度 ¥{request.InitialProgress:0.00}）" : "建立会员升级计划")
                    : request.Remark.Trim();
                await db.AddMemberTargetProgressLogAsync(MemberTargetProgressLog.Create(
                    plan.Id, member.Id, request.InitialProgress, plan.CurrentAmount, null, op,
                    remark, now, MemberTargetProgressLog.ActionCreate), token);

                if (plan.Status == MemberTargetPlan.StatusAchieved)
                {
                    await MemberTierPromotionHelper.ActivateTierIfHigherAsync(
                        db, member.Id, plan.BrandId, plan.UpgradeLevelCode, now, token);
                }

                await db.MarkCloudSyncOutboxAsync(member.Id, CloudMemberSyncOutbox.OpUpsert, now, token);
                await db.SaveChangesAsync(token);
                await db.CommitAsync(token);
                return plan.Id;
            }
            catch
            {
                await db.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    public async Task<TargetContributionResult> RecordTargetContributionAsync(RecordTargetContributionRequest request, CancellationToken ct = default)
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
                var plan = await db.FindMemberTargetPlanByIdAsync(request.PlanId, token)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, "未找到指定的目标升级计划。");

                var now = DateTime.UtcNow;
                var justAchieved = plan.AddContribution(request.DeltaAmount, now);
                var localNow = DateTime.Now;
                var refNo = string.IsNullOrWhiteSpace(request.RefOrderNo)
                    ? DocumentSequence.ComposeOrderNo("MTR", localNow, await db.NextDocumentSequenceAsync("MTR", localNow.ToString("yyyyMMdd"), now, token))
                    : request.RefOrderNo.Trim();

                await db.AddMemberTargetProgressLogAsync(MemberTargetProgressLog.Create(
                    plan.Id, plan.MemberId, request.DeltaAmount, plan.CurrentAmount,
                    refNo, op, request.Remark ?? "累计消费进度", now,
                    MemberTargetProgressLog.ActionManualAdjust), token);

                var promoted = false;
                if (justAchieved)
                {
                    // 1:1 复刻等级只升不降守卫
                    promoted = await MemberTierPromotionHelper.ActivateTierIfHigherAsync(
                        db, plan.MemberId, plan.BrandId, plan.UpgradeLevelCode, now, token);
                }

                await db.MarkCloudSyncOutboxAsync(plan.MemberId, CloudMemberSyncOutbox.OpUpsert, now, token);
                await db.SaveChangesAsync(token);
                await db.CommitAsync(token);

                return new TargetContributionResult(
                    plan.Id, plan.CurrentAmount, plan.TargetAmount,
                    promoted, promoted ? plan.UpgradeLevelCode : null, plan.Status);
            }
            catch
            {
                await db.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    public async Task CancelTargetPlanAsync(long planId, string? reason, CancellationToken ct = default)
    {
        _session.EnsurePermission(PermissionCatalog.MemberEdit);
        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "请填写取消原因。");
        }

        var op = ResolveOperator(_session, null);
        await _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var db = await _sessionFactory.CreateSessionAsync(token);
            await db.BeginTransactionAsync(token);
            try
            {
                var plan = await db.FindMemberTargetPlanByIdAsync(planId, token)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, "未找到指定的目标升级计划。");

                // 1:1 复刻 V1.0.14 取消守卫：仅无后续销售、补差或豁免流水的进行中计划可以取消
                var logs = await db.ListMemberTargetProgressLogsAsync(planId, token);
                var hasSubsequentFlow = logs.Any(l =>
                    string.Equals(l.Action, MemberTargetProgressLog.ActionSaleContribution, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(l.Action, MemberTargetProgressLog.ActionSupplement, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(l.Action, MemberTargetProgressLog.ActionWaiver, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(l.Action, MemberTargetProgressLog.ActionManualAdjust, StringComparison.OrdinalIgnoreCase));
                if (hasSubsequentFlow)
                {
                    throw new BusinessException(BizErrorCode.StateConflict, "该升级计划已存在后续销售、补差或豁免流水，禁止取消。");
                }

                var now = DateTime.UtcNow;
                plan.Cancel(reason, now);
                await db.AddMemberTargetProgressLogAsync(MemberTargetProgressLog.Create(
                    plan.Id, plan.MemberId, 0m, plan.CurrentAmount, null, op,
                    reason.Trim(),
                    now, MemberTargetProgressLog.ActionCancel), token);
                await db.MarkCloudSyncOutboxAsync(plan.MemberId, CloudMemberSyncOutbox.OpUpsert, now, token);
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

}