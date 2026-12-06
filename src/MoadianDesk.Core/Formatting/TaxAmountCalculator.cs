namespace MoadianDesk.Core.Formatting;

public static class TaxAmountCalculator
{
    public static long AddTenPercentVat(long netAmountRial) =>
        checked(decimal.ToInt64(decimal.Round(netAmountRial * 1.10m, 0, MidpointRounding.AwayFromZero)));
}
