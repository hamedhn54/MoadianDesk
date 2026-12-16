using Microsoft.EntityFrameworkCore;
using MoadianDesk.Core.Entities;
using MoadianDesk.Data;

namespace MoadianDesk.Services.Finance;

public sealed record FinancialAllocationInput(Guid InvoiceId, long AmountRial);
public sealed record FinancialTransactionAllocationInput(Guid FinancialTransactionId, long AmountRial);

public sealed record CreateFinancialTransactionBatchRowInput(
    FinancialTransactionMethod Method,
    long AmountRial,
    DateOnly TransactionDate,
    string? Description,
    string? CheckNumber = null,
    DateOnly? CheckIssueDate = null,
    DateOnly? CheckDueDate = null,
    string? SayadIdentifier = null,
    string? BankName = null,
    string? BranchName = null,
    string? AccountHolder = null);

public sealed record CreateFinancialTransactionInput(
    Guid PersonId,
    FinancialTransactionDirection Direction,
    FinancialTransactionMethod Method,
    long AmountRial,
    DateOnly TransactionDate,
    string? Description,
    IReadOnlyCollection<FinancialAllocationInput> Allocations);

public sealed record UpdateFinancialTransactionInput(
    Guid PersonId,
    FinancialTransactionDirection Direction,
    FinancialTransactionMethod Method,
    long AmountRial,
    DateOnly TransactionDate,
    string? Description);

public sealed record UpdateAllocationInput(long AmountRial, string? Notes = null);

public sealed record UpdateCheckInput(
    Guid PersonId,
    FinancialTransactionDirection Direction,
    string CheckNumber,
    long AmountRial,
    DateOnly IssueDate,
    DateOnly DueDate,
    string? SayadIdentifier,
    string? BankName,
    string? BranchName,
    string? AccountHolder,
    string? Notes);

/// <summary>Records actual receipts/payments and allocates them to eligible credit invoices.</summary>
public sealed class FinancialTransactionService(MoadianDbContext db)
{
    private readonly MoadianDbContext _db = db;
    private const string VoidedTransactionNotePrefix = "ابطال عملیات مالی";


    public async Task<CheckInstrument> CreateCheckAsync(Guid personId, FinancialTransactionDirection direction,
        string checkNumber, long amountRial, DateOnly issueDate, DateOnly dueDate,
        string? sayadIdentifier = null, string? bankName = null, string? branchName = null,
        string? accountHolder = null, string? notes = null, CancellationToken cancellationToken = default)
    {
        AccessControlContext.Demand(direction == FinancialTransactionDirection.Payment ? CompanyPermission.CreatePayment : CompanyPermission.CreateReceipt);

        if (!Enum.IsDefined(direction)) throw new InvalidOperationException("جهت چک معتبر نیست.");
        if (string.IsNullOrWhiteSpace(checkNumber)) throw new InvalidOperationException("شماره چک الزامی است.");
        if (amountRial <= 0) throw new InvalidOperationException("مبلغ چک باید بیشتر از صفر باشد.");
        if (dueDate < issueDate) throw new InvalidOperationException("تاریخ سررسید نمی‌تواند قبل از تاریخ صدور باشد.");
        await MoadianDatabase.InitializeAsync(_db, cancellationToken);
        if (!await _db.Persons.AnyAsync(x => x.Id == personId, cancellationToken))
            throw new InvalidOperationException("شخص انتخاب‌شده پیدا نشد.");
        var normalizedCheckNumber = NormalizeCheckNumber(checkNumber);
        var existingNumbers = await _db.CheckInstruments.AsNoTracking()
            .Select(x => x.CheckNumber).ToListAsync(cancellationToken);
        if (existingNumbers.Any(x => NormalizeCheckNumber(x) == normalizedCheckNumber))
            throw new InvalidOperationException("این شماره چک قبلاً در دفتر چک‌ها ثبت شده است.");
        var check = new CheckInstrument {
            PersonId = personId,
            Direction = direction == FinancialTransactionDirection.Receipt ? CheckDirection.Received : CheckDirection.Issued,
            CheckNumber = checkNumber.Trim(), AmountRial = amountRial, InstrumentDate = issueDate, DueDate = dueDate,
            SayadIdentifier = Clean(notes: sayadIdentifier), BankName = Clean(bankName),
            BranchName = Clean(branchName), AccountHolder = Clean(accountHolder), Status = CheckStatus.Pending
        };
        _db.CheckInstruments.Add(check);
        _db.FinancialTransactionEvents.Add(new FinancialTransactionEvent {
            CheckInstrument = check, EventType = FinancialEventType.Created, AmountRial = amountRial,
            EffectiveDate = issueDate, Notes = Clean(notes)
        });
        await _db.SaveChangesAsync(cancellationToken);
        return check;
    }

    public async Task<CheckInstrument> UpdateCheckAsync(
        Guid checkId, UpdateCheckInput input, CancellationToken cancellationToken = default)
    {
        AccessControlContext.Demand(CompanyPermission.ManageChecks);

        if (input.AmountRial <= 0) throw new InvalidOperationException("مبلغ چک باید بیشتر از صفر باشد.");
        if (string.IsNullOrWhiteSpace(input.CheckNumber)) throw new InvalidOperationException("شماره چک الزامی است.");
        if (input.DueDate < input.IssueDate) throw new InvalidOperationException("تاریخ سررسید نمی‌تواند قبل از تاریخ صدور باشد.");
        if (!Enum.IsDefined(input.Direction)) throw new InvalidOperationException("جهت چک معتبر نیست.");

        await MoadianDatabase.InitializeAsync(_db, cancellationToken);
        await using var tx = await _db.Database.BeginTransactionAsync(cancellationToken);
        var check = await _db.CheckInstruments.SingleOrDefaultAsync(x => x.Id == checkId, cancellationToken)
            ?? throw new InvalidOperationException("چک موردنظر پیدا نشد.");
        if (check.Status != CheckStatus.Pending || check.FinancialTransactionId.HasValue)
            throw new InvalidOperationException("فقط چک ثبت‌شده و هنوز وصول‌نشده قابل ویرایش است؛ چک‌های وصول‌شده یا دارای سابقه چرخه باید از مسیر اصلاحات حسابرسی بررسی شوند.");
        if (!await _db.Persons.AnyAsync(x => x.Id == input.PersonId, cancellationToken))
            throw new InvalidOperationException("شخص انتخاب‌شده در پرونده اشخاص پیدا نشد.");
        var normalizedCheckNumber = NormalizeCheckNumber(input.CheckNumber);
        var existingNumbers = await _db.CheckInstruments.AsNoTracking()
            .Where(x => x.Id != checkId).Select(x => x.CheckNumber).ToListAsync(cancellationToken);
        if (existingNumbers.Any(x => NormalizeCheckNumber(x) == normalizedCheckNumber))
            throw new InvalidOperationException("این شماره چک قبلاً در دفتر چک‌ها ثبت شده است.");

        var old = $"شخص: {check.PersonId}، جهت: {check.Direction}، شماره: {check.CheckNumber}، مبلغ: {check.AmountRial:N0}، صدور: {check.InstrumentDate:yyyy-MM-dd}، سررسید: {check.DueDate:yyyy-MM-dd}، صیادی: {check.SayadIdentifier}، بانک: {check.BankName}، شعبه: {check.BranchName}، صاحب حساب: {check.AccountHolder}";
        check.PersonId = input.PersonId;
        check.Direction = input.Direction == FinancialTransactionDirection.Receipt ? CheckDirection.Received : CheckDirection.Issued;
        check.CheckNumber = input.CheckNumber.Trim();
        check.AmountRial = input.AmountRial;
        check.InstrumentDate = input.IssueDate;
        check.DueDate = input.DueDate;
        check.SayadIdentifier = Clean(input.SayadIdentifier);
        check.BankName = Clean(input.BankName);
        check.BranchName = Clean(input.BranchName);
        check.AccountHolder = Clean(input.AccountHolder);

        var updated = $"شخص: {check.PersonId}، جهت: {check.Direction}، شماره: {check.CheckNumber}، مبلغ: {check.AmountRial:N0}، صدور: {check.InstrumentDate:yyyy-MM-dd}، سررسید: {check.DueDate:yyyy-MM-dd}، صیادی: {check.SayadIdentifier}، بانک: {check.BankName}، شعبه: {check.BranchName}، صاحب حساب: {check.AccountHolder}";
        _db.FinancialTransactionEvents.Add(new FinancialTransactionEvent
        {
            CheckInstrumentId = check.Id,
            EventType = FinancialEventType.Updated,
            AmountRial = check.AmountRial,
            EffectiveDate = check.InstrumentDate,
            Notes = $"ویرایش مشخصات چک | قبل: {old} | بعد: {updated}" +
                (string.IsNullOrWhiteSpace(input.Notes) ? "" : $" | {input.Notes.Trim()}")
        });
        await _db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return check;
    }

