namespace Yubo.AI.Claw;

/// <summary>
/// 统一任务注册中心。所有类型的任务（Todo / Delegation / Process）
/// 注册到此中心，提供查询、过滤、终止操作。
/// 终止操作通过注册的 kill callback 委派到具体后端。
/// </summary>
public sealed class TaskRegistry
{
    private readonly Dictionary<string, RegisteredTask> _tasks = new(StringComparer.Ordinal);
    private readonly object _lock = new();

    public AgentTaskState Register(
        AgentTaskState state,
        Func<string, CancellationToken, ValueTask<bool>>? killCallback = null)
    {
        lock (_lock)
        {
            _tasks[state.Id] = new RegisteredTask(state, killCallback);
            return state;
        }
    }

    public AgentTaskState? Find(string taskId)
    {
        lock (_lock)
            return _tasks.TryGetValue(taskId, out var rt) ? rt.State : null;
    }

    public IReadOnlyList<AgentTaskState> ListByOwner(string ownerId)
    {
        lock (_lock)
        {
            return _tasks.Values
                .Where(rt => rt.State.OwnerId == ownerId)
                .Select(rt => rt.State)
                .ToArray();
        }
    }

    public IReadOnlyList<AgentTaskState> ListAll(TaskType? filterType = null)
    {
        lock (_lock)
        {
            var query = _tasks.Values.Select(rt => rt.State);
            if (filterType.HasValue)
                query = query.Where(s => s.Type == filterType.Value);
            return query.ToArray();
        }
    }

    public bool UpdateStatus(string taskId, TaskStatus newStatus)
    {
        lock (_lock)
        {
            if (!_tasks.TryGetValue(taskId, out var rt))
                return false;
            rt.State.Status = newStatus;
            rt.State.UpdatedAtUtc = DateTimeOffset.UtcNow;
            return true;
        }
    }

    public bool SetOutput(string taskId, string output)
    {
        lock (_lock)
        {
            if (!_tasks.TryGetValue(taskId, out var rt))
                return false;
            rt.State.Output = output;
            rt.State.UpdatedAtUtc = DateTimeOffset.UtcNow;
            return true;
        }
    }

    public async ValueTask<bool> KillAsync(string taskId, CancellationToken ct)
    {
        RegisteredTask rt;
        lock (_lock)
        {
            if (!_tasks.TryGetValue(taskId, out rt!))
                return false;
        }

        if (rt.KillCallback is not null)
        {
            var killed = await rt.KillCallback(taskId, ct);
            if (killed)
            {
                lock (_lock)
                {
                    rt.State.Status = TaskStatus.Killed;
                    rt.State.UpdatedAtUtc = DateTimeOffset.UtcNow;
                }
            }
            return killed;
        }

        lock (_lock)
        {
            rt.State.Status = TaskStatus.Killed;
            rt.State.UpdatedAtUtc = DateTimeOffset.UtcNow;
        }
        return true;
    }

    public bool Remove(string taskId)
    {
        lock (_lock)
            return _tasks.Remove(taskId);
    }

    private sealed class RegisteredTask(
        AgentTaskState state,
        Func<string, CancellationToken, ValueTask<bool>>? killCallback)
    {
        public AgentTaskState State { get; } = state;
        public Func<string, CancellationToken, ValueTask<bool>>? KillCallback { get; } = killCallback;
    }
}
