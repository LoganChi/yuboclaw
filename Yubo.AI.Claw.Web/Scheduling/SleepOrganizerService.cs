using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Yubo.AI.Claw;
using Yubo.AI.Claw.Web;

namespace Yubo.AI.Claw.Web.Scheduling;

/// <summary>
/// 空闲时自动整理会话记忆的后台服务。
/// 检测所有会话空闲后，逐个生成结构化摘要并保存为 Memory Note。
/// </summary>
public sealed class SleepOrganizerService : IHostedService, IDisposable
{
    private readonly SessionManager _sessionManager;
    private readonly IMemoryStore _memoryStore;
    private readonly IChatClient _chatClient;
    private readonly RolloutStore _rolloutStore;
    private readonly SleepOrganizerConfig _config;
    private readonly IActiveTaskTracker? _taskTracker;
    private readonly SemaphoreSlim _concurrencyGate;
    private readonly SemaphoreSlim _pollLock = new(1, 1);
    private readonly HashSet<string> _organizingSessionIds = [];
    private readonly object _setLock = new();
    private DateTimeOffset _lastOrganizeTime = DateTimeOffset.MinValue;
    private static readonly TimeSpan MinOrganizeInterval = TimeSpan.FromHours(3);
    private Timer? _timer;
    private CancellationTokenSource? _cts;

    public SleepOrganizerService(
        SessionManager sessionManager,
        IMemoryStore memoryStore,
        IChatClient chatClient,
        RolloutStore rolloutStore,
        SleepOrganizerConfig config,
        IActiveTaskTracker? taskTracker = null)
    {
        _sessionManager = sessionManager;
        _memoryStore = memoryStore;
        _chatClient = chatClient;
        _rolloutStore = rolloutStore;
        _config = config;
        _taskTracker = taskTracker;
        _concurrencyGate = new SemaphoreSlim(config.MaxConcurrentOrganizing, config.MaxConcurrentOrganizing);
    }

    public Task StartAsync(CancellationToken ct)
    {
        if (!_config.Enabled)
            return Task.CompletedTask;

        _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _timer = new Timer(OnTimerTick, null,
            TimeSpan.FromSeconds(_config.PollIntervalSeconds),
            Timeout.InfiniteTimeSpan);

        Console.WriteLine("[SleepOrganizer] 服务已启动");
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken ct)
    {
        _timer?.Dispose();
        _timer = null;
        _cts?.Cancel();
        Console.WriteLine("[SleepOrganizer] 服务已停止");
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        _timer?.Dispose();
        _cts?.Dispose();
        _concurrencyGate.Dispose();
        _pollLock.Dispose();
    }

    // ── 轮询入口 ───────────────────────────────────────────

    private void OnTimerTick(object? state)
    {
        if (_cts is null) return;
        _ = PollAsync(_cts.Token);
    }

    private async Task PollAsync(CancellationToken ct)
    {
        if (!await _pollLock.WaitAsync(0, ct))
            return; // 上一轮还在运行

        try
        {
            await RunAsync(ct);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[SleepOrganizer] 轮询异常: {ex.Message}");
        }
        finally
        {
            _pollLock.Release();
            RescheduleTimer();
        }
    }

    private void RescheduleTimer()
    {
        try
        {
            _timer?.Change(TimeSpan.FromSeconds(_config.PollIntervalSeconds), Timeout.InfiniteTimeSpan);
        }
        catch (ObjectDisposedException) { }
    }

    // ── 核心逻辑 ───────────────────────────────────────────