    public async Task<CheckInstrument> ChangeCheckStatusAsync(Guid checkId, CheckStatus newStatus,
        DateOnly effectiveDate, string? notes = null, CancellationToken cancellationToken = default)
    {
        AccessControlContext.Demand(CompanyPermission.ManageChecks);

        if (!Enum.IsDefined(newStatus)) throw new InvalidOperationException("وضعیت چک معتبر نیست.");
        await MoadianDatabase.InitializeAsync(_db, cancellationToken);
        await using var tx = await _db.Database.BeginTransactionAsync(cancellationToken);
        var check = await _db.CheckInstruments.SingleOrDefaultAsync(x => x.Id == checkId, cancellationToken)
            ?? throw new InvalidOperationException("چک موردنظر پیدا نشد.");
        if (check.Status == newStatus)
            throw new InvalidOperationException("چک از قبل در این وضعیت قرار دارد.");
        if (check.Status == CheckStatus.Cancelled)
            throw new InvalidOperationException("چک باطل‌شده قابل تغییر وضعیت نیست.");
        if (newStatus == CheckStatus.Pending && check.Status != CheckStatus.Bounced)
            throw new InvalidOperationException("بازگرداندن وضعیت به «در انتظار سررسید» فقط برای چک برگشتی مجاز است.");
        var wasCleared = check.Status == CheckStatus.Cleared;
        if (effectiveDate < check.InstrumentDate)
            throw new InvalidOperationException("تاریخ اقدام نمی‌تواند قبل از تاریخ صدور چک باشد.");

        if (newStatus == CheckStatus.Pending) {
            var previousTransactionId = check.FinancialTransactionId;
            check.Status = CheckStatus.Pending;
            check.ClearedDate = null;
            check.FinancialTransactionId = null;
            _db.FinancialTransactionEvents.Add(new FinancialTransactionEvent
            {
                CheckInstrumentId = check.Id,
                EventType = FinancialEventType.Updated,
                AmountRial = check.AmountRial,
                EffectiveDate = effectiveDate,
                Notes = $"بازگشت چک برگشتی به وضعیت در انتظار سررسید؛ عملیات مالی قبلی: {previousTransactionId?.ToString() ?? "ندارد"}. اثر مالی وصول قبلی در زمان برگشت چک معکوس شده و مجدداً اعمال نمی‌شود."
            });
        } else if (newStatus == CheckStatus.Cleared) {
            if (effectiveDate < check.DueDate) throw new InvalidOperationException("وصول قبل از سررسید مجاز نیست.");
            var financial = new FinancialTransaction {
                PersonId = check.PersonId,
                Direction = check.Direction == CheckDirection.Issued ? FinancialTransactionDirection.Payment : FinancialTransactionDirection.Receipt,
                Method = FinancialTransactionMethod.Check, AmountRial = check.AmountRial,
                TransactionDate = effectiveDate, Description = $"وصول چک شماره {check.CheckNumber}"
            };
            _db.FinancialTransactions.Add(financial);
            using (AccessControlContext.Suspend())
                await _db.SaveChangesAsync(cancellationToken);
            check.FinancialTransactionId = financial.Id;
            check.ClearedDate = effectiveDate;
            check.Status = CheckStatus.Cleared;
            _db.FinancialTransactionEvents.Add(new FinancialTransactionEvent {
                FinancialTransactionId = financial.Id, CheckInstrumentId = check.Id,
                EventType = FinancialEventType.Cleared, AmountRial = check.AmountRial,
                EffectiveDate = effectiveDate, Notes = Clean(notes)
            });
        } else if (newStatus == CheckStatus.Bounced) {
            check.Status = CheckStatus.Bounced;
            _db.FinancialTransactionEvents.Add(new FinancialTransactionEvent {
                FinancialTransactionId = check.FinancialTransactionId, CheckInstrumentId = check.Id,
                EventType = FinancialEventType.Bounced, AmountRial = check.AmountRial,
                EffectiveDate = effectiveDate, Notes = Clean(notes)
            });

            // A pending check has never affected invoice balances. A cleared check may
            // already have allocations, so reverse those effects atomically and retain
            // the allocation history as append-only audit events.
            if (wasCleared && check.FinancialTransactionId.HasValue) {
                var financialId = check.FinancialTransactionId.Value;
                var clearedEvents = await _db.FinancialTransactionEvents
                    .Where(x => x.FinancialTransactionId == financialId &&
                        x.CheckInstrumentId == check.Id && x.EventType == FinancialEventType.Cleared)
                    .ToListAsync(cancellationToken);
                var clearedEvent = clearedEvents
                    .OrderByDescending(x => x.CreatedAtUtc)
                    .FirstOrDefault();

                var allocations = await _db.PaymentAllocations
                    .Include(x => x.Invoice)
                    .Where(x => x.FinancialTransactionId == financialId)
                    .ToListAsync(cancellationToken);

                foreach (var allocation in allocations.Where(x => !x.IsFinanciallyReversed)) {
                    if (allocation.SystemStatus == AllocationSystemStatus.Confirmed)
                        allocation.Invoice.InternalBalanceRial += allocation.AmountRial;
                    allocation.IsFinanciallyReversed = true;
                    _db.FinancialTransactionEvents.Add(new FinancialTransactionEvent {
                        FinancialTransactionId = financialId, CheckInstrumentId = check.Id,
                        EventType = FinancialEventType.AllocationReversed,
                        AmountRial = allocation.AmountRial, EffectiveDate = effectiveDate,
                        Notes = $"برگشت تخصیص صورتحساب {allocation.Invoice.TaxInvoiceNumber} به علت برگشت چک؛ وضعیت سامانه‌ای: {allocation.SystemStatus}"
                    });
                }

                _db.FinancialTransactionEvents.Add(new FinancialTransactionEvent {
                    FinancialTransactionId = financialId, CheckInstrumentId = check.Id,
                    RelatedEventId = clearedEvent?.Id,
                    EventType = FinancialEventType.Reversed, AmountRial = check.AmountRial,
                    EffectiveDate = effectiveDate, Notes = "معکوس‌سازی اثر مالی وصول چک برگشتی"
                });
            }
        } else if (newStatus == CheckStatus.Cancelled) {
            if (check.Status == CheckStatus.Cleared) throw new InvalidOperationException("چک وصول‌شده قابل ابطال نیست.");
            check.Status = CheckStatus.Cancelled;
            _db.FinancialTransactionEvents.Add(new FinancialTransactionEvent {
                CheckInstrumentId = check.Id, EventType = FinancialEventType.Reversed,
                AmountRial = check.AmountRial, EffectiveDate = effectiveDate,
                Notes = Clean(notes) ?? "ابطال چک پیش از وصول"
            });
        } else throw new InvalidOperationException("وضعیت درخواستی معتبر نیست.");
        await _db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return check;
    }

