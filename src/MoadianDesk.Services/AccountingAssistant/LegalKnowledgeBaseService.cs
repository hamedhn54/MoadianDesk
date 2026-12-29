using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using ClosedXML.Excel;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace MoadianDesk.Services.AccountingAssistant;

public enum LegalDocumentValidity
{
    Unknown = 0,
    Active = 1,
    Amended = 2,
    Repealed = 3,
    Draft = 4
}

public sealed record LegalKnowledgeDocument(
    Guid Id,
    string OriginalFileName,
    string StoredFileName,
    string Title,
    string Authority,
    string ReferenceNumber,
    string IssueDateLabel,
    LegalDocumentValidity Validity,
    string ContentHash,
    DateTimeOffset ImportedAtUtc,
    int ChunkCount);

public sealed record LegalKnowledgeMatch(
    LegalKnowledgeDocument Document,
    string Location,
    string Text,
    double Score);

public sealed record LegalKnowledgeImportResult(
    LegalKnowledgeDocument Document,
    bool AlreadyImported);

/// <summary>
/// Local-only legal document store and deterministic retrieval index.
/// Source files, metadata and extracted chunks remain under the current Windows user's LocalAppData.
/// </summary>
public sealed class LegalKnowledgeBaseService
{
    private const long MaximumFileBytes = 30 * 1024 * 1024;
    private const int MaximumChunkCharacters = 1400;
    private const int ChunkOverlapCharacters = 160;
    private const int MaximumSearchResults = 6;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };

    private static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
    {
        "از", "به", "در", "با", "برای", "که", "این", "آن", "را", "و", "یا", "اگر",
        "است", "هست", "شود", "شده", "کرد", "کن", "می", "من", "ما", "چه", "چگونه",
        "میشه", "می‌شود", "درباره", "مورد", "طبق", "بر اساس", "آیا"
    };

    private readonly string _rootPath;
    private readonly string _documentsPath;
    private readonly string _filesPath;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public LegalKnowledgeBaseService(string? rootPath = null)
    {
        _rootPath = rootPath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MoadianDesk", "LegalKnowledgeBase");
        _documentsPath = Path.Combine(_rootPath, "documents");
        _filesPath = Path.Combine(_rootPath, "files");
        Directory.CreateDirectory(_documentsPath);
        Directory.CreateDirectory(_filesPath);
    }

    public async Task<IReadOnlyList<LegalKnowledgeDocument>> GetDocumentsAsync(
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            return await LoadDocumentsAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<LegalKnowledgeImportResult> ImportAsync(
        string sourcePath,
        string? title = null,
        string? authority = null,
        string? referenceNumber = null,
        string? issueDateLabel = null,
        LegalDocumentValidity validity = LegalDocumentValidity.Unknown,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
            throw new FileNotFoundException("فایل انتخاب‌شده پیدا نشد.", sourcePath);

        var extension = Path.GetExtension(sourcePath).ToLowerInvariant();
        if (extension is not ".pdf" and not ".docx" and not ".xlsx" and not ".txt" and not ".md")
            throw new NotSupportedException("فقط فایل‌های PDF، Word، Excel، TXT و Markdown قابل افزودن هستند.");

        var fileInfo = new FileInfo(sourcePath);
        if (fileInfo.Length <= 0 || fileInfo.Length > MaximumFileBytes)
            throw new InvalidDataException("حجم فایل باید بیشتر از صفر و حداکثر ۳۰ مگابایت باشد.");

        await using var input = File.OpenRead(sourcePath);
        var hashBytes = await SHA256.HashDataAsync(input, cancellationToken);
        var contentHash = Convert.ToHexString(hashBytes);

        await _gate.WaitAsync(cancellationToken);
        try
        {
            var existing = (await LoadDocumentsAsync(cancellationToken))
                .FirstOrDefault(x => string.Equals(x.ContentHash, contentHash, StringComparison.OrdinalIgnoreCase));
            if (existing is not null)
                return new(existing, true);

            var id = Guid.NewGuid();
            var storedFileName = $"{id:N}{extension}";
            var storedPath = Path.Combine(_filesPath, storedFileName);
            File.Copy(sourcePath, storedPath, overwrite: false);

            IReadOnlyList<LegalKnowledgeChunk> chunks;
            try
            {
                chunks = await Task.Run(() => ExtractChunks(storedPath, extension), cancellationToken);
                if (chunks.Count == 0)
                    throw new InvalidDataException("از فایل متن قابل جست‌وجو استخراج نشد. اگر PDF اسکن‌شده است، ابتدا نسخه OCR‌شده آن را تهیه کن.");
            }
            catch
            {
                TryDelete(storedPath);
                throw;
            }

            var document = new LegalKnowledgeDocument(
                id,
                Path.GetFileName(sourcePath),
                storedFileName,
                string.IsNullOrWhiteSpace(title) ? Path.GetFileNameWithoutExtension(sourcePath) : title.Trim(),
                authority?.Trim() ?? string.Empty,
                referenceNumber?.Trim() ?? string.Empty,
                issueDateLabel?.Trim() ?? string.Empty,
                validity,
                contentHash,
                DateTimeOffset.UtcNow,
                chunks.Count);

            var storedRecord = new StoredDocumentRecord(document, chunks);
            await WriteRecordAsync(storedRecord, cancellationToken);
            return new(document, false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> UpdateMetadataAsync(
        Guid documentId,
        string title,
        string? authority,
        string? referenceNumber,
        string? issueDateLabel,
        LegalDocumentValidity validity,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(title))
            throw new ArgumentException("عنوان سند نباید خالی باشد.", nameof(title));

        await _gate.WaitAsync(cancellationToken);
        try
        {
            var path = GetRecordPath(documentId);
            if (!File.Exists(path)) return false;
            var record = await ReadRecordAsync(path, cancellationToken);
            if (record is null) return false;

            var updated = record.Document with
            {
                Title = title.Trim(),
                Authority = authority?.Trim() ?? string.Empty,
                ReferenceNumber = referenceNumber?.Trim() ?? string.Empty,
                IssueDateLabel = issueDateLabel?.Trim() ?? string.Empty,
                Validity = validity
            };
            await WriteRecordAsync(record with { Document = updated }, cancellationToken);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> DeleteAsync(Guid documentId, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var path = GetRecordPath(documentId);
            if (!File.Exists(path)) return false;
            var record = await ReadRecordAsync(path, cancellationToken);
            File.Delete(path);
            if (record is not null)
            {
                var storedFileName = record.Document.StoredFileName;
                if (string.Equals(storedFileName, Path.GetFileName(storedFileName), StringComparison.Ordinal))
                    TryDelete(Path.Combine(_filesPath, storedFileName));
            }
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<LegalKnowledgeMatch>> SearchAsync(
        string question,
        int maximumResults = MaximumSearchResults,
        CancellationToken cancellationToken = default)
    {
        var queryTerms = Tokenize(question);
        if (queryTerms.Count == 0) return [];

        await _gate.WaitAsync(cancellationToken);
        try
        {
            var records = await LoadRecordsAsync(cancellationToken);
            var matches = new List<LegalKnowledgeMatch>();
            var normalizedQuestion = Normalize(question);

            foreach (var record in records)
            {
                foreach (var chunk in record.Chunks)
                {
                    var normalizedChunk = Normalize(
                        $"{record.Document.Title} {record.Document.Authority} {record.Document.ReferenceNumber} {record.Document.IssueDateLabel} {chunk.Text}");
                    var matchedTerms = queryTerms.Where(term =>
                        normalizedChunk.Contains(term, StringComparison.Ordinal)).Distinct().ToList();
                    if (matchedTerms.Count == 0 || (queryTerms.Count >= 4 && matchedTerms.Count < 2))
                        continue;

                    var coverage = matchedTerms.Count / (double)queryTerms.Count;
                    var phraseBonus = normalizedQuestion.Length >= 8 &&
                        normalizedChunk.Contains(normalizedQuestion, StringComparison.Ordinal) ? 0.35 : 0;
                    var validityAdjustment = record.Document.Validity switch
                    {
                        LegalDocumentValidity.Active => 0.08,
                        LegalDocumentValidity.Amended => 0.02,
                        LegalDocumentValidity.Draft => -0.08,
                        LegalDocumentValidity.Repealed => -0.18,
                        _ => 0
                    };
                    var score = coverage + phraseBonus + validityAdjustment;
                    matches.Add(new(record.Document, chunk.Location, chunk.Text, score));
                }
            }

            return matches
                .OrderByDescending(x => x.Score)
                .ThenBy(x => x.Document.Validity == LegalDocumentValidity.Repealed ? 1 : 0)
                .Take(Math.Clamp(maximumResults, 1, 12))
                .ToList();
        }
        finally
        {
            _gate.Release();
        }
    }

    private IReadOnlyList<LegalKnowledgeChunk> ExtractChunks(string path, string extension)
    {
        var sections = extension switch
        {
            ".pdf" => ExtractPdf(path),
            ".docx" => ExtractDocx(path),
            ".xlsx" => ExtractXlsx(path),
            ".txt" or ".md" => ExtractText(path),
            _ => []
        };

        var chunks = new List<LegalKnowledgeChunk>();
        foreach (var section in sections)
        {
            var text = NormalizeWhitespace(section.Text);
            if (text.Length == 0) continue;

            var start = 0;
            while (start < text.Length)
            {
                var length = Math.Min(MaximumChunkCharacters, text.Length - start);
                var part = text.Substring(start, length).Trim();
                if (part.Length > 0)
                    chunks.Add(new LegalKnowledgeChunk(section.Location, part));
                if (start + length >= text.Length) break;
                start += Math.Max(1, length - ChunkOverlapCharacters);
            }
        }
        return chunks;
    }

    private static IReadOnlyList<ExtractedSection> ExtractPdf(string path)
    {
        var sections = new List<ExtractedSection>();
        using var document = PdfDocument.Open(path);
        for (var pageNumber = 1; pageNumber <= document.NumberOfPages; pageNumber++)
        {
            var page = document.GetPage(pageNumber);
            var pageText = ContentOrderTextExtractor.GetText(page);
            if (!string.IsNullOrWhiteSpace(pageText))
                sections.Add(new ExtractedSection($"صفحه {pageNumber}", pageText));
        }
        return sections;
    }

    private static IReadOnlyList<ExtractedSection> ExtractDocx(string path)
    {
        using var archive = ZipFile.OpenRead(path);
        var entry = archive.GetEntry("word/document.xml")
            ?? throw new InvalidDataException("ساختار فایل Word معتبر نیست.");
        using var stream = entry.Open();
        var xml = XDocument.Load(stream);
        XNamespace word = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        var paragraphs = xml.Descendants(word + "p")
            .Select(p => string.Concat(p.Descendants(word + "t").Select(t => t.Value)))
            .Where(text => !string.IsNullOrWhiteSpace(text))
            .ToList();

        return paragraphs.Select((text, index) =>
            new ExtractedSection($"پاراگراف {index + 1}", text)).ToList();
    }

    private static IReadOnlyList<ExtractedSection> ExtractXlsx(string path)
    {
        using var workbook = new XLWorkbook(path);
        var sections = new List<ExtractedSection>();
        foreach (var worksheet in workbook.Worksheets)
        {
            foreach (var row in worksheet.RowsUsed())
            {
                var values = row.CellsUsed()
                    .Select(cell => cell.GetFormattedString())
                    .Where(value => !string.IsNullOrWhiteSpace(value))
                    .ToList();
                if (values.Count == 0) continue;
                sections.Add(new ExtractedSection(
                    $"کاربرگ «{worksheet.Name}»، ردیف {row.RowNumber()}",
                    string.Join(" | ", values)));
            }
        }
        return sections;
    }

    private static IReadOnlyList<ExtractedSection> ExtractText(string path)
    {
        var text = File.ReadAllText(path, Encoding.UTF8);
        var pages = text.Split('\f');
        var sections = new List<ExtractedSection>();
        for (var page = 0; page < pages.Length; page++)
        {
            var paragraphs = pages[page].Split(
                new[] { "\r\n\r\n", "\n\n" },
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            for (var paragraph = 0; paragraph < paragraphs.Length; paragraph++)
            {
                var location = pages.Length > 1
                    ? $"صفحه {page + 1}، پاراگراف {paragraph + 1}"
                    : $"پاراگراف {paragraph + 1}";
                sections.Add(new ExtractedSection(location, paragraphs[paragraph]));
            }
        }
        return sections;
    }

    private async Task<IReadOnlyList<LegalKnowledgeDocument>> LoadDocumentsAsync(CancellationToken cancellationToken)
    {
        var records = await LoadRecordsAsync(cancellationToken);
        return records.Select(x => x.Document)
            .OrderByDescending(x => x.ImportedAtUtc)
            .ToList();
    }

    private async Task<IReadOnlyList<StoredDocumentRecord>> LoadRecordsAsync(CancellationToken cancellationToken)
    {
        var records = new List<StoredDocumentRecord>();
        foreach (var path in Directory.EnumerateFiles(_documentsPath, "*.json"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var record = await ReadRecordAsync(path, cancellationToken);
                if (record is not null) records.Add(record);
            }
            catch (JsonException)
            {
                // A damaged index entry is skipped; source files are not deleted automatically.
            }
        }
        return records;
    }

    private async Task<StoredDocumentRecord?> ReadRecordAsync(string path, CancellationToken cancellationToken)
    {
        var json = await File.ReadAllTextAsync(path, cancellationToken);
        return JsonSerializer.Deserialize<StoredDocumentRecord>(json, JsonOptions);
    }

    private async Task WriteRecordAsync(StoredDocumentRecord record, CancellationToken cancellationToken)
    {
        var path = GetRecordPath(record.Document.Id);
        var temporaryPath = path + ".tmp";
        var json = JsonSerializer.Serialize(record, JsonOptions);
        await File.WriteAllTextAsync(temporaryPath, json, Encoding.UTF8, cancellationToken);
        File.Move(temporaryPath, path, overwrite: true);
    }

    private string GetRecordPath(Guid id) => Path.Combine(_documentsPath, $"{id:N}.json");

    private static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var chars = value.Trim()
            .Replace('ي', 'ی').Replace('ك', 'ک')
            .Replace('ۀ', 'ه').Replace('ة', 'ه')
            .Replace('أ', 'ا').Replace('إ', 'ا')
            .Replace('‌', ' ').Replace('\u200c', ' ')
            .Replace('٠', '0').Replace('١', '1').Replace('٢', '2').Replace('٣', '3')
            .Replace('٤', '4').Replace('٥', '5').Replace('٦', '6').Replace('٧', '7')
            .Replace('٨', '8').Replace('٩', '9')
            .Replace('۰', '0').Replace('۱', '1').Replace('۲', '2').Replace('۳', '3')
            .Replace('۴', '4').Replace('۵', '5').Replace('۶', '6').Replace('۷', '7')
            .Replace('۸', '8').Replace('۹', '9');
        return Regex.Replace(chars.ToLowerInvariant(), @"[^\p{L}\p{Nd}]+", " ").Trim();
    }

    private static HashSet<string> Tokenize(string? value) =>
        Normalize(value).Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(term => term.Length > 1 && !StopWords.Contains(term))
            .ToHashSet(StringComparer.Ordinal);

    private static string NormalizeWhitespace(string value) =>
        Regex.Replace(value ?? string.Empty, @"\s+", " ").Trim();

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch { /* Best-effort cleanup; the source index remains authoritative. */ }
    }

    private sealed record ExtractedSection(string Location, string Text);
    private sealed record LegalKnowledgeChunk(string Location, string Text);
    private sealed record StoredDocumentRecord(LegalKnowledgeDocument Document, IReadOnlyList<LegalKnowledgeChunk> Chunks);
}


/// <summary>Explicit opt-in for sending short legal excerpts to the configured online model.</summary>
public static class LegalKnowledgeBasePrivacySettings
{
    private static readonly object Gate = new();
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MoadianDesk", "LegalKnowledgeBase", "privacy-settings.json");

    public static bool AllowOnlineSynthesis
    {
        get
        {
            lock (Gate)
            {
                try
                {
                    if (!File.Exists(SettingsPath)) return false;
                    var settings = JsonSerializer.Deserialize<PrivacySettings>(File.ReadAllText(SettingsPath));
                    return settings?.AllowOnlineSynthesis == true;
                }
                catch
                {
                    return false;
                }
            }
        }
        set
        {
            lock (Gate)
            {
                var directory = Path.GetDirectoryName(SettingsPath)!;
                Directory.CreateDirectory(directory);
                var temporaryPath = SettingsPath + ".tmp";
                File.WriteAllText(temporaryPath, JsonSerializer.Serialize(new PrivacySettings(value)));
                File.Move(temporaryPath, SettingsPath, overwrite: true);
            }
        }
    }

    private sealed record PrivacySettings(bool AllowOnlineSynthesis);
}
