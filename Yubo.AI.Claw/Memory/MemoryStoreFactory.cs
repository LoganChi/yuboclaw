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
            _ => throw new ArgumentException($"Unknown memory provider: {config.Provider}")
        };
    }

    public static IMemoryStore CreateInMemory() => new InMemoryStore();
    public static IMemoryStore CreateFile(string storagePath) =>
        new FileMemoryStore(new MemoryConfig { StoragePath = storagePath });
}
