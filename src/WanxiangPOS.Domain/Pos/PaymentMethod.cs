using WanxiangPOS.Domain.Shared;

namespace WanxiangPOS.Domain.Pos;

/// <summary>
/// 支付方式：1:1 复刻旧版 PayMethodEnum.java:14-32。
/// isAllowChange = 是否允许找零（现金）；isAsset = 是否为会员资产支付（余额）。
/// </summary>
public sealed class PaymentMethod
{
    public const string Cash = "CASH";
    public const string Balance = "BALANCE";
    public const string Aggregate = "AGGREGATE";

    /// <summary>备份实测支付子标签全集。</summary>
    public static readonly IReadOnlySet<string> KnownPayTags =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "NONGXIN", "WECHAT", "ALIPAY", "ABC", "WEIDIAN"
        };

    public string Code { get; }
    public bool IsAllowChange { get; }
    public bool IsAsset { get; }

    private PaymentMethod(string code, bool isAllowChange, bool isAsset)
    {
        Code = code;
        IsAllowChange = isAllowChange;
        IsAsset = isAsset;
    }

    public static readonly PaymentMethod CashMethod = new(Cash, true, false);
    public static readonly PaymentMethod BalanceMethod = new(Balance, false, true);
    public static readonly PaymentMethod AggregateMethod = new(Aggregate, false, false);

    /// <summary>大小写不敏感解析，未知返回 null（对齐旧版 fromCode）。</summary>
    public static PaymentMethod? FromCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return null;
        }

        var normalized = code.Trim().ToUpperInvariant();
        return normalized switch
        {
            Cash => CashMethod,
            Balance => BalanceMethod,
            Aggregate => AggregateMethod,
            _ => null
        };
    }
}
