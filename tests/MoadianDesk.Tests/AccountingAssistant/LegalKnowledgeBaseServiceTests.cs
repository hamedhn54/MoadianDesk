using MoadianDesk.Services.AccountingAssistant;
using Xunit;

namespace MoadianDesk.Tests.AccountingAssistant;

public sealed class LegalKnowledgeBaseServiceTests
{
    [Fact]
    public async Task Imports_searches_updates_and_deletes_local_text_source()
    {
        var root = Path.Combine(Path.GetTempPath(), "MoadianDesk-LegalKnowledgeTests", Guid.NewGuid().ToString("N"));
        var source = Path.Combine(root, "circular.txt");
        var index = Path.Combine(root, "index");
        Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(source,
            "طبق دستورالعمل سامانه مؤدیان، مهلت ارسال صورتحساب فروش باید بر اساس تاریخ صدور و مقررات معتبر بررسی شود.\n\n" +
            "در صورت اصلاح یا لغو بخشنامه، نسخه و تاریخ اصلاحیه باید کنترل شود.");

        try
        {
            var service = new LegalKnowledgeBaseService(index);
            var imported = await service.ImportAsync(
                source,
                "دستورالعمل آزمایشی",
                "سازمان امور مالیاتی",
                "شماره ۱۲۳",
                "۱۴۰۵/۰۱/۰۱",
                LegalDocumentValidity.Active);

            Assert.False(imported.AlreadyImported);
            Assert.Equal(2, imported.Document.ChunkCount);

            var matches = await service.SearchAsync("مهلت ارسال صورتحساب فروش");
            Assert.NotEmpty(matches);
            Assert.Contains(matches, x => x.Text.Contains("مهلت ارسال صورتحساب", StringComparison.Ordinal));
            Assert.Equal("شماره ۱۲۳", matches[0].Document.ReferenceNumber);
            Assert.NotEmpty(await service.SearchAsync("شماره ۱۲۳"));
            Assert.Empty(await service.SearchAsync("قانون کار و بیمه"));

            var duplicate = await service.ImportAsync(source);
            Assert.True(duplicate.AlreadyImported);
            Assert.Equal(imported.Document.Id, duplicate.Document.Id);

            var updated = await service.UpdateMetadataAsync(
                imported.Document.Id,
                "دستورالعمل اصلاح‌شده",
                "مرجع آزمایشی",
                "شماره ۱۲۴",
                "۱۴۰۵/۰۲/۰۱",
                LegalDocumentValidity.Repealed);
            Assert.True(updated);

            var documents = await service.GetDocumentsAsync();
            Assert.Single(documents);
            Assert.Equal("دستورالعمل اصلاح‌شده", documents[0].Title);
            Assert.Equal(LegalDocumentValidity.Repealed, documents[0].Validity);

            Assert.True(await service.DeleteAsync(imported.Document.Id));
            Assert.Empty(await service.GetDocumentsAsync());
            Assert.True(File.Exists(source));
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Rejects_unsupported_file_extensions()
    {
        var root = Path.Combine(Path.GetTempPath(), "MoadianDesk-LegalKnowledgeTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var source = Path.Combine(root, "script.exe");
        await File.WriteAllTextAsync(source, "not a legal document");

        try
        {
            var service = new LegalKnowledgeBaseService(Path.Combine(root, "index"));
            await Assert.ThrowsAsync<NotSupportedException>(() => service.ImportAsync(source));
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }
}
