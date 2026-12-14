using System.Text.Json;
using System.Security.Cryptography;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using MoadianDesk.Core.Entities;
using MoadianDesk.Core.Formatting;
using MoadianDesk.Data;

namespace MoadianDesk.Services.Import;

public sealed class ExcelImportService(MoadianDbContext db)
{
    private readonly MoadianDbContext _db = db;

    public Task<ImportPreviewResult> PreviewAsync(
        string filePath,
        ImportDirection direction,
        CancellationToken cancellationToken = default)
    {
        AccessControlContext.Demand(CompanyPermission.ImportExcel);
        return PreviewInternalAsync(filePath, direction, null, null, cancellationToken);
    }

    public Task<ImportPreviewResult> PreviewAsync(
        string filePath,
        ImportDirection direction,
        int jalaliYear,
        int fiscalQuarter,
        CancellationToken cancellationToken = default)
    {
        AccessControlContext.Demand(CompanyPermission.ImportExcel);
        if (jalaliYear < 1300 || jalaliYear > 1600)
            throw new ArgumentOutOfRangeException(nameof(jalaliYear));
        if (fiscalQuarter is < 1 or > 4)
            throw new ArgumentOutOfRangeException(nameof(fiscalQuarter));
        return PreviewInternalAsync(filePath, direction, jalaliYear, fiscalQuarter, cancellationToken);
    }

    private async Task<ImportPreviewResult> PreviewInternalAsync(
        string filePath,
        ImportDirection direction,
        int? selectedJalaliYear,
        int? selectedFiscalQuarter,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(filePath)) throw new FileNotFoundException("فایل انتخاب‌شده پیدا نشد.", filePath);
        await MoadianDatabase.InitializeAsync(_db, cancellationToken);

        using var workbook = new XLWorkbook(filePath);
        var worksheet = workbook.Worksheets.FirstOrDefault(
            sheet => string.Equals(sheet.Name, "invoice", StringComparison.OrdinalIgnoreCase))
            ?? workbook.Worksheets.FirstOrDefault()
            ?? throw new InvalidDataException("فایل اکسل هیچ کاربرگی ندارد.");

        var firstRow = worksheet.FirstRowUsed()?.RowNumber() ?? 1;
        var lastRow = worksheet.LastRowUsed()?.RowNumber() ?? firstRow;
        var headers = worksheet.Row(firstRow).CellsUsed()
            .ToDictionary(cell => cell.Address.ColumnNumber, cell => cell.GetFormattedString().Trim());
        if (headers.Count == 0) throw new InvalidDataException("ردیف عنوان ستون‌ها خالی است.");

        var result = new ImportPreviewResult
        {
            Direction = direction,
            SourceFileName = Path.GetFileName(filePath)
        };
        await using (var fileStream = File.OpenRead(filePath))
            result.FileSha256 = Convert.ToHexString(await SHA256.HashDataAsync(fileStream, cancellationToken));

        if (selectedJalaliYear.HasValue) result.JalaliYear = selectedJalaliYear.Value;
        if (selectedFiscalQuarter.HasValue) result.FiscalQuarter = selectedFiscalQuarter.Value;

        var detectedDirection = DetectFileDirection(headers);
        if (detectedDirection is null)
        {
            result.RequiresDecision = true;
            result.Warnings.Add("نوع فایل از روی ساختار ستون نقش مؤدی و مشخصات طرف معامله به‌صورت قطعی قابل تشخیص نیست؛ فایل رد شد و هیچ اطلاعاتی ثبت یا به‌روزرسانی نمی‌شود.");
            return result;
        }
        if (detectedDirection.Value != direction)
        {
            result.RequiresDecision = true;
            var detectedLabel = detectedDirection.Value == ImportDirection.Purchase ? "خرید" : "فروش";
            var requestedLabel = direction == ImportDirection.Purchase ? "خرید" : "فروش";
            result.Warnings.Add($"این فایل ساختار {detectedLabel} دارد، اما صفحه ورود {requestedLabel} انتخاب شده است؛ فایل رد شد و هیچ اطلاعاتی ثبت یا به‌روزرسانی نمی‌شود.");
            return result;
        }

        var columns = ResolveColumns(headers, direction);
        AddMissingColumnWarnings(columns, result);
        if (columns.TaxNumber is null || columns.SettlementMethod is null ||
            columns.PersonName is null || columns.TotalAmount is null || columns.BaseAmount is null ||
            columns.VatAmount is null || columns.SystemBalance is null || columns.SystemStatus is null)
        {
            result.Warnings.Add("ستون‌های ضروری شناسایی نشدند؛ ورود این فایل تا اصلاح نگاشت ستون‌ها ممکن نیست.");
            return result;
        }

        // Restrict database lookups to identifiers and invoice numbers present in
        // this workbook. Loading every historical invoice/person identifier made
        // preview time grow with the entire company database, even for small files.
        var candidateTaxNumbers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var candidateIdentifierValues = new HashSet<string>(StringComparer.Ordinal);
        for (var candidateRowNumber = firstRow + 1; candidateRowNumber <= lastRow; candidateRowNumber++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var candidateRow = worksheet.Row(candidateRowNumber);
            if (candidateRow.IsEmpty()) continue;

            var candidateTaxNumber = ExcelValueNormalizer.NormalizeIdentifier(Read(candidateRow, columns.TaxNumber));
            if (!string.IsNullOrWhiteSpace(candidateTaxNumber))
                candidateTaxNumbers.Add(candidateTaxNumber);

            foreach (var identifier in ReadIdentifiers(candidateRow, columns.IdentifierColumns))
                if (!string.IsNullOrWhiteSpace(identifier.NormalizedValue))
                    candidateIdentifierValues.Add(identifier.NormalizedValue);
        }

        var existingInvoices = new Dictionary<string, Invoice>(StringComparer.OrdinalIgnoreCase);
        foreach (var taxNumberBatch in candidateTaxNumbers.Chunk(400))
        {
            var matchingInvoices = await _db.Invoices.AsNoTracking()
                .Where(x => x.Direction == ToInvoiceDirection(direction) &&
                            taxNumberBatch.Contains(x.TaxInvoiceNumber))
                .ToListAsync(cancellationToken);
            foreach (var invoice in matchingInvoices)
                existingInvoices.TryAdd(invoice.TaxInvoiceNumber, invoice);
        }

        var existingIdentifiers = new List<PersonIdentifier>();
        foreach (var identifierBatch in candidateIdentifierValues.Chunk(400))
        {
            var matchingIdentifiers = await _db.PersonIdentifiers.AsNoTracking()
                .Include(x => x.Person)
                .Where(x => identifierBatch.Contains(x.NormalizedValue))
                .ToListAsync(cancellationToken);
            existingIdentifiers.AddRange(matchingIdentifiers);
        }

        var identifierLookup = existingIdentifiers
            .GroupBy(x => (x.Type, x.NormalizedValue))
            .ToDictionary(g => g.Key, g => g.First());

        var seenTaxNumbers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenPersons = new Dictionary<(PersonIdentifierType Type, string Value), string>();
        var countedExistingPeople = new HashSet<Guid>();
        var countedUpdatedPeople = new HashSet<Guid>();

