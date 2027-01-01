using NexPOS.Application.Abstractions;
using NexPOS.Application.Members.Benefits;
using NexPOS.Application.System;

namespace NexPOS.Application.Members;

/// <summary>
/// R3.6 会员资产与复杂权益统一应用服务门面（Facade）：
/// 对外保持完整契约与 DI 兼容性，内部委托至充值红冲、品牌权益配置、数量权益、金额权益、升级计划与综合查询六个高内聚子服务。
/// </summary>
public sealed class MemberAssetBenefitService
{
    private readonly MemberRechargeService _recharge;
    private readonly BrandBenefitConfigService _config;
    private readonly MemberQuantityRightService _quantityRights;
    private readonly MemberAmountRightService _amountRights;
    private readonly MemberTargetPlanService _targetPlans;
    private readonly MemberBenefitQueryService _queries;

    public MemberAssetBenefitService(
        IPersistenceSessionFactory sessionFactory,
        IWriteCoordinator writeCoordinator,
        CurrentUserSession session)
    {
        _recharge = new MemberRechargeService(sessionFactory, writeCoordinator, session);
        _config = new BrandBenefitConfigService(sessionFactory, writeCoordinator, session);
        _quantityRights = new MemberQuantityRightService(sessionFactory, writeCoordinator, session);
        _amountRights = new MemberAmountRightService(sessionFactory, writeCoordinator, session);
        _targetPlans = new MemberTargetPlanService(sessionFactory, writeCoordinator, session);
        _queries = new MemberBenefitQueryService(sessionFactory, writeCoordinator, session, _quantityRights, _amountRights, _targetPlans);
    }

    // ==================== 1. 满减券规则与会员充值/扣减/红冲 ====================

    public Task<List<CouponRuleDto>> ListCouponRulesAsync(bool onlyEnabled = false, CancellationToken ct = default)
        => _recharge.ListCouponRulesAsync(onlyEnabled, ct);

    public Task<CouponRuleDto> CreateCouponRuleAsync(string name, decimal thresholdAmount, decimal discountAmount, int validDays = 365, string? remark = null, CancellationToken ct = default)
        => _recharge.CreateCouponRuleAsync(name, thresholdAmount, discountAmount, validDays, remark, ct);

    public Task<MemberRechargeResult> RechargeAsync(MemberRechargeRequest request, CancellationToken ct = default)
        => _recharge.RechargeAsync(request, ct);

    public Task<RechargeOrderAuditDto> GetRechargeOrderAsync(string orderNo, CancellationToken ct = default)
        => _recharge.GetRechargeOrderAsync(orderNo, ct);

    public Task<RechargeOrderAuditDto> VoidRechargeAsync(string orderNo, string? reason, string? operatorName = null, CancellationToken ct = default)
        => _recharge.VoidRechargeAsync(orderNo, reason, operatorName, ct);

    // ==================== 2. 品牌权益档位与金额权益包配置 ====================

    public Task<List<BrandBenefitTierDto>> ListBenefitTiersAsync(string? keyword = null, long? brandId = null, string? benefitType = null, CancellationToken ct = default)
        => _config.ListBenefitTiersAsync(keyword, brandId, benefitType, ct);

    public Task<long> SaveBenefitTierAsync(SaveBenefitTierRequest request, CancellationToken ct = default)
        => _config.SaveBenefitTierAsync(request, ct);

    public Task DeleteBenefitTierAsync(long id, CancellationToken ct = default)
        => _config.DeleteBenefitTierAsync(id, ct);

    public Task<List<BrandAmountPackageDto>> ListAmountPackagesAsync(string? keyword = null, long? brandId = null, CancellationToken ct = default)
        => _config.ListAmountPackagesAsync(keyword, brandId, ct);

    public Task<long> SaveAmountPackageAsync(SaveAmountPackageRequest request, CancellationToken ct = default)
        => _config.SaveAmountPackageAsync(request, ct);

    public Task DeleteAmountPackageAsync(long id, CancellationToken ct = default)
        => _config.DeleteAmountPackageAsync(id, ct);

    // ==================== 3. 会员数量权益与商品寄存 (QUANTITY) ====================

    public Task<List<MemberQuantityRightDto>> ListQuantityRightsAsync(string? keyword = null, long? memberId = null, long? brandId = null, string? status = null, CancellationToken ct = default)
        => _quantityRights.ListQuantityRightsAsync(keyword, memberId, brandId, status, ct);

    public Task<long> PurchaseQuantityRightAsync(PurchaseQuantityRightRequest request, CancellationToken ct = default)
        => _quantityRights.PurchaseQuantityRightAsync(request, ct);

    public Task<MemberQuantityPickupDto> PickupQuantityRightAsync(PickupQuantityRightRequest request, CancellationToken ct = default)
        => _quantityRights.PickupQuantityRightAsync(request, ct);

    public Task ReturnQuantityPickupAsync(ReturnQuantityPickupRequest request, CancellationToken ct = default)
        => _quantityRights.ReturnQuantityPickupAsync(request, ct);

    public Task CancelQuantityRightAsync(long rightId, string? reason, string? operatorName = null, CancellationToken ct = default)
        => _quantityRights.CancelQuantityRightAsync(rightId, reason, operatorName, ct);

