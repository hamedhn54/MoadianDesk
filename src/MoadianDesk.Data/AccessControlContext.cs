using MoadianDesk.Core.Entities;

namespace MoadianDesk.Data;

public static class AccessControlContext
{
    private static LocalUserSession? _session;
    private static int _enforced;

    public static LocalUserSession? Current => Volatile.Read(ref _session);
    public static bool IsEnforced => Volatile.Read(ref _enforced) == 1;

    public static void SetSession(LocalUserSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        Volatile.Write(ref _session, session);
        Volatile.Write(ref _enforced, 1);
    }

    public static void Clear()
    {
        Volatile.Write(ref _session, null);
        Volatile.Write(ref _enforced, 0);
    }

    public static void Demand(string permission)
    {
        if (!IsEnforced) return;
        var session = Current ?? throw new UnauthorizedAccessException("نشست کاربری معتبر نیست.");
        session.Demand(permission);
    }

    public static void DemandForEntity(object entity)
    {
        if (!IsEnforced) return;
        var session = Current ?? throw new UnauthorizedAccessException("نشست کاربری معتبر نیست.");

        switch (entity)
        {
            case FinancialTransaction transaction:
                session.Demand(transaction.Direction == FinancialTransactionDirection.Payment
                    ? CompanyPermission.CreatePayment : CompanyPermission.CreateReceipt);
                break;
            case PaymentAllocation:
            case PaymentAllocationStatusHistory:
                session.Demand(CompanyPermission.ManageAllocations);
                break;
            case CheckInstrument:
            case FinancialTransactionEvent:
                session.Demand(CompanyPermission.ManageChecks);
                break;
            case Person:
            case PersonIdentifier:
            case PersonRole:
            case Invoice:
            case InvoiceReference:
            case InvoiceChangeHistory:
            case ImportBatch:
            case FiscalYear:
                session.Demand(CompanyPermission.ImportExcel);
                break;
        }
    }
}
