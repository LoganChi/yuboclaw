using System.Text;
using System.Text.Json;
using Yubo.AI.Claw;

namespace Yubo.AI.Claw.Web;

/// <summary>
/// 后台调度服务。每 N 秒轮询一次，检测到期任务并触发 AI 执行。
/// 执行结果通过飞书云文档记录。
/// </summary>
public sealed class SchedulerService : IHostedService, IDisposable
{
    private readonly ScheduledTaskStore _store;
    private readonly SessionManager _sessionManager;
    private readonly TurnContextRuntimeFactory _runtimeFactory;
    private readonly FeishuCliTool? _feishuCli;
    private readonly TaskRegistry _taskRegistry;
    private readonly SemaphoreSlim _concurrencyGate;
    private readonly TimeSpan _pollInterval;
    private readonly HashSet<string> _runningTaskIds = new(StringComparer.Ordinal);
    private readonly object _runningLock = new();
    private readonly SemaphoreSlim _pollLock = new(1, 1); // 防止 Timer 并发回调
    private Timer? _timer;
    private CancellationTokenSource? _cts;

    public SchedulerService(
        ScheduledTaskStore store,
        SessionManager sessionManager,
        TurnContextRuntimeFactory runtimeFactory,
        FeishuCliTool? feishuCli,
        TaskRegistry taskRegistry,
        int maxConcurrent = 3,
        int pollIntervalSeconds = 10)
    {
        _store = store;
        _sessionManager = sessionManager;
        _runtimeFactory = runtimeFactory;
        _feishuCli = feishuCli;
        _taskRegistry = taskRegistry;
        _concurrencyGate = new SemaphoreSlim(maxConcurrent, maxConcurrent);
        _pollInterval = TimeSpan.FromSeconds(Math.Max(pollIntervalSeconds, 1));
    }

    public Task StartAsync(CancellationToken ct)
    {
        _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Console.WriteLine("[SchedulerService] 定时任务调度器已启动");

        // 单次触发模式：执行完后重新调度，避免并发回调
        _timer = new Timer(OnTimerTick, null, _pollInterval, Timeout.InfiniteTimeSpan);

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken ct)
    {
        _timer?.Dispose();
        _timer = null;
        _cts?.Cancel();
        Console.WriteLine("[SchedulerService] 定时任务调度器已停止");
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        _timer?.Dispose();
        _cts?.Dispose();
        _concurrencyGate.Dispose();
        _pollLock.Dispose();
    }

    /// <summary>手动触发一个任务（API 调用时使用）</summary>
    public async Task<string> TriggerAsync(string taskId, CancellationToken ct)
    {
        var task = await _store.LoadAsync(taskId, ct);
        if (task is null)
            return $"Task '{taskId}' not found.";

        lock (_runningLock)
        {
            if (_runningTaskIds.Contains(task.Id))
                return $"Task '{task.Name}' is already running.";
            _runningTaskIds.Add(task.Id);
        }

        if (!await _concurrencyGate.WaitAsync(0, ct))
        {
            lock (_runningLock) _runningTaskIds.Remove(task.Id);
            return $"Concurrency limit reached, cannot trigger '{task.Name}' right now.";
        }

        // fire-and-forget，信号量在 finally 中释放
        _ = ExecuteTaskCoreAsync(task, ct);
        return $"Task '{task.Name}' triggered successfully.";
    }

    private void OnTimerTick(object? state)
    {
        if (_cts is null) return;
        _ = PollAsync(_cts.Token);
    }

    private async Task PollAsync(CancellationToken ct)
    {
        // 防止并发：如果上一轮还没结束，跳过本轮
        if (!await _pollLock.WaitAsync(0, ct))
            return;

        try
        {
            await RecoverAndScheduleAsync(ct);
        }
        finally
        {
            _pollLock.Release();

            // 重新调度下一次 Timer（单次触发模式）
            try { _timer?.Change(_pollInterval, Timeout.InfiniteTimeSpan); }
            catch (ObjectDisposedException) { }
        }
    }

