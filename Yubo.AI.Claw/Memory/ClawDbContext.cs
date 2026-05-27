using Microsoft.EntityFrameworkCore;

namespace Yubo.AI.Claw;

/// <summary>
/// EF Core DbContext for Claw persistence layer。
/// 3 个表：sessions、rollout_events、notes。
/// 初始化时自动启用 WAL 模式 + busy_timeout 以支持并发读写。
/// </summary>
public class ClawDbContext : DbContext
{
    public DbSet<SessionRow> Sessions => Set<SessionRow>();
    public DbSet<RolloutEventRow> RolloutEvents => Set<RolloutEventRow>();
    public DbSet<NoteRow> Notes => Set<NoteRow>();

    public ClawDbContext(DbContextOptions<ClawDbContext> options) : base(options) { }

    protected override void OnModelCreating(ModelBuilder mb)
    {
        mb.Entity<SessionRow>(e =>
        {
            e.HasKey(s => s.Id);
            e.Property(s => s.HistoryJson).HasColumnType("TEXT");
            e.Property(s => s.ChannelId).IsRequired();
            e.Property(s => s.SenderId).IsRequired();
        });

        mb.Entity<RolloutEventRow>(e =>
        {
            e.HasKey(r => r.Id);
            e.HasIndex(r => new { r.SessionId, r.Seq });
            e.Property(r => r.PayloadJson).HasColumnType("TEXT");
            e.Property(r => r.SessionId).IsRequired();
            e.Property(r => r.Type).IsRequired();
        });

        mb.Entity<NoteRow>(e =>
        {
            e.HasKey(n => n.Key);
            e.Property(n => n.Content).HasColumnType("TEXT");
        });
    }

    /// <summary>
    /// 初始化 SQLite PRAGMA：WAL 模式（并发读写） + busy_timeout（避免锁超时）。
    /// 在 EnsureCreatedAsync 之后调用一次即可。
    /// </summary>
    public async Task EnableWalModeAsync(CancellationToken ct)
    {
        await Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL", ct);
        await Database.ExecuteSqlRawAsync("PRAGMA busy_timeout=5000", ct);
    }
}
