namespace NexPOS.Domain.Shared;

/// <summary>
/// 收银计算与定点持久化核心数学工具。
/// 统一采用 <see cref="MidpointRounding.AwayFromZero"/> 对齐 Java RoundingMode.HALF_UP 语义，
/// 并支持金额(scale=2)与数量(scale=3)定点整数安全换算。
/// </summary>
public static class PosMath
{
    public const int MoneyScale = 2;
    public const int QuantityScale = 3;

    public static decimal RoundHalfUp(decimal value, int decimals = MoneyScale)
    {
        if (decimals < 0 || decimals > 6)
        {
            throw new ArgumentOutOfRangeException(nameof(decimals), decimals, "小数位数必须在 0 到 6 之间。");
        }

        return Math.Round(value, decimals, MidpointRounding.AwayFromZero);
    }

    public static long ToFixedInt(decimal value, int scale)
    {
        var factor = GetScaleFactor(scale);
        var rounded = RoundHalfUp(value, scale);
        return checked((long)(rounded * factor));
    }

    public static decimal FromFixedInt(long rawValue, int scale)
    {
        var factor = GetScaleFactor(scale);
        return rawValue / factor;
    }

    public static long ToCents(decimal amount) => ToFixedInt(amount, MoneyScale);

    public static decimal FromCents(long cents) => FromFixedInt(cents, MoneyScale);

    public static long ToMilliUnits(decimal quantity) => ToFixedInt(quantity, QuantityScale);

    public static decimal FromMilliUnits(long milliUnits) => FromFixedInt(milliUnits, QuantityScale);

    private static decimal GetScaleFactor(int scale) => scale switch
    {
        0 => 1m,
        1 => 10m,
        2 => 100m,
        3 => 1000m,
        4 => 10000m,
        _ => throw new ArgumentOutOfRangeException(nameof(scale), scale, "仅支持 0 到 4 位定点缩放精度。")
    };
}