    public Task<List<MemberQuantityPickupDto>> ListQuantityPickupsAsync(long? rightId = null, CancellationToken ct = default)
        => _quantityRights.ListQuantityPickupsAsync(rightId, ct);

    public Task<QuantityPickupPreviewDto> PreviewQuantityPickupAsync(
        long memberId,
        IReadOnlyList<QuantityPickupLineInput> lines,
        CancellationToken ct = default)
        => _quantityRights.PreviewQuantityPickupAsync(memberId, lines, ct);

    public Task<BatchPickupQuantityResult> BatchPickupQuantityRightsAsync(
        BatchPickupQuantityRequest request,
        CancellationToken ct = default)
        => _quantityRights.BatchPickupQuantityRightsAsync(request, ct);

    // ==================== 4. 会员金额权益包 (AMOUNT) ====================

    public Task<List<MemberAmountRightDto>> ListAmountRightsAsync(string? keyword = null, long? memberId = null, long? brandId = null, string? status = null, CancellationToken ct = default)
        => _amountRights.ListAmountRightsAsync(keyword, memberId, brandId, status, ct);

    public Task<long> PurchaseAmountRightAsync(PurchaseAmountRightRequest request, CancellationToken ct = default)
        => _amountRights.PurchaseAmountRightAsync(request, ct);

    public Task<MemberAmountPickupDto> PickupAmountRightAsync(PickupAmountRightRequest request, CancellationToken ct = default)
        => _amountRights.PickupAmountRightAsync(request, ct);

    public Task RefundAmountPickupAsync(long pickupId, string? reason, string? operatorName = null, CancellationToken ct = default)
        => _amountRights.RefundAmountPickupAsync(pickupId, reason, operatorName, ct);

    public Task CancelAmountRightAsync(long rightId, string? reason, string? operatorName = null, CancellationToken ct = default)
        => _amountRights.CancelAmountRightAsync(rightId, reason, operatorName, ct);

    public Task<List<MemberAmountPickupDto>> ListAmountPickupsAsync(long? rightId = null, CancellationToken ct = default)
        => _amountRights.ListAmountPickupsAsync(rightId, ct);

    public Task<AmountPickupPreviewDto> PreviewAmountPickupAsync(
        long memberId,
        long amountRightId,
        IReadOnlyList<AmountPickupLineInput> lines,
        CancellationToken ct = default)
        => _amountRights.PreviewAmountPickupAsync(memberId, amountRightId, lines, ct);

    public Task<BatchPickupAmountResult> BatchPickupAmountRightAsync(
        BatchPickupAmountRequest request,
        CancellationToken ct = default)
        => _amountRights.BatchPickupAmountRightAsync(request, ct);

    // ==================== 5. 会员目标升级计划 (TARGET) ====================

    public Task<List<MemberTargetPlanDto>> ListTargetPlansAsync(string? keyword = null, long? memberId = null, long? brandId = null, string? status = null, CancellationToken ct = default)
        => _targetPlans.ListTargetPlansAsync(keyword, memberId, brandId, status, ct);

    public Task<long> CreateTargetPlanAsync(CreateTargetPlanRequest request, CancellationToken ct = default)
        => _targetPlans.CreateTargetPlanAsync(request, ct);

    public Task<TargetContributionResult> RecordTargetContributionAsync(RecordTargetContributionRequest request, CancellationToken ct = default)
        => _targetPlans.RecordTargetContributionAsync(request, ct);

    public Task CancelTargetPlanAsync(long planId, string? reason, CancellationToken ct = default)
        => _targetPlans.CancelTargetPlanAsync(planId, reason, ct);

    // ==================== 6. 工作区总览、办理流水与单据直查 ====================

    public Task<List<CheckoutTargetPlanOptionDto>> ListCheckoutTargetPlanOptionsAsync(
        long memberId,
        IReadOnlyCollection<long> brandIds,
        CancellationToken ct = default)
        => _queries.ListCheckoutTargetPlanOptionsAsync(memberId, brandIds, ct);

    public Task<MemberBenefitWorkspaceOverviewDto> GetMemberWorkspaceOverviewAsync(long memberId, CancellationToken ct = default)
        => _queries.GetMemberWorkspaceOverviewAsync(memberId, ct);

    public Task<List<BenefitOperationHistoryItemDto>> ListOperationHistoryAsync(
        long memberId,
        string benefitType,
        int limit = 10,
        CancellationToken ct = default)
        => _queries.ListOperationHistoryAsync(memberId, benefitType, limit, ct);

    public Task<BenefitPickupReceiptDto> GetQuantityPickupReceiptAsync(string pickupNo, CancellationToken ct = default)
        => _queries.GetQuantityPickupReceiptAsync(pickupNo, ct);

    public Task<BenefitPickupReceiptDto> GetAmountPickupReceiptAsync(string pickupNo, CancellationToken ct = default)
        => _queries.GetAmountPickupReceiptAsync(pickupNo, ct);

    public Task<BenefitReceiptDetailDto> GetBenefitReceiptDetailAsync(string receiptKind, string receiptNo, CancellationToken ct = default)
        => _queries.GetBenefitReceiptDetailAsync(receiptKind, receiptNo, ct);
}