    public async Task<FinancialTransaction> UpdateAsync(
        Guid financialTransactionId,
        UpdateFinancialTransactionInput input,
        CancellationToken cancellationToken = default)
    {
        AccessControlContext.Demand(CompanyPermission.EditFinancialOperations);

        if (!Enum.IsDefined(input.Direction) || !Enum.IsDefined(input.Method))
            throw new InvalidOperationException("نوع عملیات یا روش پرداخت معتبر نیست.");
        if (input.AmountRial <= 0)
            throw new InvalidOperationException("مبلغ عملیات باید بیشتر از صفر باشد.");
        if (input.Method == FinancialTransactionMethod.Check)
            throw new InvalidOperationException("روش چک از طریق ویرایش عملیات عادی قابل تغییر نیست.");
        if (input.Direction == FinancialTransactionDirection.Receipt &&
            input.Method == FinancialTransactionMethod.LetterOfCredit)
            throw new InvalidOperationException("اعتبار اسنادی فقط برای پرداخت مجاز است.");

        await MoadianDatabase.InitializeAsync(_db, cancellationToken);
        await using var tx = await _db.Database.BeginTransactionAsync(cancellationToken);
        var transaction = await _db.FinancialTransactions
            .Include(x => x.Allocations)
            .SingleOrDefaultAsync(x => x.Id == financialTransactionId, cancellationToken)
            ?? throw new InvalidOperationException("عملیات مالی موردنظر پیدا نشد.");

        if (await IsVoidedTransactionAsync(transaction.Id, cancellationToken))
            throw new InvalidOperationException("عملیات ابطال‌شده قابل ویرایش نیست؛ سابقه آن فقط برای مشاهده نگهداری می‌شود.");
        if (transaction.Method == FinancialTransactionMethod.Check ||
            await _db.CheckInstruments.AnyAsync(x => x.FinancialTransactionId == transaction.Id, cancellationToken))
            throw new InvalidOperationException("اطلاعات عملیات مرتبط با چک باید از بخش مدیریت چرخه چک اصلاح شود.");

        var activeAllocated = transaction.Allocations
            .Where(x => !x.IsFinanciallyReversed && x.SystemStatus != AllocationSystemStatus.Rejected)
            .Sum(x => x.AmountRial);
        if (input.AmountRial < activeAllocated)
            throw new InvalidOperationException("مبلغ جدید نمی‌تواند از مجموع تخصیص‌های فعال فعلی کمتر باشد.");

        if (transaction.Allocations.Count > 0 &&
            (transaction.PersonId != input.PersonId || transaction.Direction != input.Direction))
            throw new InvalidOperationException("شخص یا جهت عملیات دارای تخصیص را نمی‌توان تغییر داد؛ ابتدا تخصیص‌ها باید اصلاح شوند.");

        if (!await _db.Persons.AnyAsync(x => x.Id == input.PersonId, cancellationToken))
            throw new InvalidOperationException("شخص انتخاب‌شده در پرونده اشخاص پیدا نشد.");

        var oldDescription = transaction.Description ?? "—";
        var newDescription = Clean(input.Description) ?? "—";
        var audit = $"ویرایش عملیات | مبلغ: {transaction.AmountRial:N0} ← {input.AmountRial:N0} | تاریخ: {transaction.TransactionDate:yyyy-MM-dd} ← {input.TransactionDate:yyyy-MM-dd} | روش: {transaction.Method} ← {input.Method} | شخص: {transaction.PersonId} ← {input.PersonId} | شرح: {oldDescription} ← {newDescription}";

        transaction.PersonId = input.PersonId;
        transaction.Direction = input.Direction;
        transaction.Method = input.Method;
        transaction.AmountRial = input.AmountRial;
        transaction.TransactionDate = input.TransactionDate;
        transaction.Description = Clean(input.Description);

        _db.FinancialTransactionEvents.Add(new FinancialTransactionEvent
        {
            FinancialTransactionId = transaction.Id,
            EventType = FinancialEventType.Updated,
            AmountRial = input.AmountRial,
            EffectiveDate = input.TransactionDate,
            Notes = audit
        });

        await _db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return transaction;
    }

    public async Task DeleteAsync(Guid financialTransactionId, string? reason = null,
        CancellationToken cancellationToken = default)
    {
        AccessControlContext.Demand(CompanyPermission.VoidFinancialOperations);

        await MoadianDatabase.InitializeAsync(_db, cancellationToken);
        await using var tx = await _db.Database.BeginTransactionAsync(cancellationToken);
        var transaction = await _db.FinancialTransactions
            .Include(x => x.Allocations)
            .SingleOrDefaultAsync(x => x.Id == financialTransactionId, cancellationToken)
            ?? throw new InvalidOperationException("عملیات مالی موردنظر پیدا نشد.");

        if (transaction.Method == FinancialTransactionMethod.Check ||
            await _db.CheckInstruments.AnyAsync(x => x.FinancialTransactionId == transaction.Id, cancellationToken))
            throw new InvalidOperationException("عملیات مرتبط با چک از این مسیر قابل حذف نیست؛ چرخه چک را از بخش مدیریت چک پیگیری کنید.");
        if (transaction.Allocations.Count != 0)
            throw new InvalidOperationException("عملیات دارای تخصیص است و قابل حذف نیست؛ ابتدا باید تخصیص‌های آن از مسیر مدیریت تخصیص‌ها تعیین تکلیف شوند.");
        if (await IsVoidedTransactionAsync(transaction.Id, cancellationToken))
            throw new InvalidOperationException("این عملیات قبلاً حذف شده یا باطل شده است.");

        // A transaction with no allocations has no invoice-balance effect to reverse.
        // Remove its audit events in the same database transaction so no orphaned history remains.
        var events = await _db.FinancialTransactionEvents
            .Where(x => x.FinancialTransactionId == transaction.Id)
            .ToListAsync(cancellationToken);
        _db.FinancialTransactionEvents.RemoveRange(events);
        _db.FinancialTransactions.Remove(transaction);
        // The service has already enforced VoidFinancialOperations and verified that
        // there are no allocations or check links; permit this controlled physical delete.
        using (AccessControlContext.Suspend())
            await _db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
    }

    private Task<bool> IsVoidedTransactionAsync(Guid transactionId, CancellationToken cancellationToken) =>
        _db.FinancialTransactionEvents.AsNoTracking().AnyAsync(x =>
            x.FinancialTransactionId == transactionId && x.EventType == FinancialEventType.Reversed &&
            x.Notes != null && x.Notes.StartsWith(VoidedTransactionNotePrefix), cancellationToken);

    private static string? Clean(string? notes) => string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();

    public async Task<FinancialTransaction> CreateUnallocatedAsync(
        CreateFinancialTransactionInput input, CancellationToken cancellationToken = default)
    {
        AccessControlContext.Demand(input.Direction == FinancialTransactionDirection.Payment ? CompanyPermission.CreatePayment : CompanyPermission.CreateReceipt);

        if (!Enum.IsDefined(input.Direction) || !Enum.IsDefined(input.Method))
            throw new InvalidOperationException("نوع عملیات یا روش پرداخت معتبر نیست.");
        if (input.AmountRial <= 0)
            throw new InvalidOperationException("مبلغ پرداخت یا دریافت باید بیشتر از صفر باشد.");
        if (input.Method == FinancialTransactionMethod.Check)
            throw new InvalidOperationException("چک تا زمان وصول، پرداخت یا دریافت محسوب نمی‌شود.");
        if (input.Direction == FinancialTransactionDirection.Receipt &&
            input.Method == FinancialTransactionMethod.LetterOfCredit)
            throw new InvalidOperationException("اعتبار اسنادی فقط برای پرداخت مجاز است.");
        if (input.Allocations.Count != 0)
            throw new InvalidOperationException("ثبت عملیات مالی مستقل از تخصیص است؛ تخصیص را از بخش مستقل انجام دهید.");

        await MoadianDatabase.InitializeAsync(_db, cancellationToken);
        if (!await _db.Persons.AnyAsync(x => x.Id == input.PersonId, cancellationToken))
            throw new InvalidOperationException("شخص انتخاب‌شده در پرونده اشخاص پیدا نشد.");

        var transaction = new FinancialTransaction
        {
            PersonId = input.PersonId, Direction = input.Direction, Method = input.Method,
            AmountRial = input.AmountRial, TransactionDate = input.TransactionDate,
            Description = Clean(input.Description)
        };
        _db.FinancialTransactions.Add(transaction);
        _db.FinancialTransactionEvents.Add(new FinancialTransactionEvent
        {
            FinancialTransaction = transaction, EventType = FinancialEventType.Created,
            AmountRial = input.AmountRial, EffectiveDate = input.TransactionDate,
            Notes = transaction.Description
        });
        await _db.SaveChangesAsync(cancellationToken);
        return transaction;
    }

