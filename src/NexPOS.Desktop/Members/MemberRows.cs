using NexPOS.Application.Members;

namespace NexPOS.Desktop.Members;

internal sealed class MemberRow
{
    public long Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
    public string Phone { get; set; } = string.Empty;
    public decimal Balance { get; set; }
    public decimal Coupon { get; set; }
    public decimal ConsumeAmount { get; set; }
    public int ConsumeTimes { get; set; }
    public int VoucherCount { get; set; }
    public string BrandLevels { get; set; } = string.Empty;
    public string Remark { get; set; } = string.Empty;

    public static MemberRow From(MemberView view) => new()
    {
        Id = view.Id,
        Code = view.Code,
        Name = view.Name,
        Type = view.Type,
        Phone = view.Phone,
        Balance = view.Balance,
        Coupon = view.Coupon,
        ConsumeAmount = view.ConsumeAmount,
        ConsumeTimes = view.ConsumeTimes,
        VoucherCount = view.VoucherCount,
        BrandLevels = string.Join("；", view.BrandLevelDesc.Select(x => $"{x.Key}: {x.Value}")),
        Remark = view.Remark
    };
}

internal sealed class MemberLogRow
{
    public DateTime CreateTime { get; set; }
    public string MemberName { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
    public string OperateType { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public decimal AfterAmount { get; set; }
    public string? OrderNo { get; set; }
    public string? Remark { get; set; }

    public static MemberLogRow From(MemberLogView view) => new()
    {
        CreateTime = view.CreateTime.ToLocalTime(),
        MemberName = view.MemberName ?? string.Empty,
        Type = view.Type switch
        {
            "BALANCE" => "余额",
            "COUPON" => "会员券",
            "VOUCHER" => "满减券",
            _ => view.Type
        },
        OperateType = view.OperateType switch
        {
            "RECHARGE" => "充值",
            "CONSUME" => "消费",
            "REFUND" => "退款",
            "VOID" => "红冲",
            "ADJUST" => "调整",
            _ => view.OperateType
        },
        Amount = view.Amount,
        AfterAmount = view.AfterAmount,
        OrderNo = view.OrderNo,
        Remark = view.Remark
    };
}

internal sealed class MemberRankRow
{
    public long Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Phone { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public int Times { get; set; }

    public static MemberRankRow From(MemberRankView view) => new()
    {
        Id = view.Id,
        Name = view.Name,
        Phone = view.Phone,
        Amount = view.Amount,
        Times = view.Times
    };
}

internal sealed class MemberGoodsRankRow
{
    public string GoodsName { get; set; } = string.Empty;
    public int BuyCount { get; set; }

    public static MemberGoodsRankRow From(MemberGoodsRankView view) => new()
    {
        GoodsName = view.GoodsName,
        BuyCount = view.BuyCount
    };
}

internal sealed class MemberOptionRow
{
    public long Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Phone { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public string DisplayText => $"{Name} · {Phone} · {Code}";

    public static MemberOptionRow From(MemberView view) => new()
    {
        Id = view.Id,
        Name = view.Name,
        Phone = view.Phone,
        Code = view.Code
    };
}
