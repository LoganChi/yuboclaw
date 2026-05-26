using System.Threading.Channels;

namespace Yubo.AI.Claw;

/// <summary>
/// 监视 Skills 目录和 Prompts 目录中文件变更，防抖后触发重载回调。
/// </summary>
public sealed class SkillWatcher : IDisposable
{
    private readonly string _watchRoot;
    private readonly string? _promptsDir;
    private readonly Func<List<SkillDefinition>> _reloadCallback;
    private readonly List<FileSystemWatcher> _watchers = [];
    private readonly Channel<byte> _reloadRequests = Channel.CreateUnbounded<byte>(new UnboundedChannelOptions
    {
        SingleReader = true,
        SingleWriter = false
    });

    private CancellationTokenSource? _loopCts;
    private Task? _loopTask;
    private bool _started;
    private bool _disposed;

    public SkillWatcher(string watchRoot, string? promptsDir, Func<List<SkillDefinition>> reloadCallback)
    {
        _watchRoot = watchRoot;
        _promptsDir = promptsDir;
        _reloadCallback = reloadCallback;
    }

    /// <summary>启动文件监视。</summary>
    public void Start()
    {
        if (_disposed || _started)
            return;

        _started = true;
        _loopCts = new CancellationTokenSource();
        _loopTask = RunReloadLoopAsync(_loopCts.Token);

        try
        {
            Directory.CreateDirectory(_watchRoot);

            var watcher = new FileSystemWatcher(_watchRoot, "SKILL.md")
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.CreationTime |
                               NotifyFilters.DirectoryName |
                               NotifyFilters.FileName |
                               NotifyFilters.LastWrite |
                               NotifyFilters.Size,
                EnableRaisingEvents = true
            };

            watcher.Changed += OnChanged;
            watcher.Created += OnChanged;
            watcher.Deleted += OnChanged;
            watcher.Renamed += OnChanged;
            _watchers.Add(watcher);
        }
        catch
        {
            // 目录不可访问时不监视
        }

        // 监控 Prompts 目录
        if (!string.IsNullOrEmpty(_promptsDir))
        {
            try
            {
                Directory.CreateDirectory(_promptsDir);

                var promptWatcher = new FileSystemWatcher(_promptsDir, "*.md")
                {
                    IncludeSubdirectories = false,
                    NotifyFilter = NotifyFilters.CreationTime |
                                   NotifyFilters.FileName |
                                   NotifyFilters.LastWrite |
                                   NotifyFilters.Size,
                    EnableRaisingEvents = true
                };

                promptWatcher.Changed += OnChanged;
                promptWatcher.Created += OnChanged;
                promptWatcher.Deleted += OnChanged;
                promptWatcher.Renamed += OnChanged;
                _watchers.Add(promptWatcher);
            }
            catch
            {
                // 目录不可访问时不监视
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;

        foreach (var w in _watchers)
        {
            w.EnableRaisingEvents = false;
            w.Changed -= OnChanged;
            w.Created -= OnChanged;
            w.Deleted -= OnChanged;
            w.Renamed -= OnChanged;
            w.Dispose();
        }
        _watchers.Clear();

        _reloadRequests.Writer.TryComplete();
        _loopCts?.Cancel();

        try
        {
            _loopTask?.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException) { }

        _loopCts?.Dispose();
    }

    private void OnChanged(object sender, FileSystemEventArgs e) => ScheduleReload();

    private void ScheduleReload()
    {
        if (_disposed)
            return;
        _reloadRequests.Writer.TryWrite(0);
    }

    private async Task RunReloadLoopAsync(CancellationToken ct)
    {
        try
        {
            while (await _reloadRequests.Reader.WaitToReadAsync(ct))
            {
                // 排空队列
                while (_reloadRequests.Reader.TryRead(out _)) { }

                // 防抖：等待静默期
                await WaitForQuietPeriodAsync(ct);

                if (_disposed || ct.IsCancellationRequested)
                    return;

                // 触发重载
                _reloadCallback();
            }
        }
        catch (OperationCanceledException) { }
        catch (ChannelClosedException) { }
    }

    private async Task WaitForQuietPeriodAsync(CancellationToken ct)
    {
        while (true)
        {
            var quietTask = Task.Delay(500, ct);
            var signalTask = _reloadRequests.Reader.WaitToReadAsync(ct).AsTask();
            var completed = await Task.WhenAny(quietTask, signalTask);

            if (completed == quietTask)
                return;

            if (!await signalTask)
                return;

            while (_reloadRequests.Reader.TryRead(out _)) { }
        }
    }
}
