namespace NexPOS.Desktop.Inventory;

/// <summary>
/// P2.3 界面文案常量。按 D-025 作为当前界面稳定性快照，不再要求与旧版 Vue 逐字一致。
/// </summary>
public static class InventoryUiText
{
    public const string InboundPlaceholder = "请使用扫码枪滴入商品条码，或拼音联想点选";
    public const string InboundHint = "支持扫码枪连续极速扫码，同商品自动叠加数量";
    public const string InboundEmpty = "等待扫描进货...";
    public const string InboundRemarkPlaceholder = "如：中秋节旺旺大礼包补货";
    public const string InboundZeroPrice = "您有商品的本次进价为 0 元，确定要继续入库吗？";
    public const string InboundZeroTitle = "提示";
    public const string InboundZeroConfirm = "继续入库";
    public const string InboundZeroCancel = "我回去改改";
    public const string InboundNotFound = "未找到条码为 {0} 的普通商品！请先在商品库建档。";
    public const string InboundSuccess = "进货入库成功，库存已自动更新。";
    public const string InboundConfirm = "确认入库";

    public const string CheckPlaceholder = "扫码枪滴入要盘点的商品，或拼音联想点选";
    public const string CheckHint = "输入货架上的【实际数量】，系统将直接用该数量覆盖账面库存";
    public const string CheckEmpty = "等待扫描盘点...";
    public const string CheckRemarkPlaceholder = "如：2026年3月月底例行盘点";
    public const string CheckDuplicate = "该商品已在下方列表中，请直接修改实际数量";
    public const string CheckNotFound = "未找到该商品！";
    public const string CheckConfirmTitle = "盘点确认";
    public const string CheckConfirm = "盘点后，系统的库存将被强制替换为【货架实际数量】，此操作不可逆，确定执行吗？";
    public const string CheckConfirmOk = "确定覆盖";
    public const string CheckConfirmCancel = "再核对一下";
    public const string CheckSuccess = "盘点完成，库存已按实际数量修正。";
    public const string CheckSubmit = "确认覆盖库存";

    public const string OutboundPlaceholder = "扫码枪滴入要报损的商品，或拼音联想点选";
    public const string OutboundHint = "记录过期或破损的商品，系统将自动扣减库存并核算损失金额";
    public const string OutboundEmpty = "等待扫描报损...";
    public const string OutboundRemarkPlaceholder = "如：过期扔掉 / 包装破损 / 鼠咬";
    public const string OutboundReasonRequired = "请务必填写报损原因（如：过期），方便日后查账";
    public const string OutboundOverStock = "报损数量不能超过当前账面库存！";
    public const string OutboundZeroStock = "该商品当前库存为 0，无需报损！";
    public const string OutboundConfirmTitle = "报损确认";
    public const string OutboundConfirm = "即将扣除这批报损商品的库存，并计入亏损成本，确认提交吗？";
    public const string OutboundConfirmOk = "确认报损";
    public const string OutboundConfirmCancel = "取消";
    public const string OutboundSuccess = "报损完成！库存已扣减！";
    public const string OutboundSubmit = "确认扣减";

    public const string SelectorPlaceholder = "搜商品名称 / 条码 / 拼音";
    public const string MultipleMatches = "匹配到多个商品，请在列表中手动选择";
    public const string BarcodeNotFound = "未找到该商品条码";

    public const string StockLogOrderNoPlaceholder = "搜关联单号";
    public const string StockLogTypePlaceholder = "过滤变动类型";
    public const string StockLogFootnote = "* 成本快照记录了变动发生时的移动加权平均单价（入库除外，记录为录入价）。";
    public const string StockLogAuditSuffix = "审计 - ";

    public const string AnalysisTitle = "进销存财报与盈亏审计";
    public const string AnalysisSubtitle = "全局追踪商品流转轨迹，自动核算因报损、盘亏导致的资产流失金额";
    public const string AnalysisKeywordPlaceholder = "检索商品名称 / 条码 / 拼音";
    public const string AnalysisAudit = "执行深度审计";
    public const string AnalysisExport = "导出 Excel";
    public const string AnalysisTotalRow = "全盘总计";

    public const string TurnoverTitle = "周转预警中心 (Lead Time)";
    public const string TurnoverTrend = "近 30 天全店库存预警压力趋势";
    public const string TurnoverBlacklist = "近 30 天预警高频黑榜";
    public const string TurnoverReplenishTrigger = "触发条件：当前库存不足以支撑 3 天的预估销量。";
    public const string TurnoverDeadTrigger = "触发条件：库存 > 0，但超过 60 天未产生任何销售记录。";
    public const string TurnoverReplenishExport = "导出采购单";
    public const string TurnoverDeadExport = "导出清仓单";

    public const string ManualAdjustTitle = "手工改库存（写 MANUAL 流水）";
    public const string ManualAdjustHint = "D-024 获许可变更：手工调整会写入 MANUAL 流水，记录变动数量、结余、成本快照与资产影响。";
    public const string ManualAdjustReasonPlaceholder = "如：供应商赠品补入 / 门店自查修正";
    public const string ManualAdjustConfirmTitle = "手工改库存确认";
    public const string ManualAdjustConfirm = "手工调整库存将写入 MANUAL 流水，确定提交吗？";
    public const string ManualAdjustConfirmOk = "确定调整";
    public const string ManualAdjustConfirmCancel = "取消";
    public const string ManualAdjustSuccess = "手工改库存完成，MANUAL 流水已写入。";

    public static string TypeLabel(string type) => type switch
    {
        "SALE" => "销售",
        "RETURN" => "退货",
        "INBOUND" => "入库",
        "CHECK" => "盘点",
        "OUTBOUND" => "报损",
        "SCRAP" => "报损",
        "MEMBER_PICKUP" => "会员提货",
        "MEMBER_PICKUP_RETURN" => "提货退回",
        "MANUAL" => "手工调整",
        _ => type
    };

    public static string AuditTitle(string type) => type switch
    {
        "INBOUND" => "采购入库单",
        "CHECK" => "盘点单",
        "OUTBOUND" => "报损单",
        "SCRAP" => "报损单",
        "MEMBER_PICKUP" => "会员提货单",
        "MEMBER_PICKUP_RETURN" => "会员提货退回单",
        "MANUAL" => "手工调整单",
        _ => "单据"
    };
}