        for (var rowNumber = firstRow + 1; rowNumber <= lastRow; rowNumber++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var row = worksheet.Row(rowNumber);
            if (row.IsEmpty()) continue;
            result.TotalRowsReviewed++;

            var raw = headers.ToDictionary(
                pair => $"{pair.Key}:{pair.Value}",
                pair => (string?)row.Cell(pair.Key).GetFormattedString().Trim());

            var taxNumber = ExcelValueNormalizer.NormalizeIdentifier(Read(row, columns.TaxNumber));
            var personName = Read(row, columns.PersonName);
            var status = Read(row, columns.SystemStatus);
            var identifiers = ReadIdentifiers(row, columns.IdentifierColumns);
            var issueDateText = Read(row, columns.IssueDate);
            var issueDate = ExcelValueNormalizer.ParseDate(issueDateText);

            if (issueDate is not DateOnly parsedIssueDate)
            {
                result.InvalidRows++;
                result.RequiresDecision = true;
                var invalidDateRow = new InvoiceImportPreviewRow
                {
                    ExcelRowNumber = rowNumber,
                    TaxInvoiceNumber = taxNumber,
                    PersonName = personName,
                    PersonIdentifier = identifiers.FirstOrDefault()?.Value ?? string.Empty,
                    SettlementMethod = Read(row, columns.SettlementMethod),
                    SystemStatus = status,
                    IssueDate = null,
                    Outcome = ImportRowOutcome.Invalid,
                    Message = $"تاریخ صدور «{issueDateText}» معتبر یا قابل تشخیص نیست؛ این ردیف حتی اگر نقدی باشد باعث رد کامل فایل می‌شود.",
                    Identifiers = identifiers,
                    RawValues = raw
                };
                result.Rows.Add(invalidDateRow);
                result.Warnings.Add($"ردیف {rowNumber}، صورتحساب {taxNumber}: تاریخ صدور «{issueDateText}» نامعتبر است؛ کل فایل برای جلوگیری از ثبت ناقص رد شد.");
                continue;
            }

            var issuePeriod = JalaliFiscalCalendar.GetPeriod(parsedIssueDate);
            if (result.JalaliYear == 0) result.JalaliYear = issuePeriod.Year;
            if (result.FiscalQuarter == 0) result.FiscalQuarter = issuePeriod.Quarter;
            if (issuePeriod.Year != result.JalaliYear || issuePeriod.Quarter != result.FiscalQuarter)
            {
                result.InvalidRows++;
                result.RequiresDecision = true;
                var periodMismatchRow = new InvoiceImportPreviewRow
                {
                    ExcelRowNumber = rowNumber,
                    TaxInvoiceNumber = taxNumber,
                    PersonName = personName,
                    PersonIdentifier = identifiers.FirstOrDefault()?.Value ?? string.Empty,
                    SettlementMethod = Read(row, columns.SettlementMethod),
                    SystemStatus = status,
                    IssueDate = parsedIssueDate,
                    FiscalYearJalaliYear = issuePeriod.Year,
                    FiscalQuarter = issuePeriod.Quarter,
                    Outcome = ImportRowOutcome.Invalid,
                    Message = $"تاریخ صدور {issueDateText} متعلق به سال {issuePeriod.Year}، فصل {issuePeriod.Quarter} است؛ دوره انتخابی سال {result.JalaliYear}، فصل {result.FiscalQuarter} است. کل فایل رد می‌شود.",
                    Identifiers = identifiers,
                    RawValues = raw
                };
                result.Rows.Add(periodMismatchRow);
                result.Warnings.Add($"ردیف {rowNumber}، صورتحساب {taxNumber}، تاریخ {issueDateText}: متعلق به سال {issuePeriod.Year} فصل {issuePeriod.Quarter} است، نه سال {result.JalaliYear} فصل {result.FiscalQuarter} انتخاب‌شده؛ هیچ ردیفی ثبت یا به‌روزرسانی نمی‌شود.");
                continue;
            }

            var settlement = Read(row, columns.SettlementMethod);
            if (string.IsNullOrWhiteSpace(settlement))
            {
                result.RowsWithoutSettlementMethod++;
                var missingMethodTaxNumber = ExcelValueNormalizer.NormalizeIdentifier(Read(row, columns.TaxNumber));
                var previouslyCredit = existingInvoices.ContainsKey(missingMethodTaxNumber);
                if (previouslyCredit)
                {
                    result.RequiresDecision = true;
                    result.Warnings.Add($"ردیف {rowNumber}: روش تسویه صورتحسابی که قبلاً نسیه بوده خالی است؛ تعیین تکلیف لازم است.");
                }
                result.Rows.Add(new InvoiceImportPreviewRow
                {
                    ExcelRowNumber = rowNumber,
                    Outcome = ImportRowOutcome.Ignored,
                    Message = previouslyCredit
                        ? "این صورتحساب قبلاً نسیه بوده و اکنون روش تسویه خالی است؛ تا تعیین تکلیف هیچ تغییری اعمال نمی‌شود."
                        : "روش تسویه خالی است؛ ردیف وارد بانک عملیاتی نمی‌شود.",
                    SettlementMethod = string.Empty,
                    RequiresDecision = previouslyCredit,
                    TaxInvoiceNumber = missingMethodTaxNumber,
                    RawValues = raw
                });
                continue;
            }

            if (!ExcelValueNormalizer.NormalizeHeader(settlement).Contains("نسیه", StringComparison.Ordinal))
            {
                result.CashRowsIgnored++;
                var cashTaxNumber = ExcelValueNormalizer.NormalizeIdentifier(Read(row, columns.TaxNumber));
                var previouslyCredit = existingInvoices.ContainsKey(cashTaxNumber);
                if (previouslyCredit)
                {
                    result.RequiresDecision = true;
                    result.Warnings.Add($"ردیف {rowNumber}: روش تسویه صورتحساب قبلی از نسیه به غیرنسیه تغییر کرده است؛ تعیین تکلیف لازم است.");
                }
                result.Rows.Add(new InvoiceImportPreviewRow
                {
                    ExcelRowNumber = rowNumber,
                    Outcome = ImportRowOutcome.Ignored,
                    Message = previouslyCredit
                        ? "تغییر روش تسویه از نسیه به غیرنسیه شناسایی شد؛ تا تصمیم کاربر رکورد قبلی حفظ و بدون تغییر می‌ماند."
                        : "صورتحساب غیرنسیه است و در بانک عملیاتی ذخیره نمی‌شود.",
                    SettlementMethod = settlement,
                    TaxInvoiceNumber = cashTaxNumber,
                    RequiresDecision = previouslyCredit,
                    RawValues = raw
                });
                continue;
            }

            // In sales exports, a credit-labelled invoice with no buyer identity/name
            // and the system status "عدم نیاز به واکنش" is treated as an individual
            // consumer sale (cash-equivalent) and is not operationally imported.
            if (direction == ImportDirection.Sales &&
                !string.IsNullOrWhiteSpace(taxNumber) &&
                string.IsNullOrWhiteSpace(personName) &&
                identifiers.Count == 0 &&
                ContainsAny(status, "عدم نیاز به واکنش", "عدم‌نیاز به واکنش"))
            {
                result.CashRowsIgnored++;
                var previouslyImported = existingInvoices.ContainsKey(taxNumber);
                if (previouslyImported)
                {
                    result.RequiresDecision = true;
                    result.Warnings.Add($"ردیف {rowNumber}: صورتحسابی که اکنون طبق قاعده فروش به شخص حقیقی نقدی تلقی می‌شود، قبلاً در برنامه ثبت شده است؛ پیش از ثبت نهایی باید سابقه آن بررسی شود.");
                }

                result.Rows.Add(new InvoiceImportPreviewRow
                {
                    ExcelRowNumber = rowNumber,
                    Outcome = ImportRowOutcome.Ignored,
                    Message = previouslyImported
                        ? "طبق قاعده فروش به شخص حقیقی، این ردیف نقدی محسوب می‌شود؛ سابقه قبلی تا تعیین تکلیف حفظ می‌شود."
                        : "فروش به شخص حقیقی با وضعیت عدم نیاز به واکنش، نقدی محسوب می‌شود و وارد بانک عملیاتی نمی‌شود.",
                    TaxInvoiceNumber = taxNumber,
                    SettlementMethod = settlement,
                    SystemStatus = status,
                    RequiresDecision = previouslyImported,
                    RawValues = raw
                });
                continue;
            }

            var rejectedStatus = ContainsAny(status, "رد شده", "ردشده", "مردود");
            var voidedStatus = ContainsAny(status, "باطل شده", "باطل‌شده", "ابطال شده", "ابطالی");
            var hasExistingInvoiceForExclusion = existingInvoices.TryGetValue(taxNumber, out var existingForExclusion);
            if (rejectedStatus || voidedStatus)
            {
                result.RejectedRowsIgnored++;
                result.Rows.Add(new InvoiceImportPreviewRow
                {
                    ExcelRowNumber = rowNumber,
                    TaxInvoiceNumber = taxNumber,
                    SettlementMethod = settlement,
                    SystemStatus = status,
                    Outcome = ImportRowOutcome.Ignored,
                    Message = rejectedStatus
                        ? "وضعیت صورتحساب در سامانه ردشده است؛ وارد عملیات برنامه نمی‌شود."
                        : "صورتحساب در سامانه باطل شده است؛ وارد عملیات برنامه نمی‌شود.",
                    ExistingInvoiceId = hasExistingInvoiceForExclusion ? existingForExclusion!.Id.ToString() : null,
                    IsRejected = rejectedStatus,
                    IsVoided = voidedStatus,
                    IsEligibleForDefinitiveBalance = false,
                    RawValues = raw
                });
                continue;
            }

            var totalText = Read(row, columns.TotalAmount);
            var baseText = Read(row, columns.BaseAmount);
            var vatText = Read(row, columns.VatAmount);
            var balanceText = Read(row, columns.SystemBalance);
            var totalIsValid = ExcelValueNormalizer.TryParseRial(totalText, out var parsedTotal);
            var baseIsValid = ExcelValueNormalizer.TryParseRial(baseText, out var parsedBase);
            long parsedVat = 0;
            var vatIsValid = string.IsNullOrWhiteSpace(vatText) ||
                ExcelValueNormalizer.TryParseRial(vatText, out parsedVat);
            long parsedSystemBalance = 0;
            var balanceIsValid = !string.IsNullOrWhiteSpace(balanceText) &&
                ExcelValueNormalizer.TryParseRial(balanceText, out parsedSystemBalance);
            var componentsAreValid = totalIsValid && baseIsValid && vatIsValid &&
                parsedTotal >= 0 && parsedBase >= 0 && parsedVat >= 0 && parsedSystemBalance >= 0 &&
                (decimal)parsedBase + parsedVat == parsedTotal &&
                (parsedSystemBalance == 0 || parsedBase > 0) && parsedSystemBalance <= parsedBase;
            if (balanceIsValid && parsedSystemBalance == 0 && componentsAreValid)
            {
                result.ZeroBalanceRowsIgnored++;
                result.Rows.Add(new InvoiceImportPreviewRow
                {
                    ExcelRowNumber = rowNumber,
                    TaxInvoiceNumber = taxNumber,
                    SettlementMethod = settlement,
                    SystemStatus = status,
                    SystemSettlementBalanceRial = 0,
                    TotalAmountRial = parsedTotal,
                    BaseAmountRial = parsedBase,
                    VatAmountRial = parsedVat,
                    Outcome = ImportRowOutcome.Ignored,
                    Message = "مانده نسیه در فایل اکسل صفر است؛ این صورتحساب وارد عملیات برنامه نمی‌شود.",
                    ExistingInvoiceId = hasExistingInvoiceForExclusion ? existingForExclusion!.Id.ToString() : null,
                    IsEligibleForDefinitiveBalance = false,
                    RawValues = raw
                });
                continue;
            }

            result.CreditRows++;

            var preview = new InvoiceImportPreviewRow
            {
                ExcelRowNumber = rowNumber,
                TaxInvoiceNumber = taxNumber,
                PersonName = personName,
                PersonIdentifier = identifiers.FirstOrDefault()?.Value ?? string.Empty,
                SettlementMethod = settlement,
                SystemStatus = status,
                TotalAmountRial = totalIsValid ? parsedTotal : 0,
                BaseAmountRial = baseIsValid ? parsedBase : 0,
                VatAmountRial = vatIsValid ? parsedVat : 0,
                SystemSettlementBalanceRial = string.IsNullOrWhiteSpace(balanceText) ? 0 : ParseAmount(balanceText),
                IssueDate = parsedIssueDate,
                FiscalYearJalaliYear = issuePeriod.Year,
                FiscalQuarter = issuePeriod.Quarter,
                SubjectType = NullIfEmpty(Read(row, columns.SubjectType)),
                ReferencedTaxInvoiceNumber = NullIfEmpty(Read(row, columns.ReferenceTaxNumber)),
                Identifiers = identifiers,
                RawValues = raw,
                PersonKind = InferPersonKind(identifiers),
                IsAwaitingResponse = ContainsAny(status, "در انتظار واکنش", "انتظار واکنش"),
                IsRejected = ContainsAny(status, "رد شده", "ردشده", "مردود"),
                IsVoided = ContainsAny(status, "باطل شده", "باطل‌شده", "ابطال شده", "ابطالی"),
                IsEligibleForDefinitiveBalance = IsDefinitivelyEligible(status)
            };

            if (string.IsNullOrWhiteSpace(taxNumber) || string.IsNullOrWhiteSpace(personName) ||
                !totalIsValid || !componentsAreValid || !balanceIsValid ||
                string.IsNullOrWhiteSpace(status) || identifiers.Count == 0)
            {
                preview.Outcome = ImportRowOutcome.Invalid;
                preview.Message = !componentsAreValid
                    ? "مبالغ پایه، مالیات و مانده تسویه معتبر نیستند؛ مبلغ کل باید با مجموع بهای پایه و مالیات بر ارزش افزوده برابر باشد و مانده خالص از بهای پایه بیشتر نباشد."
                    : "شماره مالیاتی، نام طرف معامله، مبلغ کل یا شناسه هویتی معتبر ناقص است.";
                result.InvalidRows++;
                if (identifiers.Count == 0) result.InvalidPersonIdentifiers++;
                result.Rows.Add(preview);
                continue;
            }

            if (!seenTaxNumbers.Add(taxNumber))
            {
                preview.Outcome = ImportRowOutcome.Invalid;
                preview.Message = "شماره مالیاتی در همین فایل تکراری است؛ برای جلوگیری از ثبت مبهم رد شد.";
                result.InvalidRows++;
                result.Rows.Add(preview);
                continue;
            }

            var matchedPeople = identifiers
                .Where(id => identifierLookup.ContainsKey((id.Type, id.NormalizedValue)))
                .Select(id => identifierLookup[(id.Type, id.NormalizedValue)].Person)
                .DistinctBy(person => person.Id)
                .ToList();

            if (matchedPeople.Count > 1)
            {
                preview.Outcome = ImportRowOutcome.Invalid;
                preview.Message = "شناسه‌های این ردیف به بیش از یک پرونده شخص متصل‌اند؛ نیازمند بررسی دستی است.";
                result.InvalidRows++;
                result.InvalidPersonIdentifiers++;
                result.Rows.Add(preview);
                continue;
            }

            if (matchedPeople.Count == 1)
            {
                var person = matchedPeople[0];
                preview.ExistingPersonId = person.Id.ToString();
                preview.PersonNeedsUpdate = !string.Equals(person.DisplayName.Trim(), personName.Trim(), StringComparison.Ordinal);
                if (countedExistingPeople.Add(person.Id)) result.ExistingPersons++;
                if (preview.PersonNeedsUpdate && countedUpdatedPeople.Add(person.Id)) result.UpdatedPersons++;
            }
            else
            {
                var alreadySeen = identifiers.Any(id => seenPersons.ContainsKey((id.Type, id.NormalizedValue)));
                preview.PersonIsNew = !alreadySeen;
                if (alreadySeen)
                    preview.Message = "شخص جدید در همین فایل شناسایی شده و با همان پرونده ثبت خواهد شد.";
                else
                    result.NewPersons++;
            }

            if (existingInvoices.TryGetValue(taxNumber, out var existingInvoice))
            {
                preview.ExistingInvoiceId = existingInvoice.Id.ToString();
                var changed = existingInvoice.PersonId.ToString() != preview.ExistingPersonId ||
                    existingInvoice.TotalAmountRial != preview.TotalAmountRial ||
                    existingInvoice.BaseAmountRial != preview.BaseAmountRial ||
                    existingInvoice.VatAmountRial != preview.VatAmountRial ||
                    existingInvoice.SystemSettlementBalanceRial != preview.SystemSettlementBalanceRial ||
                    existingInvoice.SystemStatus != preview.SystemStatus ||
                    existingInvoice.SettlementMethod != preview.SettlementMethod ||
                    existingInvoice.IssueDate != preview.IssueDate ||
                    existingInvoice.SubjectType != preview.SubjectType ||
                    existingInvoice.RawRowJson != JsonSerializer.Serialize(preview.RawValues);
                preview.Outcome = changed ? ImportRowOutcome.Updated : ImportRowOutcome.Unchanged;
                preview.Message = changed ? "صورتحساب قبلی دارای تغییر است." : "صورتحساب با اطلاعات قبلی یکسان است.";
                if (changed) result.UpdatedInvoices++; else result.UnchangedInvoices++;
            }
            else
            {
                preview.Outcome = ImportRowOutcome.New;
                preview.Message = "صورتحساب نسیه جدید شناسایی شد.";
                result.NewInvoices++;
            }

            foreach (var identifier in identifiers)
                seenPersons[(identifier.Type, identifier.NormalizedValue)] = personName;

            result.Rows.Add(preview);
        }