    /// <summary>
    /// Saves a multi-row entry in one database transaction. Every non-check row becomes
    /// its own FinancialTransaction; check rows become independent CheckInstrument records.
    /// </summary>
    public async Task<int> CreateBatchAsync(
        Guid personId,
        FinancialTransactionDirection direction,
        IReadOnlyCollection<CreateFinancialTransactionBatchRowInput> rows,
        CancellationToken cancellationToken = default)
    {
        AccessControlContext.Demand(direction == FinancialTransactionDirection.Payment
            ? CompanyPermission.CreatePayment : CompanyPermission.CreateReceipt);
        if (!Enum.IsDefined(direction))
            throw new InvalidOperationException("جهت عملیات معتبر نیست.");
        if (rows.Count is < 1 or > 50)
            throw new InvalidOperationException("تعداد ردیف‌ها باید بین ۱ تا ۵۰ باشد.");

        var items = rows.ToList();
        var checkRows = items.Where(x => x.Method == FinancialTransactionMethod.Check).ToList();
        foreach (var row in items)
        {
            if (!Enum.IsDefined(row.Method))
                throw new InvalidOperationException("روش یکی از ردیف‌ها معتبر نیست.");
            if (row.AmountRial <= 0)
                throw new InvalidOperationException("مبلغ هر ردیف باید بیشتر از صفر باشد.");
            if (direction == FinancialTransactionDirection.Receipt &&
                row.Method == FinancialTransactionMethod.LetterOfCredit)
                throw new InvalidOperationException("اعتبار اسنادی فقط برای پرداخت مجاز است.");
            if (row.Method == FinancialTransactionMethod.Check)
            {
                if (string.IsNullOrWhiteSpace(row.CheckNumber) ||
                    !row.CheckIssueDate.HasValue || !row.CheckDueDate.HasValue)
                    throw new InvalidOperationException("برای هر ردیف چک، شماره، تاریخ صدور و تاریخ سررسید الزامی است.");
                if (row.CheckDueDate.Value < row.CheckIssueDate.Value)
                    throw new InvalidOperationException("تاریخ سررسید چک نمی‌تواند قبل از تاریخ صدور باشد.");
            }
        }

        var normalizedNumbers = checkRows.Select(x => NormalizeCheckNumber(x.CheckNumber!)).ToList();
        if (normalizedNumbers.Distinct(StringComparer.Ordinal).Count() != normalizedNumbers.Count)
            throw new InvalidOperationException("شماره چک در ردیف‌های همین فرم تکراری است.");

        await MoadianDatabase.InitializeAsync(_db, cancellationToken);
        if (!await _db.Persons.AnyAsync(x => x.Id == personId, cancellationToken))
            throw new InvalidOperationException("شخص انتخاب‌شده در پرونده اشخاص پیدا نشد.");

        if (normalizedNumbers.Count > 0)
        {
            var existingNumbers = await _db.CheckInstruments.AsNoTracking()
                .Select(x => x.CheckNumber).ToListAsync(cancellationToken);
            if (existingNumbers.Any(x => normalizedNumbers.Contains(NormalizeCheckNumber(x))))
                throw new InvalidOperationException("حداقل یکی از شماره‌چک‌های واردشده قبلاً ثبت شده است.");
        }

        await using var tx = await _db.Database.BeginTransactionAsync(cancellationToken);
        foreach (var row in items)
        {
            if (row.Method == FinancialTransactionMethod.Check)
            {
                var check = new CheckInstrument
                {
                    PersonId = personId,
                    Direction = direction == FinancialTransactionDirection.Receipt
                        ? CheckDirection.Received : CheckDirection.Issued,
                    CheckNumber = row.CheckNumber!.Trim(),
                    AmountRial = row.AmountRial,
                    InstrumentDate = row.CheckIssueDate!.Value,
                    DueDate = row.CheckDueDate!.Value,
                    SayadIdentifier = Clean(row.SayadIdentifier),
                    BankName = Clean(row.BankName),
                    BranchName = Clean(row.BranchName),
                    AccountHolder = Clean(row.AccountHolder),
                    Status = CheckStatus.Pending
                };
                _db.CheckInstruments.Add(check);
                _db.FinancialTransactionEvents.Add(new FinancialTransactionEvent
                {
                    CheckInstrument = check,
                    EventType = FinancialEventType.Created,
                    AmountRial = row.AmountRial,
                    EffectiveDate = row.CheckIssueDate.Value,
                    Notes = Clean(row.Description)
                });
            }
            else
            {
                var transaction = new FinancialTransaction
                {
                    PersonId = personId,
                    Direction = direction,
                    Method = row.Method,
                    AmountRial = row.AmountRial,
                    TransactionDate = row.TransactionDate,
                    Description = Clean(row.Description)
                };
                _db.FinancialTransactions.Add(transaction);
                _db.FinancialTransactionEvents.Add(new FinancialTransactionEvent
                {
                    FinancialTransaction = transaction,
                    EventType = FinancialEventType.Created,
                    AmountRial = row.AmountRial,
                    EffectiveDate = row.TransactionDate,
                    Notes = transaction.Description
                });
            }
        }

        await _db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return items.Count;
    }

    public async Task<FinancialTransaction> CreateAndAllocateAsync(
        CreateFinancialTransactionInput input, Guid invoiceId, long allocationAmountRial,
        CancellationToken cancellationToken = default)
    {
        AccessControlContext.Demand(input.Direction == FinancialTransactionDirection.Payment ? CompanyPermission.CreatePayment : CompanyPermission.CreateReceipt);
        AccessControlContext.Demand(CompanyPermission.ManageAllocations);

        if (!Enum.IsDefined(input.Direction) || !Enum.IsDefined(input.Method))
            throw new InvalidOperationException("نوع عملیات یا روش پرداخت معتبر نیست.");
        if (input.AmountRial <= 0 || allocationAmountRial <= 0)
            throw new InvalidOperationException("مبلغ عملیات و مبلغ تخصیص باید بیشتر از صفر باشند.");
        if (input.Method == FinancialTransactionMethod.Check)
            throw new InvalidOperationException("چک وصول‌نشده قابل تخصیص نیست؛ برای چک از مسیر ثبت و وصول استفاده کنید.");
        if (input.Direction == FinancialTransactionDirection.Receipt &&
            input.Method == FinancialTransactionMethod.LetterOfCredit)
            throw new InvalidOperationException("اعتبار اسنادی فقط برای پرداخت مجاز است.");
        if (allocationAmountRial > input.AmountRial)
            throw new InvalidOperationException("مبلغ تخصیص نمی‌تواند از مبلغ کل عملیات بیشتر باشد.");
        if (input.Allocations.Count != 0)
            throw new InvalidOperationException("در ثبت یکپارچه، فقط تخصیص صورتحساب جاری پذیرفته می‌شود.");

        await MoadianDatabase.InitializeAsync(_db, cancellationToken);
        await using var tx = await _db.Database.BeginTransactionAsync(cancellationToken);
        if (!await _db.Persons.AnyAsync(x => x.Id == input.PersonId, cancellationToken))
            throw new InvalidOperationException("شخص انتخاب‌شده در پرونده اشخاص پیدا نشد.");

        var invoice = await _db.Invoices.SingleOrDefaultAsync(x => x.Id == invoiceId, cancellationToken)
            ?? throw new InvalidOperationException("صورتحساب انتخاب‌شده پیدا نشد.");
        var requiredDirection = input.Direction == FinancialTransactionDirection.Payment
            ? InvoiceDirection.Purchase : InvoiceDirection.Sales;
        if (invoice.PersonId != input.PersonId)
            throw new InvalidOperationException("شخص عملیات مالی باید با شخص صورتحساب یکسان باشد.");
        if (invoice.Direction != requiredDirection)
            throw new InvalidOperationException("جهت عملیات مالی با جهت صورتحساب همخوانی ندارد.");
        if (!invoice.IsEligibleForDefinitiveBalance || invoice.IsRejected || invoice.IsVoided ||
            invoice.IsAwaitingResponse || invoice.SystemSettlementBalanceRial <= 0)
            throw new InvalidOperationException("فقط صورتحساب نسیه تأییدشده و دارای مانده قابل تخصیص است.");

        var reserved = await _db.PaymentAllocations
            .Where(x => x.InvoiceId == invoiceId && !x.IsFinanciallyReversed &&
                (x.SystemStatus == AllocationSystemStatus.Pending || x.SystemStatus == AllocationSystemStatus.NoResponse))
            .SumAsync(x => (long?)x.AmountRial, cancellationToken) ?? 0;
        if (allocationAmountRial > invoice.InternalBalanceRial - reserved)
            throw new InvalidOperationException("مبلغ تخصیص از مانده قابل تخصیص صورتحساب پس از کسر موارد در انتظار واکنش بیشتر است.");

        var transaction = new FinancialTransaction
        {
            PersonId = input.PersonId,
            Direction = input.Direction,
            Method = input.Method,
            AmountRial = input.AmountRial,
            TransactionDate = input.TransactionDate,
            Description = Clean(input.Description)
        };
        _db.FinancialTransactions.Add(transaction);
        _db.FinancialTransactionEvents.Add(new FinancialTransactionEvent
        {
            FinancialTransaction = transaction,
            EventType = FinancialEventType.Created,
            AmountRial = input.AmountRial,
            EffectiveDate = input.TransactionDate,
            Notes = transaction.Description
        });
        var allocation = new PaymentAllocation
        {
            FinancialTransaction = transaction,
            InvoiceId = invoice.Id,
            AmountRial = allocationAmountRial,
            SystemStatus = AllocationSystemStatus.Pending,
            StatusChangedAtUtc = DateTimeOffset.UtcNow
        };
        _db.PaymentAllocations.Add(allocation);
        _db.PaymentAllocationStatusHistory.Add(new PaymentAllocationStatusHistory
        {
            PaymentAllocation = allocation,
            PreviousStatus = null,
            NewStatus = AllocationSystemStatus.Pending,
            Notes = "ثبت یکپارچه عملیات و تخصیص از پرونده صورتحساب؛ در انتظار واکنش",
            ChangedAtUtc = allocation.StatusChangedAtUtc
        });
        _db.FinancialTransactionEvents.Add(new FinancialTransactionEvent
        {
            FinancialTransaction = transaction,
            EventType = FinancialEventType.AllocationCreated,
            AmountRial = allocationAmountRial,
            EffectiveDate = input.TransactionDate,
            Notes = $"{invoice.TaxInvoiceNumber} | در انتظار واکنش"
        });

        await _db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return transaction;
    }

