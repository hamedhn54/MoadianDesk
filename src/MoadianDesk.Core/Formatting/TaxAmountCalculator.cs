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
}