        if (columns.IdentifierColumns.Count == 0)
            result.Warnings.Add("هیچ ستون شناسه هویتی شناسایی نشد؛ ردیف‌های نسیه بدون شناسه معتبر قابل ثبت نیستند.");

        return result;
    }

    public async Task<ImportBatch> ConfirmAsync(
        ImportPreviewResult preview,
        CancellationToken cancellationToken = default)
    {
        AccessControlContext.Demand(CompanyPermission.ImportExcel);
        if (preview.RequiresDecision)
            throw new InvalidOperationException("در فایل مغایرت سال/فصل تاریخ صدور یا تغییر روش تسویه صورتحساب قبلی شناسایی شده است؛ پیش از ثبت نهایی باید تعیین تکلیف شود.");
        if (preview.JalaliYear is < 1300 or > 1600 || preview.FiscalQuarter is < 1 or > 4)
            throw new InvalidOperationException("سال و فصل مالی فایل مشخص نیست؛ هر دو را انتخاب کنید.");
        var importableRows = preview.Rows.Where(row =>
            ExcelValueNormalizer.NormalizeHeader(row.SettlementMethod).Contains("نسیه", StringComparison.Ordinal) &&
            row.Outcome is ImportRowOutcome.New or ImportRowOutcome.Updated or ImportRowOutcome.Unchanged).ToList();
        if (importableRows.Any(row => row.FiscalYearJalaliYear != preview.JalaliYear ||
                                      row.FiscalQuarter != preview.FiscalQuarter))
            throw new InvalidOperationException("سال یا فصل صورتحساب با دوره انتخابی فایل مغایرت دارد.");

        await MoadianDatabase.InitializeAsync(_db, cancellationToken);
        await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);

        var batch = new ImportBatch
        {
            Direction = preview.Direction,
            Status = ImportBatchStatus.Processing,
            FiscalYearJalaliYear = preview.JalaliYear,
            FiscalQuarter = preview.FiscalQuarter,
            SourceFileName = preview.SourceFileName,
            FileSha256 = preview.FileSha256,
            TotalRowsReviewed = preview.TotalRowsReviewed,
            CreditRowsImported = preview.Rows.Count(row =>
                ExcelValueNormalizer.NormalizeHeader(row.SettlementMethod).Contains("نسیه", StringComparison.Ordinal) &&
                row.Outcome is ImportRowOutcome.New or ImportRowOutcome.Updated or ImportRowOutcome.Unchanged),
            CashRowsIgnored = preview.CashRowsIgnored + preview.ZeroBalanceRowsIgnored + preview.RejectedRowsIgnored,
            RowsWithoutSettlementMethod = preview.RowsWithoutSettlementMethod,
            Notes = $"FiscalYear={preview.JalaliYear};FiscalQuarter={preview.FiscalQuarter};ZeroBalanceIgnored={preview.ZeroBalanceRowsIgnored};RejectedIgnored={preview.RejectedRowsIgnored}",
            InvalidRows = preview.InvalidRows,
            NewInvoices = preview.NewInvoices,
            UpdatedInvoices = preview.UpdatedInvoices,
            UnchangedInvoices = preview.UnchangedInvoices,
            NewPersons = preview.NewPersons,
            InvalidPersonIdentifiers = preview.InvalidPersonIdentifiers,
            UpdatedPersons = preview.UpdatedPersons,
        };
        if (!await _db.FiscalYears.AnyAsync(x => x.JalaliYear == preview.JalaliYear, cancellationToken))
        {
            var range = JalaliFiscalCalendar.GetRange(preview.JalaliYear);
            _db.FiscalYears.Add(new FiscalYear
            {
                JalaliYear = preview.JalaliYear,
                Title = JalaliFiscalCalendar.GetTitle(preview.JalaliYear),
                StartDate = range.Start,
                EndDate = range.End
            });
        }
        _db.ImportBatches.Add(batch);

        foreach (var excludedRow in preview.Rows.Where(row =>
            row.Outcome == ImportRowOutcome.Ignored &&
            !string.IsNullOrWhiteSpace(row.ExistingInvoiceId) &&
            (row.IsRejected || row.IsVoided || row.SystemSettlementBalanceRial == 0)))
        {
            if (!Guid.TryParse(excludedRow.ExistingInvoiceId, out var excludedInvoiceId)) continue;
            var excludedInvoice = await _db.Invoices.FirstOrDefaultAsync(
                invoice => invoice.Id == excludedInvoiceId, cancellationToken);
            if (excludedInvoice is null) continue;
            var previousValues = JsonSerializer.Serialize(new
            {
                excludedInvoice.SystemStatus,
                excludedInvoice.SystemSettlementBalanceRial,
                excludedInvoice.TotalAmountRial,
                excludedInvoice.BaseAmountRial,
                excludedInvoice.VatAmountRial,
                excludedInvoice.IsRejected,
                excludedInvoice.IsVoided,
                excludedInvoice.IsEligibleForDefinitiveBalance
            });
            excludedInvoice.SystemStatus = excludedRow.SystemStatus;
            excludedInvoice.IsRejected = excludedRow.IsRejected;
            excludedInvoice.IsVoided = excludedRow.IsVoided;
            excludedInvoice.IsEligibleForDefinitiveBalance = false;
            if (excludedRow.IsRejected || excludedRow.IsVoided)
                excludedInvoice.SystemSettlementBalanceRial = excludedRow.SystemSettlementBalanceRial;
            else
            {
                excludedInvoice.TotalAmountRial = excludedRow.TotalAmountRial;
                excludedInvoice.BaseAmountRial = excludedRow.BaseAmountRial;
                excludedInvoice.VatAmountRial = excludedRow.VatAmountRial;
                excludedInvoice.SystemSettlementBalanceRial = 0;
            }
            excludedInvoice.LastObservedAtUtc = DateTimeOffset.UtcNow;
            excludedInvoice.RawRowJson = JsonSerializer.Serialize(excludedRow.RawValues);
            excludedInvoice.ImportBatch = batch;
            _db.InvoiceChangeHistory.Add(new InvoiceChangeHistory
            {
                Invoice = excludedInvoice,
                ImportBatch = batch,
                ChangeType = "ExcludedFromOperations",
                PreviousValuesJson = previousValues,
                NewValuesJson = JsonSerializer.Serialize(new
                {
                    excludedInvoice.SystemStatus,
                    excludedInvoice.SystemSettlementBalanceRial,
                    excludedInvoice.TotalAmountRial,
                    excludedInvoice.BaseAmountRial,
                    excludedInvoice.VatAmountRial,
                    excludedInvoice.IsRejected,
                    excludedInvoice.IsVoided,
                    excludedInvoice.IsEligibleForDefinitiveBalance
                })
            });
        }

        var direction = ToInvoiceDirection(preview.Direction);
        var role = preview.Direction == ImportDirection.Purchase ? PersonRoleType.Supplier : PersonRoleType.Customer;
        var rowsToImport = preview.Rows.Where(x =>
            ExcelValueNormalizer.NormalizeHeader(x.SettlementMethod).Contains("نسیه", StringComparison.Ordinal) &&
            x.Outcome is ImportRowOutcome.New or ImportRowOutcome.Updated or ImportRowOutcome.Unchanged).ToList();

        // Confirmation needs only the invoices and people referenced by this import.
        // Fetching every historical invoice and identifier on each import caused
        // confirmation cost and memory usage to increase with the whole company database.
        var importTaxNumbers = rowsToImport.Select(x => x.TaxInvoiceNumber)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var importIdentifierValues = rowsToImport.SelectMany(x => x.Identifiers)
            .Select(x => x.NormalizedValue)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.Ordinal).ToArray();

        var invoiceCache = new Dictionary<string, Invoice>(StringComparer.OrdinalIgnoreCase);
        foreach (var taxNumberBatch in importTaxNumbers.Chunk(400))
        {
            var matchingInvoices = await _db.Invoices
                .Where(x => x.Direction == direction && taxNumberBatch.Contains(x.TaxInvoiceNumber))
                .ToListAsync(cancellationToken);
            foreach (var invoice in matchingInvoices)
                invoiceCache.TryAdd(invoice.TaxInvoiceNumber, invoice);
        }

        var personCacheById = new Dictionary<Guid, PersonIdentifier>();
        foreach (var identifierBatch in importIdentifierValues.Chunk(400))
        {
            var matchingIdentifiers = await _db.PersonIdentifiers
                .Include(x => x.Person)
                .Where(x => identifierBatch.Contains(x.NormalizedValue))
                .ToListAsync(cancellationToken);
            foreach (var identifier in matchingIdentifiers)
                personCacheById.TryAdd(identifier.Id, identifier);
        }

        var matchedPersonIds = personCacheById.Values.Select(x => x.PersonId).Distinct().ToArray();
        foreach (var personIdBatch in matchedPersonIds.Chunk(400))
        {
            var relatedIdentifiers = await _db.PersonIdentifiers
                .Include(x => x.Person)
                .Where(x => personIdBatch.Contains(x.PersonId))
                .ToListAsync(cancellationToken);
            foreach (var identifier in relatedIdentifiers)
                personCacheById.TryAdd(identifier.Id, identifier);
        }

        var personCache = personCacheById.Values.ToList();
        var personByIdentifier = personCache.ToDictionary(
            x => (x.Type, x.NormalizedValue), x => x.Person);
        var existingRoles = new HashSet<Guid>();
        foreach (var personIdBatch in matchedPersonIds.Chunk(400))
        {
            var rolePersonIds = await _db.PersonRoles.AsNoTracking()
                .Where(x => x.Role == role && personIdBatch.Contains(x.PersonId))
                .Select(x => x.PersonId)
                .ToListAsync(cancellationToken);
            existingRoles.UnionWith(rolePersonIds);
        }

        var newlyCreatedPeople = new Dictionary<(PersonIdentifierType Type, string Value), Person>();
        var confirmedInvoices = new List<(Invoice Invoice, InvoiceImportPreviewRow Row)>();

        foreach (var row in rowsToImport)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var matches = row.Identifiers
                .Select(id => personByIdentifier.GetValueOrDefault((id.Type, id.NormalizedValue)) ??
                              newlyCreatedPeople.GetValueOrDefault((id.Type, id.NormalizedValue)))
                .Where(person => person is not null)
                .DistinctBy(person => person!.Id)
                .ToList();

            if (matches.Count > 1)
                throw new InvalidOperationException($"شناسه‌های شخص در ردیف {row.ExcelRowNumber} با یکدیگر تعارض دارند.");

            Person person;
            if (matches.Count == 1)
            {
                person = matches[0]!;
                if (!string.IsNullOrWhiteSpace(row.PersonName) &&
                    !string.Equals(person.DisplayName, row.PersonName, StringComparison.Ordinal))
                {
                    person.DisplayName = row.PersonName.Trim();
                    person.UpdatedAtUtc = DateTimeOffset.UtcNow;
                }
            }
            else
            {
                person = new Person
                {
                    DisplayName = row.PersonName.Trim(),
                    Kind = row.PersonKind
                };
                _db.Persons.Add(person);
                var primaryIdentifier = SelectPreferredIdentifier(row.Identifiers)
                    ?? throw new InvalidOperationException($"شناسه ملی معتبر در ردیف {row.ExcelRowNumber} پیدا نشد.");
                var entity = new PersonIdentifier
                {
                    Person = person,
                    Type = primaryIdentifier.Type,
                    Value = primaryIdentifier.Value,
                    NormalizedValue = primaryIdentifier.NormalizedValue,
                    IsVerified = true
                };
                _db.PersonIdentifiers.Add(entity);
                newlyCreatedPeople[(primaryIdentifier.Type, primaryIdentifier.NormalizedValue)] = person;
            }

            if (existingRoles.Add(person.Id))
                _db.PersonRoles.Add(new PersonRole { Person = person, Role = role });

            var selectedIdentifier = SelectPreferredIdentifier(row.Identifiers)
                ?? throw new InvalidOperationException($"شناسه ملی معتبر در ردیف {row.ExcelRowNumber} پیدا نشد.");
            var selectedKey = (selectedIdentifier.Type, selectedIdentifier.NormalizedValue);

            // Remove legacy secondary identifiers from this company so exactly
            // one preferred national identifier remains stored.
            var secondaryIdentifiers = personCache
                .Where(identifier => identifier.PersonId == person.Id &&
                    (identifier.Type != selectedKey.Type ||
                     identifier.NormalizedValue != selectedKey.NormalizedValue))
                .ToList();
            foreach (var secondary in secondaryIdentifiers)
            {
                _db.PersonIdentifiers.Remove(secondary);
                personByIdentifier.Remove((secondary.Type, secondary.NormalizedValue));
                personCache.Remove(secondary);
            }

            if (!personByIdentifier.ContainsKey(selectedKey) &&
                !newlyCreatedPeople.ContainsKey(selectedKey))
            {
                _db.PersonIdentifiers.Add(new PersonIdentifier
                {
                    Person = person,
                    Type = selectedIdentifier.Type,
                    Value = selectedIdentifier.Value,
                    NormalizedValue = selectedIdentifier.NormalizedValue,
                    IsVerified = true
                });
                newlyCreatedPeople[selectedKey] = person;
            }

            if (invoiceCache.TryGetValue(row.TaxInvoiceNumber, out var invoice))
            {
                var previous = new
                {
                    invoice.PersonId,
                    invoice.TotalAmountRial,
                    invoice.BaseAmountRial,
                    invoice.VatAmountRial,
                    invoice.SystemSettlementBalanceRial,
                    invoice.SystemStatus,
                    invoice.SettlementMethod,
                    invoice.IssueDate,
                    invoice.FiscalYearJalaliYear,
                    invoice.FiscalQuarter,
                    invoice.SubjectType,
                    invoice.RawRowJson
                };
                var changed = invoice.PersonId != person.Id ||
                    invoice.TotalAmountRial != row.TotalAmountRial ||
                    invoice.BaseAmountRial != row.BaseAmountRial ||
                    invoice.VatAmountRial != row.VatAmountRial ||
                    invoice.SystemSettlementBalanceRial != row.SystemSettlementBalanceRial ||
                    invoice.SystemStatus != row.SystemStatus ||
                    invoice.SettlementMethod != row.SettlementMethod ||
                    invoice.IssueDate != row.IssueDate ||
                    invoice.SubjectType != row.SubjectType ||
                    invoice.RawRowJson != JsonSerializer.Serialize(row.RawValues);

                if (changed)
                {
                    invoice.Person = person;
                    ApplyRow(invoice, row, batch.Id);
                    _db.InvoiceChangeHistory.Add(new InvoiceChangeHistory
                    {
                        Invoice = invoice,
                        ImportBatch = batch,
                        ChangeType = "Updated",
                        PreviousValuesJson = JsonSerializer.Serialize(previous),
                        NewValuesJson = JsonSerializer.Serialize(new
                        {
                            PersonId = person.Id,
                            row.TotalAmountRial,
                            row.BaseAmountRial,
                            row.VatAmountRial,
                            row.SystemSettlementBalanceRial,
                            row.SystemStatus,
                            row.SettlementMethod,
                            row.IssueDate,
                            row.FiscalYearJalaliYear,
                            row.FiscalQuarter,
                            row.SubjectType,
                            RawRowJson = JsonSerializer.Serialize(row.RawValues)
                        }),
                        ChangedFieldsJson = JsonSerializer.Serialize(GetChangedFields(previous, row, person.Id))
                    });
                }
                else
                {
                    invoice.LastObservedAtUtc = DateTimeOffset.UtcNow;
                    invoice.RawRowJson = JsonSerializer.Serialize(row.RawValues);
                    invoice.ImportBatch = batch;
                }
            }
            else
            {
                invoice = new Invoice { Person = person, Direction = direction };
                ApplyRow(invoice, row, batch.Id);
                invoice.InternalBalanceRial = row.TotalAmountRial;
                _db.Invoices.Add(invoice);
                invoiceCache[row.TaxInvoiceNumber] = invoice;
                _db.InvoiceChangeHistory.Add(new InvoiceChangeHistory
                {
                    Invoice = invoice,
                    ImportBatch = batch,
                    ChangeType = "Created",
                    NewValuesJson = JsonSerializer.Serialize(new
                    {
                        PersonId = person.Id,
                        row.TotalAmountRial,
                        row.BaseAmountRial,
                        row.VatAmountRial,
                        row.SystemSettlementBalanceRial,
                        row.SystemStatus,
                        row.SettlementMethod,
                        row.IssueDate,
                        row.SubjectType
                    })
                });
            }

            confirmedInvoices.Add((invoice, row));
        }

        await _db.SaveChangesAsync(cancellationToken);

        foreach (var item in confirmedInvoices.Where(x => !string.IsNullOrWhiteSpace(x.Row.ReferencedTaxInvoiceNumber)))
        {
            var referenceNumber = item.Row.ReferencedTaxInvoiceNumber!;
            var referenced = await _db.Invoices.FirstOrDefaultAsync(
                x => x.Direction == direction && x.TaxInvoiceNumber == referenceNumber,
                cancellationToken);
            var exists = await _db.InvoiceReferences.AnyAsync(
                x => x.InvoiceId == item.Invoice.Id &&
                     x.ReferencedTaxInvoiceNumber == referenceNumber &&
                     x.ReferencedDirection == direction,
                cancellationToken);
            if (!exists)
            {
                _db.InvoiceReferences.Add(new InvoiceReference
                {
                    InvoiceId = item.Invoice.Id,
                    ReferencedInvoiceId = referenced?.Id,
                    ReferencedTaxInvoiceNumber = referenceNumber,
                    ReferencedDirection = direction,
                    ReferenceType = item.Row.SubjectType
                });
            }
        }

        batch.Status = ImportBatchStatus.Confirmed;
        batch.CompletedAtUtc = DateTimeOffset.UtcNow;
        await _db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return batch;
    }

    private static void ApplyRow(Invoice invoice, InvoiceImportPreviewRow row, Guid batchId)
    {
        invoice.TaxInvoiceNumber = row.TaxInvoiceNumber;
        invoice.SettlementMethod = row.SettlementMethod;
        invoice.SystemStatus = row.SystemStatus;
        invoice.SubjectType = row.SubjectType;
        invoice.IssueDate = row.IssueDate;
        invoice.FiscalYearJalaliYear = row.FiscalYearJalaliYear;
        invoice.FiscalQuarter = row.FiscalQuarter;
        invoice.TotalAmountRial = row.TotalAmountRial;
        invoice.BaseAmountRial = row.BaseAmountRial;
        invoice.VatAmountRial = row.VatAmountRial;
        invoice.SystemSettlementBalanceRial = row.SystemSettlementBalanceRial;
        invoice.IsAwaitingResponse = row.IsAwaitingResponse;
        invoice.IsRejected = row.IsRejected;
        invoice.IsVoided = row.IsVoided;
        invoice.IsEligibleForDefinitiveBalance = row.IsEligibleForDefinitiveBalance;
        invoice.RawRowJson = JsonSerializer.Serialize(row.RawValues);
        invoice.ImportBatchId = batchId;
        invoice.LastObservedAtUtc = DateTimeOffset.UtcNow;
    }

    private static string[] GetChangedFields(object previous, InvoiceImportPreviewRow row, Guid personId)
    {
        var old = JsonSerializer.SerializeToElement(previous);
        var newValues = new Dictionary<string, object?>
        {
            ["PersonId"] = personId,
            ["TotalAmountRial"] = row.TotalAmountRial,
            ["BaseAmountRial"] = row.BaseAmountRial,
            ["VatAmountRial"] = row.VatAmountRial,
            ["SystemSettlementBalanceRial"] = row.SystemSettlementBalanceRial,
            ["SystemStatus"] = row.SystemStatus,
            ["SettlementMethod"] = row.SettlementMethod,
            ["IssueDate"] = row.IssueDate,
            ["FiscalYearJalaliYear"] = row.FiscalYearJalaliYear,
            ["FiscalQuarter"] = row.FiscalQuarter,
            ["SubjectType"] = row.SubjectType,
            ["RawRowJson"] = JsonSerializer.Serialize(row.RawValues)
        };
        return newValues.Where(pair =>
            !old.TryGetProperty(pair.Key, out var value) ||
            value.ToString() != Convert.ToString(pair.Value, System.Globalization.CultureInfo.InvariantCulture))
            .Select(pair => pair.Key).ToArray();
    }

    private static ImportDirection? DetectFileDirection(Dictionary<int, string> headers)
    {
        var normalizedHeaders = headers.Values
            .Select(ExcelValueNormalizer.NormalizeHeader)
            .ToArray();
        var roleHeaders = normalizedHeaders
            .Where(header => header.Contains("نقشمودی", StringComparison.Ordinal))
            .ToArray();

        var hasSellerRole = roleHeaders.Any(header =>
            header.Contains("نقشفروشنده", StringComparison.Ordinal));
        var hasBuyerRole = roleHeaders.Any(header =>
            header.Contains("نقشخریدار", StringComparison.Ordinal));

        if (hasSellerRole == hasBuyerRole)
            return null;

        var direction = hasBuyerRole ? ImportDirection.Purchase : ImportDirection.Sales;
        var counterparty = direction == ImportDirection.Purchase ? "فروشنده" : "خریدار";

        var hasCounterpartyName = normalizedHeaders.Any(header =>
            header.Contains("نام", StringComparison.Ordinal) &&
            header.Contains(counterparty, StringComparison.Ordinal));
        var hasCounterpartyIdentifier = normalizedHeaders.Any(header =>
            (header.Contains("شناسههویتی", StringComparison.Ordinal) ||
             header.Contains("شناسهملی", StringComparison.Ordinal) ||
             header.Contains("کدملی", StringComparison.Ordinal) ||
             header.Contains("شمارهاقتصادی", StringComparison.Ordinal) ||
             header.Contains("کداقتصادی", StringComparison.Ordinal)) &&
            header.Contains(counterparty, StringComparison.Ordinal));
        var hasCounterpartyPersonType = normalizedHeaders.Any(header =>
            header.Contains("نوعشخص", StringComparison.Ordinal) &&
            header.Contains(counterparty, StringComparison.Ordinal));

        return hasCounterpartyName && hasCounterpartyIdentifier && hasCounterpartyPersonType
            ? direction
            : null;
    }

    private static ImportDirectionColumns ResolveColumns(Dictionary<int, string> headers, ImportDirection direction)
    {
        int? Find(params string[] aliases)
        {
            var normalizedAliases = aliases.Select(ExcelValueNormalizer.NormalizeHeader).ToArray();
            foreach (var header in headers)
            {
                var normalized = ExcelValueNormalizer.NormalizeHeader(header.Value);
                if (normalizedAliases.Any(alias => normalized == alias || normalized.Contains(alias, StringComparison.Ordinal)))
                    return header.Key;
            }
            return null;
        }

        int? FindTaxNumberColumn()
        {
            foreach (var header in headers)
            {
                var normalized = ExcelValueNormalizer.NormalizeHeader(header.Value);
                if (normalized.Contains("شماره", StringComparison.Ordinal) &&
                    normalized.Contains("مالیاتی", StringComparison.Ordinal) &&
                    !normalized.Contains("مرجع", StringComparison.Ordinal) &&
                    !normalized.Contains("ارجاع", StringComparison.Ordinal) &&
                    !normalized.Contains("ابطال", StringComparison.Ordinal))
                    return header.Key;
            }
            return null;
        }

        int? FindStatusColumn()
        {
            foreach (var header in headers)
            {
                var normalized = ExcelValueNormalizer.NormalizeHeader(header.Value);
                if (normalized.Contains("وضعیت", StringComparison.Ordinal) &&
                    !normalized.Contains("احتساب", StringComparison.Ordinal) &&
                    !normalized.Contains("عدم", StringComparison.Ordinal))
                    return header.Key;
            }
            return null;
        }

        var partyToken = direction == ImportDirection.Purchase ? "فروشنده" : "خریدار";
        var otherPartyToken = direction == ImportDirection.Purchase ? "خریدار" : "فروشنده";
        var identifierCandidates = headers
            .Where(header =>
            {
                var name = ExcelValueNormalizer.NormalizeHeader(header.Value);
                return name.Contains("شناسههویتی", StringComparison.Ordinal) ||
                       name.Contains("شناسهملی", StringComparison.Ordinal) ||
                       name.Contains("کدملی", StringComparison.Ordinal) ||
                       name.Contains("شمارهاقتصادی", StringComparison.Ordinal) ||
                       name.Contains("کداقتصادی", StringComparison.Ordinal);
            })
            .Select(header => (header.Key, header.Value))
            .ToList();
        var partyIdentifiers = identifierCandidates
            .Where(header => ExcelValueNormalizer.NormalizeHeader(header.Value)
                .Contains(ExcelValueNormalizer.NormalizeHeader(partyToken), StringComparison.Ordinal))
            .ToList();
        var identifierColumns = partyIdentifiers.Count > 0
            ? partyIdentifiers
            : identifierCandidates.Where(header => !ExcelValueNormalizer.NormalizeHeader(header.Value)
                .Contains(ExcelValueNormalizer.NormalizeHeader(otherPartyToken), StringComparison.Ordinal)).ToList();

        int? FindPartyName()
        {
            foreach (var header in headers)
            {
                var normalized = ExcelValueNormalizer.NormalizeHeader(header.Value);
                if (normalized.Contains("نام", StringComparison.Ordinal) &&
                    normalized.Contains(ExcelValueNormalizer.NormalizeHeader(partyToken), StringComparison.Ordinal))
                    return header.Key;
            }
            return Find("نام شخص", "نام طرف معامله");
        }

        return new ImportDirectionColumns(
            FindTaxNumberColumn(),
            Find("روش تسویه", "روش تسویه صورتحساب"),
            FindPartyName(),
            Find("مجموع صورت حساب", "مجموع مبلغ صورتحساب", "مبلغ کل", "مبلغ صورتحساب", "جمع کل"),
            Find("مجموع بهای کالا و خدمات صورت حساب بدون مالیات ها و عوارض", "بهای کالا و خدمات بدون مالیات", "مجموع بهای کالا و خدمات"),
            Find("مالیات بر ارزش افزوده", "مبلغ ارزش افزوده"),
            Find("مانده تسویه صورت حساب", "مانده تسویه صورتحساب", "مانده تسویه"),
            FindStatusColumn(),
            Find("تاریخ صدور صورتحساب", "تاریخ صدور", "تاریخ صورتحساب"),
            Find("موضوع صورتحساب", "موضوع"),
            Find("شماره مالیاتی صورتحساب مرجع", "شماره مالیاتی مرجع", "شماره صورتحساب مرجع", "شماره مالیاتی ارجاعی"),
            identifierColumns);
    }

    private static void AddMissingColumnWarnings(ImportDirectionColumns columns, ImportPreviewResult result)
    {
        if (columns.TaxNumber is null) result.Warnings.Add("ستون شماره مالیاتی شناسایی نشد.");
        if (columns.SettlementMethod is null) result.Warnings.Add("ستون روش تسویه شناسایی نشد.");
        if (columns.PersonName is null) result.Warnings.Add("ستون نام طرف معامله شناسایی نشد.");
        if (columns.TotalAmount is null) result.Warnings.Add("ستون مبلغ کل شناسایی نشد.");
        if (columns.BaseAmount is null) result.Warnings.Add("ستون بهای کالا و خدمات بدون مالیات و عوارض شناسایی نشد.");
        if (columns.VatAmount is null) result.Warnings.Add("ستون مالیات بر ارزش افزوده شناسایی نشد.");
        if (columns.SystemBalance is null) result.Warnings.Add("ستون مانده تسویه صورت‌حساب شناسایی نشد.");
        if (columns.SystemStatus is null) result.Warnings.Add("ستون وضعیت سامانه شناسایی نشد.");
    }

    private static List<PersonIdentifierPreview> ReadIdentifiers(IXLRow row, List<(int Column, string Header)> columns)
    {
        var candidates = new List<PersonIdentifierPreview>();
        foreach (var (column, _) in columns)
        {
            var value = Read(row, column);
            if (string.IsNullOrWhiteSpace(value)) continue;
            var normalized = ExcelValueNormalizer.NormalizeIdentifier(value);
            var type = normalized.Length switch
            {
                11 => PersonIdentifierType.LegalNationalId,
                10 => PersonIdentifierType.NationalId,
                _ => PersonIdentifierType.Other
            };
            if (type != PersonIdentifierType.Other &&
                ExcelValueNormalizer.IsValidIdentifier(type, normalized))
            {
                candidates.Add(new PersonIdentifierPreview(type, value.Trim(), normalized));
            }
        }

        // Keep both valid candidates for legacy-person matching, but always put
        // the preferred 11-digit legal national ID first. Confirmation persists
        // only this single preferred identifier.
        return candidates
            .DistinctBy(x => (x.Type, x.NormalizedValue))
            .OrderByDescending(x => x.Type == PersonIdentifierType.LegalNationalId)
            .ToList();
    }

    private static PersonIdentifierPreview? SelectPreferredIdentifier(
        IEnumerable<PersonIdentifierPreview> identifiers) =>
        identifiers.FirstOrDefault(x =>
            x.Type == PersonIdentifierType.LegalNationalId && x.NormalizedValue.Length == 11)
        ?? identifiers.FirstOrDefault(x =>
            x.Type == PersonIdentifierType.NationalId && x.NormalizedValue.Length == 10);

    private static PersonKind InferPersonKind(List<PersonIdentifierPreview> identifiers) =>
        identifiers.Any(x => x.Type == PersonIdentifierType.LegalNationalId ||
                             x.Type == PersonIdentifierType.EconomicCode)
            ? PersonKind.LegalEntity
            : identifiers.Any(x => x.Type == PersonIdentifierType.NationalId)
                ? PersonKind.Individual
                : PersonKind.Unknown;

    private static bool IsDefinitivelyEligible(string status) =>
        ContainsAny(status, "تأیید شده", "تایید شده", "تأییدشده", "تاییدشده",
            "تأیید سیستمی", "تایید سیستمی", "تأییدسیستمی", "تاییدسیستمی") &&
        !ContainsAny(status, "رد", "باطل", "انتظار");

    private static bool ContainsAny(string value, params string[] terms) =>
        terms.Any(term => value.Contains(term, StringComparison.OrdinalIgnoreCase));

    private static string Read(IXLRow row, int? column) =>
        column is null ? string.Empty : row.Cell(column.Value).GetFormattedString().Trim();

    private static long ParseAmount(string value) =>
        ExcelValueNormalizer.TryParseRial(value, out var amount) ? amount : 0;

    private static string? NullIfEmpty(string value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static InvoiceDirection ToInvoiceDirection(ImportDirection direction) =>
        direction == ImportDirection.Purchase ? InvoiceDirection.Purchase : InvoiceDirection.Sales;

    private sealed record ImportDirectionColumns(
        int? TaxNumber,
        int? SettlementMethod,
        int? PersonName,
        int? TotalAmount,
        int? BaseAmount,
        int? VatAmount,
        int? SystemBalance,
        int? SystemStatus,
        int? IssueDate,
        int? SubjectType,
        int? ReferenceTaxNumber,
        List<(int Column, string Header)> IdentifierColumns);
}