    public async Task AllocateAsync(Guid financialTransactionId,
        IReadOnlyCollection<FinancialAllocationInput> requestedAllocations,
        CancellationToken cancellationToken = default)
    {
        AccessControlContext.Demand(CompanyPermission.ManageAllocations);

        if (requestedAllocations.Count == 0)
            throw new InvalidOperationException("حداقل یک صورتحساب و مبلغ تخصیص را وارد کنید.");
        if (requestedAllocations.Any(x => x.AmountRial <= 0))
            throw new InvalidOperationException("مبلغ هر تخصیص باید بیشتر از صفر باشد.");
        if (requestedAllocations.Select(x => x.InvoiceId).Distinct().Count() != requestedAllocations.Count)
            throw new InvalidOperationException("هر صورتحساب را فقط یک بار در هر ثبت تخصیص وارد کنید.");

        await MoadianDatabase.InitializeAsync(_db, cancellationToken);
        await using var tx = await _db.Database.BeginTransactionAsync(cancellationToken);
        var transaction = await _db.FinancialTransactions
            .Include(x => x.Allocations)
            .SingleOrDefaultAsync(x => x.Id == financialTransactionId, cancellationToken)
            ?? throw new InvalidOperationException("عملیات مالی انتخاب‌شده پیدا نشد.");

        if (await IsVoidedTransactionAsync(transaction.Id, cancellationToken))
            throw new InvalidOperationException("برای عملیات ابطال‌شده امکان ثبت تخصیص جدید وجود ندارد.");

        if (transaction.Method == FinancialTransactionMethod.Check)
        {
            var cleared = await _db.CheckInstruments.AnyAsync(x =>
                x.FinancialTransactionId == transaction.Id && x.Status == CheckStatus.Cleared, cancellationToken);
            if (!cleared) throw new InvalidOperationException("فقط چک وصول‌شده قابلیت تخصیص دارد.");
        }
        var reversedCheck = await _db.CheckInstruments.AnyAsync(x =>
            x.FinancialTransactionId == transaction.Id &&
            (x.Status == CheckStatus.Bounced || x.Status == CheckStatus.Cancelled), cancellationToken);
        if (reversedCheck) throw new InvalidOperationException("چک برگشتی یا باطل‌شده قابل تخصیص نیست.");

        var alreadyAllocated = transaction.Allocations
            .Where(x => !x.IsFinanciallyReversed && x.SystemStatus != AllocationSystemStatus.Rejected)
            .Sum(x => x.AmountRial);
        var requestedTotal = requestedAllocations.Sum(x => x.AmountRial);
        if (requestedTotal > transaction.AmountRial - alreadyAllocated)
            throw new InvalidOperationException("مجموع تخصیص جدید از مبلغ تخصیص‌نیافته عملیات بیشتر است.");

        var invoiceIds = requestedAllocations.Select(x => x.InvoiceId).ToList();
        var invoices = await _db.Invoices.Where(x => invoiceIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, cancellationToken);
        if (invoices.Count != invoiceIds.Count)
            throw new InvalidOperationException("یک یا چند صورتحساب انتخاب‌شده پیدا نشد.");

        var requiredDirection = transaction.Direction == FinancialTransactionDirection.Payment
            ? InvoiceDirection.Purchase : InvoiceDirection.Sales;

        foreach (var item in requestedAllocations)
        {
            var invoice = invoices[item.InvoiceId];
            if (invoice.PersonId != transaction.PersonId)
                throw new InvalidOperationException("تخصیص به صورتحساب شخص دیگری مجاز نیست.");
            if (invoice.Direction != requiredDirection)
                throw new InvalidOperationException("جهت صورتحساب با نوع عملیات مالی همخوانی ندارد.");
            if (!invoice.IsEligibleForDefinitiveBalance || invoice.IsRejected || invoice.IsVoided ||
                invoice.IsAwaitingResponse || invoice.SystemSettlementBalanceRial <= 0)
                throw new InvalidOperationException("فقط صورتحساب نسیه تأییدشده و دارای مانده قابل تخصیص است.");

            var reserved = await _db.PaymentAllocations
                .Where(a => a.InvoiceId == invoice.Id && !a.IsFinanciallyReversed &&
                    (a.SystemStatus == AllocationSystemStatus.Pending || a.SystemStatus == AllocationSystemStatus.NoResponse))
                .SumAsync(a => (long?)a.AmountRial, cancellationToken) ?? 0;
            if (item.AmountRial > invoice.InternalBalanceRial - reserved)
                throw new InvalidOperationException($"مبلغ تخصیص صورتحساب {invoice.TaxInvoiceNumber} از مانده قابل تخصیص پس از کسر موارد در انتظار واکنش بیشتر است.");
        }

        foreach (var item in requestedAllocations)
        {
            var invoice = invoices[item.InvoiceId];
            var allocation = new PaymentAllocation
            {
                FinancialTransactionId = transaction.Id,
                InvoiceId = invoice.Id,
                AmountRial = item.AmountRial,
                SystemStatus = AllocationSystemStatus.Pending,
                StatusChangedAtUtc = DateTimeOffset.UtcNow
            };
            _db.PaymentAllocations.Add(allocation);
            _db.PaymentAllocationStatusHistory.Add(new PaymentAllocationStatusHistory
            {
                PaymentAllocation = allocation,
                PreviousStatus = null,
                NewStatus = AllocationSystemStatus.Pending,
                Notes = "ایجاد تخصیص؛ وضعیت اولیه در انتظار واکنش",
                ChangedAtUtc = allocation.StatusChangedAtUtc
            });
            _db.FinancialTransactionEvents.Add(new FinancialTransactionEvent
            {
                FinancialTransactionId = transaction.Id,
                EventType = FinancialEventType.AllocationCreated,
                AmountRial = item.AmountRial,
                EffectiveDate = transaction.TransactionDate,
                Notes = $"{invoice.TaxInvoiceNumber} | در انتظار واکنش"
            });
        }
        await _db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
    }

