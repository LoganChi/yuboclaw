namespace Yubo.AI.Claw.Tests;

public class SkillWatcherTests : IAsyncLifetime
{
    private string _tempDir = null!;
    private SkillWatcher _watcher = null!;
    private List<string> _reloadLog = null!;

    public ValueTask InitializeAsync()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"skill-watch-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _reloadLog = [];
        _watcher = new SkillWatcher(_tempDir, null, () =>
        {
            var skills = SkillLoader.LoadFromDirectory(_tempDir);
            _reloadLog.Add(string.Join(",", skills.Select(s => s.Name)));
            return skills;
        });
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        _watcher.Dispose();
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, true);
        return ValueTask.CompletedTask;
    }

    // ── 热重载：新增 SKILL.md 触发回调 ─────────────────────

    [Fact]
    public async Task SkillWatcher_NewSkillFile_TriggersReload()
    {
        _watcher.Start();
        await Task.Delay(200); // 等待 watcher 就绪

        // 创建新 skill
        var skillDir = Path.Combine(_tempDir, "new-skill");
        Directory.CreateDirectory(skillDir);
        File.WriteAllText(Path.Combine(skillDir, "SKILL.md"), """
            ---
            name: new-skill
            description: A new skill
            ---
            New instructions.
            """);

        // 等待防抖 + 回调
        await Task.Delay(800);

        Assert.NotEmpty(_reloadLog);
        Assert.Contains("new-skill", _reloadLog[^1]);
    }

    // ── 热重载：修改 SKILL.md 触发回调 ─────────────────────

    [Fact]
    public async Task SkillWatcher_ModifiedSkillFile_TriggersReload()
    {
        var skillDir = Path.Combine(_tempDir, "existing");
        Directory.CreateDirectory(skillDir);
        File.WriteAllText(Path.Combine(skillDir, "SKILL.md"), """
            ---
            name: existing
            description: Old description
            ---
            Old instructions.
            """);

        _watcher.Start();
        await Task.Delay(200);

        // 修改 skill
        File.WriteAllText(Path.Combine(skillDir, "SKILL.md"), """
            ---
            name: existing
            description: New description
            ---
            New instructions.
            """);

        await Task.Delay(800);

        Assert.NotEmpty(_reloadLog);
    }

    // ── 热重载：删除 SKILL.md 触发回调 ─────────────────────

    [Fact]
    public async Task SkillWatcher_DeletedSkillFile_TriggersReload()
    {
        var skillDir = Path.Combine(_tempDir, "to-delete");
        Directory.CreateDirectory(skillDir);
        File.WriteAllText(Path.Combine(skillDir, "SKILL.md"), """
            ---
            name: to-delete
            description: Will be deleted
            ---
            Soon gone.
            """);

        _watcher.Start();
        await Task.Delay(200);

        File.Delete(Path.Combine(skillDir, "SKILL.md"));

        await Task.Delay(800);

        Assert.NotEmpty(_reloadLog);
    }

    // ── 热重载：防抖验证 ──────────────────────────────────

    [Fact]
    public async Task SkillWatcher_RapidChanges_Debounced()
    {
        var skillDir = Path.Combine(_tempDir, "rapid");
        Directory.CreateDirectory(skillDir);

        _watcher.Start();
        await Task.Delay(200);

        // 快速连续修改 5 次
        for (var i = 0; i < 5; i++)
        {
            File.WriteAllText(Path.Combine(skillDir, "SKILL.md"), $"""
                ---
                name: rapid
                description: Version {i}
                ---
                Content v{i}.
                """);
            await Task.Delay(50);
        }

        await Task.Delay(1000);

        // 防抖应该把 5 次变更合并，reload 次数远少于 5
        Assert.True(_reloadLog.Count <= 3,
            $"Expected at most 3 reloads after debounce, got {_reloadLog.Count}");
    }

    // ── 热重载：Dispose 后不再触发 ────────────────────────

    [Fact]
    public async Task SkillWatcher_AfterDispose_NoMoreReloads()
    {
        _watcher.Start();
        await Task.Delay(200);

        _watcher.Dispose();

        var skillDir = Path.Combine(_tempDir, "after-dispose");
        Directory.CreateDirectory(skillDir);
        File.WriteAllText(Path.Combine(skillDir, "SKILL.md"), """
            ---
            name: after-dispose
            description: Should not trigger
            ---
            No reload.
            """);

        await Task.Delay(800);

        // dispose 后的变更不应该触发任何 reload
        Assert.DoesNotContain("after-dispose", string.Join(",", _reloadLog));
    }
}