    private async Task RecoverAndScheduleAsync(CancellationToken ct)
    {
        try
        {
            var tasks = await _store.ListEnabledAsync(ct);
            var now = DateTimeOffset.UtcNow;

            foreach (var task in tasks)
            {
                if (task.NextRunAt is null)
                {
                    task.NextRunAt = task.Schedule.CalculateNextRun(now);
                    await _store.SaveAsync(task, ct);
                }

                if (task.NextRunAt > now)
                    continue;

                lock (_runningLock)
                {
                    if (_runningTaskIds.Contains(task.Id))
                        continue;
                    _runningTaskIds.Add(task.Id);
                }

                if (!await _concurrencyGate.WaitAsync(0, ct))
                {
                    lock (_runningLock) _runningTaskIds.Remove(task.Id);
                    continue;
                }

                // 注意：不在这里更新 NextRunAt，等任务执行完再更新
                // 这样如果任务失败，下次轮询会重试

                var capturedTask = task;
                _ = ExecuteTaskCoreAsync(capturedTask, ct);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Console.WriteLine($"[SchedulerService] 调度循环异常: {ex}");
        }
    }

    private async Task ExecuteTaskCoreAsync(ScheduledTask task, CancellationToken globalCt)
    {
        try
        {
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(globalCt);
            linkedCts.CancelAfter(TimeSpan.FromMinutes(10));
            var ct = linkedCts.Token;

            var runId = $"sched_{task.Id}_{DateTimeOffset.UtcNow:yyyyMMddHHmmss}";
            Console.WriteLine($"[SchedulerService] 开始执行任务: {task.Name} (run: {runId})");

            _taskRegistry.Register(new AgentTaskState
            {
                Id = runId,
                Type = TaskType.Scheduled,
                Status = TaskStatus.Running,
                OwnerId = task.SessionId,
                Label = task.Name,
                Description = task.Prompt
            });

            var session = await _sessionManager.GetOrCreateAsync(
                task.SessionId, "scheduled", task.CreatedBy, ct);

            var executionMessage = BuildExecutionMessage(task);

            var execution = await _runtimeFactory.CreateAsync(session, executionMessage, null, ct);
            var result = await execution.Runtime.RunAsync(
                session, executionMessage, ct,
                approvalCallback: (_, _, _) => new ValueTask<bool>(true));

            // 追加结果到飞书文档
            if (task.FeishuDocId is not null && _feishuCli is not null)
            {
                try
                {
                    var docContent = FormatRunResult(task, result);
                    var updateArgs = JsonSerializer.Serialize(new
                    {
                        action = "update_doc",
                        document_id = task.FeishuDocId,
                        content = docContent
                    });
                    await _feishuCli.ExecuteAsync(updateArgs, ct);
                }
                catch (Exception docEx)
                {
                    Console.WriteLine($"[SchedulerService] 更新飞书文档失败: {docEx}");
                }
            }

            // 任务成功：更新状态 + 计算下次执行时间
            task.LastRunAt = DateTimeOffset.UtcNow;
            task.LastOutput = Truncate(result, 2000);
            task.LastError = null;
            task.RunCount++;
            task.NextRunAt = task.Schedule.CalculateNextRun(task.LastRunAt.Value);
            await _store.SaveAsync(task, ct);
            await _sessionManager.SaveAsync(session, ct);

            _taskRegistry.UpdateStatus(runId, TaskStatus.Completed);
            _taskRegistry.SetOutput(runId, Truncate(result, 1000));

            Console.WriteLine($"[SchedulerService] 任务执行完成: {task.Name} (run: {runId})");
        }
        catch (OperationCanceledException) when (globalCt.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Console.WriteLine($"[SchedulerService] 任务执行失败: {task.Name} - {ex}");

            try
            {
                task.LastError = ex.Message;
                // 失败时不更新 NextRunAt，下次轮询会重试
                // 但为了防止高频失败，把 NextRunAt 推后一段时间
                task.NextRunAt = DateTimeOffset.UtcNow.AddMinutes(5);
                await _store.SaveAsync(task, CancellationToken.None);
            }
            catch { }
        }
        finally
        {
            lock (_runningLock) _runningTaskIds.Remove(task.Id);
            _concurrencyGate.Release();
        }
    }

    private static string BuildExecutionMessage(ScheduledTask task)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"[定时任务: {task.Name}]");
        sb.AppendLine($"执行指令: {task.Prompt}");

        if (task.RunCount > 0 && task.LastRunAt.HasValue)
            sb.AppendLine($"这是第 {task.RunCount + 1} 次执行。上次执行时间: {task.LastRunAt.Value:yyyy-MM-dd HH:mm}。");

        sb.AppendLine();
        sb.AppendLine("请执行上述指令。完成后给出简洁的执行结果摘要。");

        if (task.FeishuDocId is not null)
            sb.AppendLine("（执行结果将自动记录到关联的飞书云文档中，你无需手动操作文档。）");

        return sb.ToString();
    }

    private static string FormatRunResult(ScheduledTask task, string result)
    {
        var now = DateTimeOffset.Now;
        var sb = new StringBuilder();
        sb.AppendLine($"## {now:yyyy-MM-dd HH:mm} 第{task.RunCount + 1}次执行");
        sb.AppendLine();
        sb.AppendLine("**状态**: 成功");
        sb.AppendLine();
        sb.AppendLine("### 执行指令");
        sb.AppendLine(task.Prompt);
        sb.AppendLine();
        sb.AppendLine("### 结果摘要");
        sb.AppendLine(result.Length > 4000 ? result[..4000] + "\n\n...(内容过长已截断)" : result);
        sb.AppendLine();
        sb.AppendLine("---");
        sb.AppendLine();
        return sb.ToString();
    }

    private static string Truncate(string value, int maxLength)
        => value.Length <= maxLength ? value : value[..maxLength] + "...(truncated)";
}