    public async Task AllocateTransactionsToInvoiceAsync(
        Guid invoiceId,
        IReadOnlyCollection<FinancialTransactionAllocationInput> requestedTransactions,
        CancellationToken cancellationToken = default)
    {
        AccessControlContext.Demand(CompanyPermission.ManageAllocations);

        if (requestedTransactions.Count == 0)
            throw new InvalidOperationException("حداقل یک عملیات مالی و مبلغ تخصیص را وارد کنید.");
        if (requestedTransactions.Any(x => x.AmountRial <= 0))
            throw new InvalidOperationException("مبلغ هر تخصیص باید بیشتر از صفر باشد.");
        if (requestedTransactions.Select(x => x.FinancialTransactionId).Distinct().Count() != requestedTransactions.Count)
            throw new InvalidOperationException("هر عملیات مالی را فقط یک بار در هر ثبت تخصیص وارد کنید.");

        await MoadianDatabase.InitializeAsync(_db, cancellationToken);
        await using var tx = await _db.Database.BeginTransactionAsync(cancellationToken);

        var invoice = await _db.Invoices.SingleOrDefaultAsync(x => x.Id == invoiceId, cancellationToken)
            ?? throw new InvalidOperationException("صورتحساب انتخاب‌شده پیدا نشد.");
        if (!invoice.IsEligibleForDefinitiveBalance || invoice.IsRejected || invoice.IsVoided ||
            invoice.IsAwaitingResponse || invoice.SystemSettlementBalanceRial <= 0)
            throw new InvalidOperationException("فقط صورتحساب نسیه واجد شرایط و دارای مانده قابل تخصیص است.");

        var reservedOnInvoice = await _db.PaymentAllocations
            .Where(x => x.InvoiceId == invoiceId && !x.IsFinanciallyReversed &&
                (x.SystemStatus == AllocationSystemStatus.Pending || x.SystemStatus == AllocationSystemStatus.NoResponse))
            .SumAsync(x => (long?)x.AmountRial, cancellationToken) ?? 0;
        var requestedTotal = requestedTransactions.Sum(x => x.AmountRial);
        if (requestedTotal > invoice.InternalBalanceRial - reservedOnInvoice)
            throw new InvalidOperationException("مجموع تخصیص‌ها از مانده قابل تخصیص صورتحساب پس از کسر رزروهای فعال بیشتر است.");

        var transactionIds = requestedTransactions.Select(x => x.FinancialTransactionId).ToList();
        var transactions = await _db.FinancialTransactions
            .Include(x => x.Allocations)
            .Where(x => transactionIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, cancellationToken);
        if (transactions.Count != transactionIds.Count)
            throw new InvalidOperationException("یک یا چند عملیات مالی انتخاب‌شده پیدا نشد.");

        var requiredDirection = invoice.Direction == InvoiceDirection.Purchase
            ? FinancialTransactionDirection.Payment : FinancialTransactionDirection.Receipt;

        foreach (var item in requestedTransactions)
        {
            var transaction = transactions[item.FinancialTransactionId];
            if (transaction.PersonId != invoice.PersonId)
                throw new InvalidOperationException("تخصیص به عملیات مالی شخص دیگری مجاز نیست.");
            if (transaction.Direction != requiredDirection)
                throw new InvalidOperationException("جهت عملیات مالی با نوع صورتحساب همخوانی ندارد.");
            if (await IsVoidedTransactionAsync(transaction.Id, cancellationToken))
                throw new InvalidOperationException("عملیات ابطال‌شده قابل تخصیص نیست.");

            if (transaction.Method == FinancialTransactionMethod.Check)
            {
                var check = await _db.CheckInstruments.AsNoTracking().SingleOrDefaultAsync(
                    x => x.FinancialTransactionId == transaction.Id, cancellationToken);
                if (check?.Status != CheckStatus.Cleared)
                    throw new InvalidOperationException("فقط عملیات ناشی از چک وصول‌شده قابلیت تخصیص دارد.");
            }

            var reversedCheck = await _db.CheckInstruments.AnyAsync(x =>
                x.FinancialTransactionId == transaction.Id &&
                (x.Status == CheckStatus.Bounced || x.Status == CheckStatus.Cancelled), cancellationToken);
            if (reversedCheck)
                throw new InvalidOperationException("عملیات مرتبط با چک برگشتی یا باطل‌شده قابل تخصیص نیست.");

            var alreadyAllocated = transaction.Allocations
                .Where(x => !x.IsFinanciallyReversed && x.SystemStatus != AllocationSystemStatus.Rejected)
                .Sum(x => x.AmountRial);
            if (item.AmountRial > transaction.AmountRial - alreadyAllocated)
                throw new InvalidOperationException("مبلغ تخصیص از ظرفیت آزاد عملیات مالی بیشتر است.");
        }

        foreach (var item in requestedTransactions)
        {
            var transaction = transactions[item.FinancialTransactionId];
            var allocation = new PaymentAllocation
            {
                FinancialTransactionId = transaction.Id,
                InvoiceId = invoice.Id,
                AmountRial = item.AmountRial,
                SystemStatus = AllocationSystemStatus.Pending,
                StatusChangedAtUtc = DateTimeOffset.UtcNow
            };
            _db.PaymentAllocations.Add(allocation);
            _db.PaymentAllocationStatusHistory.Add(new PaymentAllocationStatusHistory
            {
                PaymentAllocation = allocation,
                PreviousStatus = null,
                NewStatus = AllocationSystemStatus.Pending,
                Notes = "ایجاد تخصیص گروهی از مسیر صورتحساب؛ وضعیت اولیه در انتظار واکنش",
                ChangedAtUtc = allocation.StatusChangedAtUtc
            });
            _db.FinancialTransactionEvents.Add(new FinancialTransactionEvent
            {
                FinancialTransactionId = transaction.Id,
                EventType = FinancialEventType.AllocationCreated,
                AmountRial = item.AmountRial,
                EffectiveDate = transaction.TransactionDate,
                Notes = $"{invoice.TaxInvoiceNumber} | تخصیص گروهی از مسیر صورتحساب | در انتظار واکنش"
            });
        }

        await _db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
    }

    public async Task UpdateAllocationAsync(
        Guid allocationId, UpdateAllocationInput input, CancellationToken cancellationToken = default)
    {
        AccessControlContext.Demand(CompanyPermission.ManageAllocations);

        if (input.AmountRial <= 0)
            throw new InvalidOperationException("مبلغ تخصیص باید بیشتر از صفر باشد.");

        await MoadianDatabase.InitializeAsync(_db, cancellationToken);
        await using var tx = await _db.Database.BeginTransactionAsync(cancellationToken);
        var allocation = await _db.PaymentAllocations
            .Include(x => x.Invoice)
            .Include(x => x.FinancialTransaction)
            .SingleOrDefaultAsync(x => x.Id == allocationId, cancellationToken)
            ?? throw new InvalidOperationException("تخصیص موردنظر پیدا نشد.");

        if (allocation.IsFinanciallyReversed)
            throw new InvalidOperationException("تخصیص معکوس‌شده قابل ویرایش نیست؛ سابقه آن فقط برای مشاهده نگهداری می‌شود.");
        if (await IsVoidedTransactionAsync(allocation.FinancialTransactionId, cancellationToken))
            throw new InvalidOperationException("عملیات ابطال‌شده قابل تغییر تخصیص نیست.");
        if (input.AmountRial == allocation.AmountRial)
            throw new InvalidOperationException("مبلغ جدید با مبلغ فعلی تفاوتی ندارد.");
        if (allocation.FinancialTransaction.Method == FinancialTransactionMethod.Check &&
            await _db.CheckInstruments.AnyAsync(x => x.FinancialTransactionId == allocation.FinancialTransactionId &&
                x.Status != CheckStatus.Cleared, cancellationToken))
            throw new InvalidOperationException("تخصیص مرتبط با چک غیرقابل‌وصول قابل ویرایش نیست.");

        var otherAllocated = await _db.PaymentAllocations
            .Where(x => x.FinancialTransactionId == allocation.FinancialTransactionId &&
                x.Id != allocation.Id && !x.IsFinanciallyReversed &&
                x.SystemStatus != AllocationSystemStatus.Rejected)
            .SumAsync(x => (long?)x.AmountRial, cancellationToken) ?? 0;
        if (allocation.SystemStatus != AllocationSystemStatus.Rejected &&
            input.AmountRial > allocation.FinancialTransaction.AmountRial - otherAllocated)
            throw new InvalidOperationException("مبلغ تخصیص از مبلغ تخصیص‌نیافته عملیات بیشتر می‌شود.");

        var delta = input.AmountRial - allocation.AmountRial;
        var pendingReserved = await _db.PaymentAllocations
            .Where(x => x.InvoiceId == allocation.InvoiceId && x.Id != allocation.Id &&
                !x.IsFinanciallyReversed && (x.SystemStatus == AllocationSystemStatus.Pending || x.SystemStatus == AllocationSystemStatus.NoResponse))
            .SumAsync(x => (long?)x.AmountRial, cancellationToken) ?? 0;

        if (allocation.SystemStatus == AllocationSystemStatus.Confirmed)
        {
            if (delta > 0)
            {
                if (!allocation.Invoice.IsEligibleForDefinitiveBalance || allocation.Invoice.IsRejected ||
                    allocation.Invoice.IsVoided || allocation.Invoice.IsAwaitingResponse)
                    throw new InvalidOperationException("صورتحساب دیگر واجد شرایط اصلاح مبلغ تخصیص تأییدشده نیست.");
                if (delta > allocation.Invoice.InternalBalanceRial - pendingReserved)
                    throw new InvalidOperationException("مانده قابل تخصیص صورتحساب برای افزایش مبلغ کافی نیست.");
                allocation.Invoice.InternalBalanceRial -= delta;
            }
            else if (delta < 0)
            {
                allocation.Invoice.InternalBalanceRial += -delta;
            }
        }
        else if (allocation.SystemStatus is AllocationSystemStatus.Pending or AllocationSystemStatus.NoResponse)
        {
            if (delta > 0 && (!allocation.Invoice.IsEligibleForDefinitiveBalance || allocation.Invoice.IsRejected ||
                allocation.Invoice.IsVoided || allocation.Invoice.IsAwaitingResponse))
                throw new InvalidOperationException("صورتحساب دیگر واجد شرایط افزایش مبلغ تخصیص در انتظار واکنش نیست.");
            if (input.AmountRial > allocation.Invoice.InternalBalanceRial - pendingReserved)
                throw new InvalidOperationException("مانده قابل تخصیص صورتحساب برای افزایش رزرو تخصیص در انتظار واکنش کافی نیست.");
        }

        var oldAmount = allocation.AmountRial;
        allocation.AmountRial = input.AmountRial;
        _db.FinancialTransactionEvents.Add(new FinancialTransactionEvent
        {
            FinancialTransactionId = allocation.FinancialTransactionId,
            EventType = FinancialEventType.Updated,
            AmountRial = input.AmountRial,
            EffectiveDate = allocation.FinancialTransaction.TransactionDate,
            Notes = $"ویرایش مبلغ تخصیص صورتحساب {allocation.Invoice.TaxInvoiceNumber} | مبلغ قبلی: {oldAmount:N0} ریال | مبلغ جدید: {input.AmountRial:N0} ریال" +
                (string.IsNullOrWhiteSpace(input.Notes) ? "" : $" | {input.Notes.Trim()}")
        });

        await _db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
    }

