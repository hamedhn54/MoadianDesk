using Microsoft.EntityFrameworkCore;

namespace MoadianDesk.Data;

public static class MoadianDatabase
{
    public const string DatabaseFileName = "moadian-desk.db";

    public static string GetDefaultDatabasePath()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "MoadianDesk", DatabaseFileName);
    }

    public static MoadianDbContext CreateContext(string? databasePath = null)
    {
        var path = databasePath ?? GetDefaultDatabasePath();
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
        var connectionString = "Data Source=" + path + ";Foreign Keys=True";
        var options = new DbContextOptionsBuilder<MoadianDbContext>().UseSqlite(connectionString).Options;
        return new MoadianDbContext(options);
    }
}
