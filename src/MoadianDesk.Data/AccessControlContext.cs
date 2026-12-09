using MoadianDesk.Core.Entities;

namespace MoadianDesk.Data;

public static class AccessControlContext
{
    private static LocalUserSession? _session;
    private static int _enforced;
    private static readonly AsyncLocal<int> SuspendedDepth = new();

    public static LocalUserSession? Current => Volatile.Read(ref _session);
    public static bool IsEnforced => Volatile.Read(ref _enforced) == 1 && SuspendedDepth.Value == 0;

    public static void SetSession(LocalUserSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        Volatile.Write(ref _session, session);
        Volatile.Write(ref _enforced, 1);
    }

    public static IDisposable Suspend()
    {
        SuspendedDepth.Value++;
        return new EnforcementSuspension();
    }

    private sealed class EnforcementSuspension : IDisposable
    {
        private int _disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
                SuspendedDepth.Value = Math.Max(0, SuspendedDepth.Value - 1);
        }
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

    public static void DemandForEntity(object entity, Microsoft.EntityFrameworkCore.EntityState state, bool isCheckLifecycleMutation = false, bool isVoidLifecycleMutation = false, bool isAllocationMutation = false)
    {
        if (!IsEnforced) return;
        var session = Current ?? throw new UnauthorizedAccessException("نشست کاربری معتبر نیست.");

        if (isCheckLifecycleMutation && entity is (FinancialTransaction or PaymentAllocation or PaymentAllocationStatusHistory or FinancialTransactionEvent or Invoice))
        {
            session.Demand(CompanyPermission.ManageChecks);
            return;
        }
        if (isVoidLifecycleMutation && entity is (PaymentAllocation or PaymentAllocationStatusHistory or FinancialTransactionEvent or Invoice))
        {
            session.Demand(CompanyPermission.VoidFinancialOperations);
            return;
        }

        if (isAllocationMutation && entity is (PaymentAllocation or PaymentAllocationStatusHistory or FinancialTransactionEvent or Invoice))
        {
            session.Demand(CompanyPermission.ManageAllocations);
            return;
        }

        switch (entity)
        {
            case FinancialTransaction transaction when state == Microsoft.EntityFrameworkCore.EntityState.Added:
                session.Demand(transaction.Direction == FinancialTransactionDirection.Payment
                    ? CompanyPermission.CreatePayment : CompanyPermission.CreateReceipt);
                break;
            case FinancialTransaction when state == Microsoft.EntityFrameworkCore.EntityState.Modified:
                session.Demand(CompanyPermission.EditFinancialOperations);
                break;
            case FinancialTransaction:
                throw new UnauthorizedAccessException("حذف فیزیکی عملیات مالی مجاز نیست.");
            case PaymentAllocation:
            case PaymentAllocationStatusHistory:
                session.Demand(CompanyPermission.ManageAllocations);
                break;
            case CheckInstrument check when state == Microsoft.EntityFrameworkCore.EntityState.Added:
                session.Demand(check.Direction == CheckDirection.Issued
                    ? CompanyPermission.CreatePayment : CompanyPermission.CreateReceipt);
                break;
            case CheckInstrument:
                session.Demand(CompanyPermission.ManageChecks);
                break;
            case FinancialTransactionEvent transactionEvent when transactionEvent.EventType == FinancialEventType.Created:
                if (!session.HasPermission(CompanyPermission.CreatePayment) && !session.HasPermission(CompanyPermission.CreateReceipt))
                    throw new UnauthorizedAccessException("مجوز ثبت عملیات مالی به کاربر داده نشده است.");
                break;
            case FinancialTransactionEvent transactionEvent:
                session.Demand(transactionEvent.EventType switch
                {
                    FinancialEventType.Cleared or FinancialEventType.Bounced => CompanyPermission.ManageChecks,
                    FinancialEventType.Reversed => CompanyPermission.VoidFinancialOperations,
                    FinancialEventType.Updated => CompanyPermission.EditFinancialOperations,
                    FinancialEventType.AllocationCreated or FinancialEventType.AllocationReversed or FinancialEventType.AllocationStatusChanged => CompanyPermission.ManageAllocations,
                    _ => CompanyPermission.ViewFinancialOperations
                });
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
