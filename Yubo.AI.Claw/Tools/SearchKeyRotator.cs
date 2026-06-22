namespace Yubo.AI.Claw;

/// <summary>
/// 单个搜索 key 的运行时状态。
/// </summary>
internal enum KeyState
{
    Available,
    Cooldown,
    Invalid,
    QuotaExhausted,
}

/// <summary>
/// 搜索 key 轮询器：round-robin + 429 冷却 + 401/403 永久摘除 + 402 月度配额隔离。
/// 线程安全。状态仅内存，进程重启清零（单用户场景可接受）。
/// </summary>
internal sealed class SearchKeyRotator
{
    private readonly TimeSpan _defaultCooldown;
    private readonly object _gate = new();
    private readonly Dictionary<string, KeyStatus> _status = new(StringComparer.Ordinal);
    private int _robinIndex;

    internal SearchKeyRotator(int cooldownSeconds)
    {
        if (cooldownSeconds <= 0) cooldownSeconds = 60;
        _defaultCooldown = TimeSpan.FromSeconds(cooldownSeconds);
    }

    /// <summary>
    /// 从 keys 中按 round-robin 取一个可用 key。
    /// 全部不可用时返回 null，state 输出最后一个被检查到的状态（便于诊断）。
    /// </summary>
    internal string? TryAcquire(IReadOnlyList<string> keys, out KeyState state)
    {
        if (keys.Count == 0)
        {
            state = KeyState.Available;
            return null;
        }

        lock (_gate)
        {
            SweepStaleNoLock();

            KeyState lastState = KeyState.Available;
            for (int i = 0; i < keys.Count; i++)
            {
                var idx = (_robinIndex + i) % keys.Count;
                var key = keys[idx];
                var s = GetStatusNoLock(key);
                lastState = s.State;
                if (s.State == KeyState.Available)
                {
                    _robinIndex = (idx + 1) % keys.Count;
                    state = s.State;
                    return key;
                }
            }

            state = lastState;
            return null;
        }
    }

    internal void ReportSuccess(string key)
    {
        lock (_gate)
        {
            if (_status.TryGetValue(key, out var s))
            {
                // 仅在非 Invalid / QuotaExhausted 时复位
                // （成功本身就意味着不是这两种状态，但保险起见）
                if (s.State == KeyState.Cooldown)
                {
                    s.State = KeyState.Available;
                    s.UntilUtc = DateTime.MinValue;
                }
            }
        }
    }

    internal void ReportRateLimited(string key, TimeSpan? retryAfter)
    {
        var cooldown = retryAfter is { } ra && ra > TimeSpan.Zero ? ra : _defaultCooldown;
        lock (_gate)
        {
            var s = GetStatusNoLock(key);
            s.State = KeyState.Cooldown;
            s.UntilUtc = DateTime.UtcNow + cooldown;
        }
    }

    internal void ReportInvalid(string key)
    {
        lock (_gate)
        {
            var s = GetStatusNoLock(key);
            s.State = KeyState.Invalid;
            s.UntilUtc = DateTime.MaxValue;
        }
    }

    internal void ReportQuotaExhausted(string key)
    {
        var until = NextMonthStartUtc(DateTime.UtcNow);
        lock (_gate)
        {
            var s = GetStatusNoLock(key);
            s.State = KeyState.QuotaExhausted;
            s.UntilUtc = until;
        }
    }

    /// <summary>
    /// 内部使用：诊断或测试，观察某 key 当前状态（不计入轮询）。
    /// </summary>
    internal KeyState PeekState(string key)
    {
        lock (_gate)
        {
            SweepStaleNoLock();
            return _status.TryGetValue(key, out var s) ? s.State : KeyState.Available;
        }
    }

    private KeyStatus GetStatusNoLock(string key)
    {
        if (!_status.TryGetValue(key, out var s))
        {
            s = new KeyStatus();
            _status[key] = s;
        }
        return s;
    }

    private void SweepStaleNoLock()
    {
        if (_status.Count == 0) return;
        var now = DateTime.UtcNow;
        foreach (var s in _status.Values)
        {
            if (s.State == KeyState.Cooldown && s.UntilUtc <= now)
            {
                s.State = KeyState.Available;
                s.UntilUtc = DateTime.MinValue;
            }
            else if (s.State == KeyState.QuotaExhausted && s.UntilUtc <= now)
            {
                s.State = KeyState.Available;
                s.UntilUtc = DateTime.MinValue;
            }
        }
    }

    private static DateTime NextMonthStartUtc(DateTime now)
    {
        return new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc)
            .AddMonths(1);
    }
}

internal sealed class KeyStatus
{
    public KeyState State = KeyState.Available;
    public DateTime UntilUtc = DateTime.MinValue;
}