    private async Task RunAsync(CancellationToken ct)
    {
        // 0. 节流：距上次整理不足 3 小时直接跳过，无论是否空闲
        if (DateTimeOffset.UtcNow - _lastOrganizeTime < MinOrganizeInterval)
            return;

        // 1. 检测系统是否空闲
        var isIdle = await IsSystemIdleAsync(ct);
        if (!isIdle)
            return;

        Console.WriteLine("[SleepOrganizer] 检测到系统空闲，开始整理...");

        // 2. 获取所有空闲会话
        var allIds = await _sessionManager.ListAllSessionIdsAsync(ct);
        var idleSessionIds = new List<string>();

        foreach (var id in allIds)
        {
            var session = await _sessionManager.TryLoadAsync(id, ct);
            if (session is null) continue;

            var idleTime = DateTimeOffset.UtcNow - session.LastActivityTime;
            if (idleTime > TimeSpan.FromMinutes(_config.IdleThresholdMinutes))
                idleSessionIds.Add(id);
        }

        if (idleSessionIds.Count == 0)
            return;

        // 3. 限流整理
        var toProcess = idleSessionIds.Take(_config.MaxSessionsPerRun).ToList();
        var tasks = new List<Task<bool>>();

        foreach (var sessionId in toProcess)
        {
            if (!await _concurrencyGate.WaitAsync(0, ct))
                break;

            bool shouldOrganize;
            lock (_setLock)
            {
                shouldOrganize = !_organizingSessionIds.Contains(sessionId);
                if (shouldOrganize)
                    _organizingSessionIds.Add(sessionId);
            }

            if (!shouldOrganize)
            {
                _concurrencyGate.Release();
                continue;
            }

            tasks.Add(OrganizeSessionAsync(sessionId, ct));
        }

        if (tasks.Count > 0)
            await Task.WhenAll(tasks);

        var newSummaries = tasks.Count(t => t.IsCompletedSuccessfully && t.Result);
        Console.WriteLine($"[SleepOrganizer] Session摘要批次完成，处理 {tasks.Count} 个会话，新增 {newSummaries} 个摘要");

        // 4. Phase 2 & 3: 仅在有新摘要时执行
        if (newSummaries > 0)
        {
            // Phase 2: 跨会话知识整合
            try
            {
                var integrator = new KnowledgeIntegrator(_chatClient, _memoryStore);
                await integrator.IntegrateAsync(ct);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SleepOrganizer] 知识整合异常: {ex.Message}");
            }
        }

        // Phase 3: 记忆生命周期管理（始终执行，清理+索引）
        try
        {
            var memoryManager = new MemoryManager(_memoryStore);
            await memoryManager.MaintainAsync(ct);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[SleepOrganizer] 记忆管理异常: {ex.Message}");
        }

        Console.WriteLine("[SleepOrganizer] 整理批次全部完成");
        _lastOrganizeTime = DateTimeOffset.UtcNow;
    }

    // ── 空闲检测 ───────────────────────────────────────────

    private async Task<bool> IsSystemIdleAsync(CancellationToken ct)
    {
        try
        {
            // 优先检查全局任务跟踪器：任何长任务在跑都视为非空闲
            if (_taskTracker is { IsBusy: true })
                return false;

            var factory = _rolloutStore.GetDbContextFactory();
            await using var db = await factory.CreateDbContextAsync(ct);

            var cutoff = (DateTimeOffset.UtcNow - TimeSpan.FromMinutes(_config.IdleThresholdMinutes))
                .ToUnixTimeMilliseconds();

            var activeCount = await db.Sessions
                .CountAsync(s => s.LastActivityTime > cutoff, ct);

            return activeCount == 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[SleepOrganizer] 空闲检测异常: {ex.Message}");
            return false;
        }
    }

    // ── 单会话整理 ─────────────────────────────────────────

    private async Task<bool> OrganizeSessionAsync(string sessionId, CancellationToken globalCt)
    {
        try
        {
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(globalCt);
            linkedCts.CancelAfter(TimeSpan.FromMinutes(10));
            var ct = linkedCts.Token;

            var session = await _sessionManager.TryLoadAsync(sessionId, ct);
            if (session is null)
                return false;

            // 再次确认空闲（防止整理期间用户回来）
            var idleTime = DateTimeOffset.UtcNow - session.LastActivityTime;
            if (idleTime < TimeSpan.FromMinutes(_config.IdleThresholdMinutes))
            {
                Console.WriteLine($"[SleepOrganizer] 会话 {sessionId} 已恢复活跃，跳过");
                return false;
            }

            // Phase 1: Session Summary
            var summarizer = new SessionSummarizer(_chatClient, _memoryStore);
            return await summarizer.SummarizeAsync(session, _config.MinSessionTurns, ct);
        }
        catch (OperationCanceledException)
        {
            Console.WriteLine($"[SleepOrganizer] 整理超时: {sessionId}");
            return false;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[SleepOrganizer] 整理失败 {sessionId}: {ex.Message}");
            return false;
        }
        finally
        {
            lock (_setLock) _organizingSessionIds.Remove(sessionId);
            _concurrencyGate.Release();
        }
    }
}