    public async Task DeleteAllocationAsync(
        Guid allocationId,
        string? reason = null,
        CancellationToken cancellationToken = default)
    {
        AccessControlContext.Demand(CompanyPermission.ManageAllocations);

        await MoadianDatabase.InitializeAsync(_db, cancellationToken);
        await using var tx = await _db.Database.BeginTransactionAsync(cancellationToken);
        var allocation = await _db.PaymentAllocations
            .Include(x => x.Invoice)
            .Include(x => x.FinancialTransaction)
            .SingleOrDefaultAsync(x => x.Id == allocationId, cancellationToken)
            ?? throw new InvalidOperationException("تخصیص موردنظر پیدا نشد.");

        if (await IsVoidedTransactionAsync(allocation.FinancialTransactionId, cancellationToken))
            throw new InvalidOperationException("تخصیص مربوط به عملیات حذف‌شده یا باطل‌شده قابل تغییر نیست.");

        // Only a confirmed allocation that has not already been reversed changes the invoice balance.
        if (!allocation.IsFinanciallyReversed && allocation.SystemStatus == AllocationSystemStatus.Confirmed)
            allocation.Invoice.InternalBalanceRial += allocation.AmountRial;

        var statusHistory = await _db.PaymentAllocationStatusHistory
            .Where(x => x.PaymentAllocationId == allocation.Id)
            .ToListAsync(cancellationToken);
        _db.PaymentAllocationStatusHistory.RemoveRange(statusHistory);

        _db.FinancialTransactionEvents.Add(new FinancialTransactionEvent
        {
            FinancialTransactionId = allocation.FinancialTransactionId,
            EventType = FinancialEventType.Updated,
            AmountRial = allocation.AmountRial,
            EffectiveDate = allocation.FinancialTransaction.TransactionDate,
            Notes = $"حذف تخصیص صورتحساب {allocation.Invoice.TaxInvoiceNumber} | وضعیت: {allocation.SystemStatus} | اثر مالی قبلاً معکوس شده: {(allocation.IsFinanciallyReversed ? "بله" : "خیر")} | علت: {Clean(reason) ?? "درخواست کاربر"}"
        });
        _db.PaymentAllocations.Remove(allocation);
        // The service has already enforced ManageAllocations and handled the balance
        // effect explicitly; the audit event must not require EditFinancialOperations.
        using (AccessControlContext.Suspend())
            await _db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
    }

    public async Task ChangeAllocationStatusAsync(
        Guid allocationId,
        AllocationSystemStatus newStatus,
        string? notes = null,
        CancellationToken cancellationToken = default)
    {
        AccessControlContext.Demand(CompanyPermission.ManageAllocations);

        if (!Enum.IsDefined(newStatus))
            throw new InvalidOperationException("وضعیت واکنش سامانه معتبر نیست.");

        await MoadianDatabase.InitializeAsync(_db, cancellationToken);
        await using var tx = await _db.Database.BeginTransactionAsync(cancellationToken);
        var allocation = await _db.PaymentAllocations
            .Include(x => x.Invoice)
            .Include(x => x.FinancialTransaction)
            .SingleOrDefaultAsync(x => x.Id == allocationId, cancellationToken)
            ?? throw new InvalidOperationException("تخصیص موردنظر پیدا نشد.");

        if (allocation.SystemStatus == newStatus)
            throw new InvalidOperationException("تخصیص از قبل در همین وضعیت قرار دارد.");
        if (await IsVoidedTransactionAsync(allocation.FinancialTransactionId, cancellationToken))
            throw new InvalidOperationException("وضعیت تخصیص عملیات ابطال‌شده قابل تغییر نیست.");

        var oldStatus = allocation.SystemStatus;
        if (!allocation.IsFinanciallyReversed && newStatus != AllocationSystemStatus.Rejected)
        {
            var otherReserved = await _db.PaymentAllocations
                .Where(x => x.FinancialTransactionId == allocation.FinancialTransactionId &&
                    x.Id != allocation.Id && !x.IsFinanciallyReversed &&
                    x.SystemStatus != AllocationSystemStatus.Rejected)
                .SumAsync(x => (long?)x.AmountRial, cancellationToken) ?? 0;
            if (allocation.AmountRial > allocation.FinancialTransaction.AmountRial - otherReserved)
                throw new InvalidOperationException("با توجه به تخصیص‌های فعال دیگر، ظرفیت آزاد عملیات برای فعال‌کردن این تخصیص کافی نیست.");
        }

        if (!allocation.IsFinanciallyReversed)
        {
            if (oldStatus != AllocationSystemStatus.Confirmed && newStatus == AllocationSystemStatus.Confirmed)
            {
                if (!allocation.Invoice.IsEligibleForDefinitiveBalance || allocation.Invoice.IsRejected ||
                    allocation.Invoice.IsVoided || allocation.Invoice.IsAwaitingResponse)
                    throw new InvalidOperationException("صورتحساب دیگر واجد شرایط تأیید تخصیص نیست.");
                var pendingReserved = await _db.PaymentAllocations
                    .Where(x => x.InvoiceId == allocation.InvoiceId && x.Id != allocation.Id &&
                        !x.IsFinanciallyReversed && (x.SystemStatus == AllocationSystemStatus.Pending || x.SystemStatus == AllocationSystemStatus.NoResponse))
                    .SumAsync(x => (long?)x.AmountRial, cancellationToken) ?? 0;
                if (allocation.AmountRial > allocation.Invoice.InternalBalanceRial - pendingReserved)
                    throw new InvalidOperationException("مانده قابل تخصیص صورتحساب پس از درنظرگرفتن تخصیص‌های در انتظار واکنش برای تأیید این مورد کافی نیست.");
                allocation.Invoice.InternalBalanceRial -= allocation.AmountRial;
            }
            else if (oldStatus != AllocationSystemStatus.Confirmed &&
                newStatus is AllocationSystemStatus.Pending or AllocationSystemStatus.NoResponse)
            {
                var pendingReserved = await _db.PaymentAllocations
                    .Where(x => x.InvoiceId == allocation.InvoiceId && x.Id != allocation.Id &&
                        !x.IsFinanciallyReversed && (x.SystemStatus == AllocationSystemStatus.Pending || x.SystemStatus == AllocationSystemStatus.NoResponse))
                    .SumAsync(x => (long?)x.AmountRial, cancellationToken) ?? 0;
                if (allocation.AmountRial > allocation.Invoice.InternalBalanceRial - pendingReserved)
                    throw new InvalidOperationException("مانده قابل تخصیص صورتحساب برای بازگرداندن این تخصیص به وضعیت در انتظار واکنش کافی نیست.");
            }
            else if (oldStatus == AllocationSystemStatus.Confirmed && newStatus != AllocationSystemStatus.Confirmed)
            {
                allocation.Invoice.InternalBalanceRial += allocation.AmountRial;
            }
        }

        allocation.SystemStatus = newStatus;
        allocation.StatusChangedAtUtc = DateTimeOffset.UtcNow;
        _db.PaymentAllocationStatusHistory.Add(new PaymentAllocationStatusHistory
        {
            PaymentAllocationId = allocation.Id,
            PreviousStatus = oldStatus,
            NewStatus = newStatus,
            Notes = Clean(notes),
            ChangedAtUtc = allocation.StatusChangedAtUtc
        });
        _db.FinancialTransactionEvents.Add(new FinancialTransactionEvent
        {
            FinancialTransactionId = allocation.FinancialTransactionId,
            EventType = FinancialEventType.AllocationStatusChanged,
            AmountRial = allocation.AmountRial,
            EffectiveDate = allocation.FinancialTransaction.TransactionDate,
            Notes = $"تغییر وضعیت تخصیص {allocation.Invoice.TaxInvoiceNumber}: {oldStatus} ← {newStatus}" +
                (string.IsNullOrWhiteSpace(notes) ? "" : $" | {notes.Trim()}")
        });

        await _db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
    }

