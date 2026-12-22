using ImapSmtpMcp.Accounts;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace ImapSmtpMcp.Tests;

public class SignInThrottleTests {
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 21, 12, 0, 0, TimeSpan.Zero));

    private SignInThrottle Create() =>
        new(Options.Create(new AccountOptions { MaxFailedSignIns = 3, LockoutMinutes = 15 }), _time);

    [Fact]
    public void Locks_a_client_out_after_too_many_failures_and_forgives_after_the_window() {
        var throttle = Create();
        for (var i = 0; i < 3; i++) {
            Assert.False(throttle.IsLockedOut("1.2.3.4"));
            throttle.RecordFailure("1.2.3.4");
        }
        Assert.True(throttle.IsLockedOut("1.2.3.4"));
        Assert.False(throttle.IsLockedOut("5.6.7.8"));

        _time.Advance(TimeSpan.FromMinutes(16));
        Assert.False(throttle.IsLockedOut("1.2.3.4"));
    }

    [Fact]
    public void A_success_resets_the_client() {
        var throttle = Create();
        throttle.RecordFailure("a");
        throttle.RecordFailure("a");
        throttle.Reset("a");
        throttle.RecordFailure("a");
        Assert.False(throttle.IsLockedOut("a"));
    }

    [Fact]
    public void Spreading_guesses_over_many_clients_hits_the_global_ceiling() {
        var throttle = Create();
        for (var i = 0; i < 12; i++) {
            throttle.RecordFailure($"10.0.0.{i}");
        }
        Assert.True(throttle.IsLockedOut("10.0.0.200"));
    }
}
