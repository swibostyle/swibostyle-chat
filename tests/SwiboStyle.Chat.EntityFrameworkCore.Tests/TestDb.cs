using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace SwiboStyle.Chat.EntityFrameworkCore.Tests;

internal sealed class TestDbContext(DbContextOptions<TestDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyChatModel();
}

/// <summary>メモリ上の SQLite に部品の表を作る。接続を閉じると消える。</summary>
internal sealed class TestDb : IDisposable
{
    private readonly SqliteConnection connection = new("Data Source=:memory:");

    public TestDb()
    {
        connection.Open();
        using var db = NewContext();
        db.Database.EnsureCreated();
    }

    public TestDbContext NewContext() =>
        new(new DbContextOptionsBuilder<TestDbContext>().UseSqlite(connection).Options);

    public void Dispose() => connection.Dispose();
}
