using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using NexPOS.Domain.Shared;

namespace NexPOS.Infrastructure.Persistence;

/// <summary>
/// 按字段精度将 decimal 双向映射为 SQLite INTEGER 定点整数（如金额 scale=2 存分，数量 scale=3 存千分之一）。
/// </summary>
public sealed class DecimalToFixedIntConverter : ValueConverter<decimal, long>
{
    public DecimalToFixedIntConverter(int scale)
        : base(
            v => PosMath.ToFixedInt(v, scale),
            v => PosMath.FromFixedInt(v, scale))
    {
    }
}