    public async Task<FinancialTransaction> CreateAsync(
        CreateFinancialTransactionInput input,
        CancellationToken cancellationToken = default)
    {
        AccessControlContext.Demand(input.Direction == FinancialTransactionDirection.Payment ? CompanyPermission.CreatePayment : CompanyPermission.CreateReceipt);
        if (input.Allocations.Any(x => x.AmountRial > 0)) AccessControlContext.Demand(CompanyPermission.ManageAllocations);

        if (!Enum.IsDefined(input.Direction) || !Enum.IsDefined(input.Method))
            throw new InvalidOperationException("نوع عملیات یا روش پرداخت معتبر نیست.");
        if (input.AmountRial <= 0)
            throw new InvalidOperationException("مبلغ پرداخت یا دریافت باید بیشتر از صفر باشد.");
        if (input.Method == FinancialTransactionMethod.Check)
            throw new InvalidOperationException("چک تا زمان نقدشدن، پرداخت یا دریافت محسوب نمی‌شود؛ ابتدا باید در دفتر چک ثبت و نقدشدن آن تأیید شود.");
        if (input.Direction == FinancialTransactionDirection.Receipt &&
            input.Method == FinancialTransactionMethod.LetterOfCredit)
            throw new InvalidOperationException("اعتبار اسنادی فقط برای پرداخت مجاز است و در دریافت قابل انتخاب نیست.");

        var requestedAllocations = input.Allocations.ToList();
        if (requestedAllocations.Any(x => x.AmountRial < 0))
            throw new InvalidOperationException("مبلغ تخصیص نمی‌تواند منفی باشد.");
        var allocations = requestedAllocations.Where(x => x.AmountRial > 0).ToList();
        if (allocations.Select(x => x.InvoiceId).Distinct().Count() != allocations.Count)
            throw new InvalidOperationException("هر صورتحساب در یک پرداخت فقط یک بار باید در فهرست تخصیص بیاید.");
        if (allocations.Sum(x => x.AmountRial) > input.AmountRial)
            throw new InvalidOperationException("مجموع تخصیص‌ها نمی‌تواند از مبلغ کل پرداخت یا دریافت بیشتر باشد.");

        await MoadianDatabase.InitializeAsync(_db, cancellationToken);
        await using var dbTransaction = await _db.Database.BeginTransactionAsync(cancellationToken);

        var personExists = await _db.Persons.AnyAsync(x => x.Id == input.PersonId, cancellationToken);
        if (!personExists)
            throw new InvalidOperationException("شخص انتخاب‌شده در پرونده اشخاص پیدا نشد.");

        var invoiceIds = allocations.Select(x => x.InvoiceId).ToList();
        var invoices = await _db.Invoices
            .Where(x => invoiceIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, cancellationToken);
        if (invoices.Count != invoiceIds.Count)
            throw new InvalidOperationException("یک یا چند صورتحساب انتخاب‌شده دیگر در پایگاه داده وجود ندارد.");

        var requiredDirection = input.Direction == FinancialTransactionDirection.Payment
            ? InvoiceDirection.Purchase
            : InvoiceDirection.Sales;

        foreach (var allocation in allocations)
        {
            var invoice = invoices[allocation.InvoiceId];
            if (invoice.PersonId != input.PersonId)
                throw new InvalidOperationException("تخصیص به صورتحساب شخص دیگری مجاز نیست.");
            if (invoice.Direction != requiredDirection)
                throw new InvalidOperationException("نوع صورتحساب با مسیر پرداخت یا دریافت همخوانی ندارد.");
            if (!invoice.IsEligibleForDefinitiveBalance || invoice.IsRejected ||
                invoice.IsVoided || invoice.IsAwaitingResponse || invoice.SystemSettlementBalanceRial <= 0)
                throw new InvalidOperationException("فقط صورتحساب نسیه تأییدشده و دارای مانده قابل تخصیص است.");
            var pendingReserved = await _db.PaymentAllocations
                .Where(a => a.InvoiceId == invoice.Id && !a.IsFinanciallyReversed &&
                    (a.SystemStatus == AllocationSystemStatus.Pending || a.SystemStatus == AllocationSystemStatus.NoResponse))
                .SumAsync(a => (long?)a.AmountRial, cancellationToken) ?? 0;
            if (allocation.AmountRial > invoice.InternalBalanceRial - pendingReserved)
                throw new InvalidOperationException($"مبلغ تخصیص به صورتحساب {invoice.TaxInvoiceNumber} از مانده قابل تخصیص پس از کسر موارد در انتظار واکنش بیشتر است.");
        }

        var transaction = new FinancialTransaction
        {
            PersonId = input.PersonId,
            Direction = input.Direction,
            Method = input.Method,
            AmountRial = input.AmountRial,
            TransactionDate = input.TransactionDate,
            Description = string.IsNullOrWhiteSpace(input.Description) ? null : input.Description.Trim()
        };
        _db.FinancialTransactions.Add(transaction);
        _db.FinancialTransactionEvents.Add(new FinancialTransactionEvent
        {
            FinancialTransaction = transaction,
            EventType = FinancialEventType.Created,
            AmountRial = input.AmountRial,
            EffectiveDate = input.TransactionDate,
            Notes = transaction.Description
        });
        await _db.SaveChangesAsync(cancellationToken);

        foreach (var allocation in allocations)
        {
            var invoice = invoices[allocation.InvoiceId];
            var paymentAllocation = new PaymentAllocation
            {
                FinancialTransactionId = transaction.Id,
                InvoiceId = invoice.Id,
                AmountRial = allocation.AmountRial,
                SystemStatus = AllocationSystemStatus.Pending
            };
            _db.PaymentAllocations.Add(paymentAllocation);
            _db.PaymentAllocationStatusHistory.Add(new PaymentAllocationStatusHistory
            {
                PaymentAllocation = paymentAllocation,
                PreviousStatus = null,
                NewStatus = AllocationSystemStatus.Pending,
                Notes = "ایجاد تخصیص؛ وضعیت اولیه در انتظار واکنش"
            });
            _db.FinancialTransactionEvents.Add(new FinancialTransactionEvent
            {
                FinancialTransactionId = transaction.Id,
                EventType = FinancialEventType.AllocationCreated,
                AmountRial = allocation.AmountRial,
                EffectiveDate = input.TransactionDate,
                Notes = $"{invoice.TaxInvoiceNumber} | در انتظار واکنش"
            });
        }
        await _db.SaveChangesAsync(cancellationToken);
        await dbTransaction.CommitAsync(cancellationToken);
        return transaction;
    }
    private static string NormalizeCheckNumber(string value)
    {
        var normalized = value.Trim().ToUpperInvariant();
        return normalized
            .Replace("۰", "0").Replace("۱", "1").Replace("۲", "2").Replace("۳", "3")
            .Replace("۴", "4").Replace("۵", "5").Replace("۶", "6").Replace("۷", "7")
            .Replace("۸", "8").Replace("۹", "9")
            .Replace("٠", "0").Replace("١", "1").Replace("٢", "2").Replace("٣", "3")
            .Replace("٤", "4").Replace("٥", "5").Replace("٦", "6").Replace("٧", "7")
            .Replace("٨", "8").Replace("٩", "9");
    }

}
