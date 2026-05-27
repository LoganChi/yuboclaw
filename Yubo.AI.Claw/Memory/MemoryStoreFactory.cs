using Microsoft.EntityFrameworkCore;

namespace Yubo.AI.Claw;

/// <summary>
/// 根据 MemoryConfig.Provider 创建对应的 IMemoryStore 实例。
/// </summary>
public static class MemoryStoreFactory
{
    public static IMemoryStore Create(MemoryConfig config)
    {
        return config.Provider.ToLowerInvariant() switch
        {
            "memory" => new InMemoryStore(),
            "file" => new FileMemoryStore(config),
            "sqlite" => CreateSqliteStore(config),
            _ => throw new ArgumentException($"Unknown memory provider: {config.Provider}")
        };
    }

    public static IMemoryStore CreateInMemory() => new InMemoryStore();
    public static IMemoryStore CreateFile(string storagePath) =>
        new FileMemoryStore(new MemoryConfig { StoragePath = storagePath });

    /// <summary>创建 SQLite 存储。Schema 初始化由调用方负责（确保 WAL 在正确时机启用）。</summary>
    public static SqliteMemoryStore CreateSqliteStore(MemoryConfig config)
    {
        var factory = CreateDbContextFactory(config);
        return new SqliteMemoryStore(config, factory);
    }

    /// <summary>创建 IDbContextFactory（供 RolloutStore 等组件复用）。</summary>
    public static IDbContextFactory<ClawDbContext> CreateDbContextFactory(MemoryConfig config)
    {
        var connectionString = config.GetConnectionString();
        var dir = Path.GetDirectoryName(connectionString.Replace("Data Source=", "").Trim());
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var optionsBuilder = new DbContextOptionsBuilder<ClawDbContext>()
            .UseSqlite(connectionString, sqlite =>
            {
                // WAL 模式：允许并发读写，避免 "database is locked"
                sqlite.CommandTimeout(5);
            });

        return new DbContextFactory<ClawDbContext>(optionsBuilder.Options);
    }
}

/// <summary>
/// 简单的 IDbContextFactory 实现（不依赖 DI 容器）。
/// </summary>
file sealed class DbContextFactory<TContext>(DbContextOptions<TContext> options) : IDbContextFactory<TContext>
    where TContext : DbContext
{
    public TContext CreateDbContext() => (TContext)Activator.CreateInstance(typeof(TContext), options)!;
}
