namespace NexPOS.Desktop.Members;

/// <summary>
/// P2.4 会员档案当前 WPF 风格下的稳定文案。旧版操作语义与确认节点保留，颜色/样式不逐字复刻（D-025）。
/// </summary>
public static class MemberUiText
{
    public const string DeleteConfirm = "仅无业务数据的误建档案可删除，确认继续？";
    public const string PhonePatternMessage = "请输入有效的 11 位手机号码。";
    public const string NoLevelSelection = "（不设置）";
    public const string BusinessPending = "业务办理将在 P4 收银交易阶段开放。";
    public const string BenefitsPending = "权益中心将在 P4 会员权益阶段开放。";
    public const string MergeConfirm = "会员合并后，来源会员的余额与未使用满减券将转移给目标会员，来源会员将逻辑删除。确认继续？";
}
