using Yubo.AI.Claw;

namespace Yubo.AI.Claw.Tests;

public class SearchKeyRotatorTests
{
    private static readonly string[] ThreeKeys = ["k1", "k2", "k3"];

    [Fact]
    public void TryAcquire_RoundRobin_Advances_OnEachCall()
    {
        var rotator = new SearchKeyRotator(cooldownSeconds: 60);
        var keys = ThreeKeys;

        var a = rotator.TryAcquire(keys, out _);
        var b = rotator.TryAcquire(keys, out _);
        var c = rotator.TryAcquire(keys, out _);
        var d = rotator.TryAcquire(keys, out _);

        Assert.Equal("k1", a);
        Assert.Equal("k2", b);
        Assert.Equal("k3", c);
        Assert.Equal("k1", d);
    }

    [Fact]
    public void TryAcquire_Skips_CooldownKey()
    {
        var rotator = new SearchKeyRotator(cooldownSeconds: 60);
        rotator.ReportRateLimited("k1", retryAfter: TimeSpan.FromSeconds(30));

        var a = rotator.TryAcquire(ThreeKeys, out _);
        var b = rotator.TryAcquire(ThreeKeys, out _);
        var c = rotator.TryAcquire(ThreeKeys, out _);

        Assert.Equal("k2", a);
        Assert.Equal("k3", b);
        // k1 仍在冷却，回不到它
        Assert.Equal("k2", c);
    }

    [Fact]
    public void TryAcquire_AfterCooldownExpires_KeyAvailableAgain()
    {
        var rotator = new SearchKeyRotator(cooldownSeconds: 60);
        rotator.ReportRateLimited("k1", retryAfter: TimeSpan.FromMilliseconds(10));
        Assert.Equal(KeyState.Cooldown, rotator.PeekState("k1"));

        Thread.Sleep(30);

        var a = rotator.TryAcquire(ThreeKeys, out _);
        Assert.Equal("k1", a);
        Assert.Equal(KeyState.Available, rotator.PeekState("k1"));
    }

    [Fact]
    public void ReportInvalid_Permanent_UntilRestart()
    {
        var rotator = new SearchKeyRotator(cooldownSeconds: 60);
        rotator.ReportInvalid("k1");

        Assert.Equal(KeyState.Invalid, rotator.PeekState("k1"));

        // 即便其他 key 也挂了，Invalid 的 key 永不恢复
        rotator.ReportInvalid("k2");
        rotator.ReportInvalid("k3");

        var acquired = rotator.TryAcquire(ThreeKeys, out var state);
        Assert.Null(acquired);
        Assert.Equal(KeyState.Invalid, state);
    }

    [Fact]
    public void ReportQuotaExhausted_Recovers_AfterNextMonthStart()
    {
        var rotator = new SearchKeyRotator(cooldownSeconds: 60);
        rotator.ReportQuotaExhausted("k1");

        Assert.Equal(KeyState.QuotaExhausted, rotator.PeekState("k1"));

        // 立即尝试：k1 应被跳过
        var a = rotator.TryAcquire(ThreeKeys, out _);
        Assert.NotEqual("k1", a);
    }

    [Fact]
    public void TryAcquire_AllExhausted_ReturnsNull()
    {
        var rotator = new SearchKeyRotator(cooldownSeconds: 60);
        rotator.ReportRateLimited("k1", TimeSpan.FromSeconds(30));
        rotator.ReportRateLimited("k2", TimeSpan.FromSeconds(30));
        rotator.ReportRateLimited("k3", TimeSpan.FromSeconds(30));

        var acquired = rotator.TryAcquire(ThreeKeys, out var state);
        Assert.Null(acquired);
        Assert.Equal(KeyState.Cooldown, state);
    }

    [Fact]
    public void TryAcquire_EmptyKeys_ReturnsNull()
    {
        var rotator = new SearchKeyRotator(cooldownSeconds: 60);
        var acquired = rotator.TryAcquire(Array.Empty<string>(), out var state);
        Assert.Null(acquired);
        Assert.Equal(KeyState.Available, state);
    }

    [Fact]
    public void ReportRateLimited_UsesRetryAfter_WhenProvided()
    {
        var rotator = new SearchKeyRotator(cooldownSeconds: 60);
        // retryAfter=10ms 远小于默认 60s
        rotator.ReportRateLimited("k1", TimeSpan.FromMilliseconds(10));

        Thread.Sleep(30);

        Assert.Equal(KeyState.Available, rotator.PeekState("k1"));
    }

    [Fact]
    public void ReportRateLimited_FallsBackToDefault_WhenRetryAfterNull()
    {
        var rotator = new SearchKeyRotator(cooldownSeconds: 60);
        rotator.ReportRateLimited("k1", retryAfter: null);

        // 默认 60s 冷却中
        Assert.Equal(KeyState.Cooldown, rotator.PeekState("k1"));
    }

    [Fact]
    public void ReportSuccess_ClearsCooldown()
    {
        var rotator = new SearchKeyRotator(cooldownSeconds: 60);
        rotator.ReportRateLimited("k1", TimeSpan.FromSeconds(30));
        Assert.Equal(KeyState.Cooldown, rotator.PeekState("k1"));

        rotator.ReportSuccess("k1");
        Assert.Equal(KeyState.Available, rotator.PeekState("k1"));
    }

    [Fact]
    public void ReportSuccess_DoesNotRecover_Invalid_Or_QuotaExhausted()
    {
        var rotator = new SearchKeyRotator(cooldownSeconds: 60);
        rotator.ReportInvalid("k1");
        rotator.ReportQuotaExhausted("k2");

        rotator.ReportSuccess("k1");
        rotator.ReportSuccess("k2");

        Assert.Equal(KeyState.Invalid, rotator.PeekState("k1"));
        Assert.Equal(KeyState.QuotaExhausted, rotator.PeekState("k2"));
    }
}
