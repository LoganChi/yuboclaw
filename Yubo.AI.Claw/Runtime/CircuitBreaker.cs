namespace Yubo.AI.Claw;

public enum CircuitState
{
    Closed,
    Open,
    HalfOpen
}

public sealed class CircuitBreaker
{
    private readonly int _failureThreshold;
    private readonly TimeSpan _cooldown;
    private readonly Func<DateTimeOffset> _utcNow;

    private int _consecutiveFailures;
    private DateTimeOffset? _openedAt;
    private CircuitState _state = CircuitState.Closed;

    public CircuitBreaker(
        int failureThreshold = 3,
        TimeSpan? cooldown = null,
        Func<DateTimeOffset>? utcNow = null)
    {
        if (failureThreshold <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(failureThreshold));
        }

        _failureThreshold = failureThreshold;
        _cooldown = cooldown ?? TimeSpan.FromSeconds(30);
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
    }

    public CircuitState State => GetState();

    public async Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken ct)
    {
        var currentState = GetState();
        if (currentState == CircuitState.Open)
        {
            throw new InvalidOperationException("Circuit breaker is open.");
        }

        try
        {
            var result = await action(ct);
            OnSuccess();
            return result;
        }
        catch
        {
            OnFailure();
            throw;
        }
    }

    private CircuitState GetState()
    {
        if (_state == CircuitState.Open &&
            _openedAt.HasValue &&
            _utcNow() - _openedAt.Value >= _cooldown)
        {
            _state = CircuitState.HalfOpen;
        }

        return _state;
    }

    private void OnSuccess()
    {
        _consecutiveFailures = 0;
        _openedAt = null;
        _state = CircuitState.Closed;
    }

    private void OnFailure()
    {
        if (_state == CircuitState.HalfOpen)
        {
            _state = CircuitState.Open;
            _openedAt = _utcNow();
            _consecutiveFailures = _failureThreshold;
            return;
        }

        _consecutiveFailures++;
        if (_consecutiveFailures >= _failureThreshold)
        {
            _state = CircuitState.Open;
            _openedAt = _utcNow();
        }
    }
}
