namespace Yubo.AI.Claw;

/// <summary>
/// 全局长任务运行状态跟踪器。供 SleepOrganizer 等后台服务判断是否真正"空闲"。
/// </summary>
public interface IActiveTaskTracker
{
    /// <summary>当前是否有任何长任务（PptOrchestrator / ReportOrchestrator / Scheduler 等）在执行。</summary>
    bool IsBusy { get; }

    /// <summary>标记开始执行长任务。返回的 IDisposable 在任务结束时 Dispose，自动减计数。</summary>
    IDisposable BeginBusy();
}

/// <summary>
/// 线程安全的 IActiveTaskTracker 默认实现，基于计数器。
/// </summary>
public sealed class ActiveTaskTracker : IActiveTaskTracker
{
    private int _busyCount;

    public bool IsBusy => Interlocked.CompareExchange(ref _busyCount, 0, 0) > 0;

    public IDisposable BeginBusy()
    {
        Interlocked.Increment(ref _busyCount);
        return new Releaser(this);
    }

    private void Release() => Interlocked.Decrement(ref _busyCount);

    private sealed class Releaser : IDisposable
    {
        private readonly ActiveTaskTracker _tracker;
        private int _disposed;

        public Releaser(ActiveTaskTracker tracker) => _tracker = tracker;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
                _tracker.Release();
        }
    }
}
