namespace MoadianDesk.Core.Formatting;

public static class TaxAmountCalculator
{
    public static long AddProportionalVat(long netBalanceRial, long baseAmountRial, long vatAmountRial)
    {
        if (netBalanceRial < 0) throw new ArgumentOutOfRangeException(nameof(netBalanceRial));
        if (baseAmountRial < 0) throw new ArgumentOutOfRangeException(nameof(baseAmountRial));
        if (vatAmountRial < 0) throw new ArgumentOutOfRangeException(nameof(vatAmountRial));
        if (netBalanceRial == 0) return 0;
        if (baseAmountRial == 0)
        {
            if (vatAmountRial == 0) return netBalanceRial;
            throw new InvalidOperationException("محاسبه سهم مالیات برای صورتحساب با بهای پایه صفر ممکن نیست.");
        }
        var proportionalVat = decimal.Round((decimal)netBalanceRial * vatAmountRial / baseAmountRial, 0, MidpointRounding.AwayFromZero);
        return checked(netBalanceRial + decimal.ToInt64(proportionalVat));
    }

    /// <summary>
    /// Limits the system-derived gross balance by the remaining internal balance.
    /// This reflects confirmed allocations immediately and avoids subtracting them
    /// twice after a later Moadian reimport has already reduced the source balance.
    /// </summary>
    public static long GetOutstandingSettlementBalanceRial(
        long netBalanceRial, long baseAmountRial, long vatAmountRial, long internalBalanceRial)
    {
        if (internalBalanceRial < 0) throw new ArgumentOutOfRangeException(nameof(internalBalanceRial));
        return Math.Max(0, Math.Min(
            AddProportionalVat(netBalanceRial, baseAmountRial, vatAmountRial),
            internalBalanceRial));
    }
}
