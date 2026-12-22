using System.Collections.Concurrent;
using Microsoft.Extensions.Options;

namespace ImapSmtpMcp.Accounts;

/// <summary>
/// Refuses sign-ins from a client after too many failures in a row, for a while.
/// </summary>
/// <remarks>
/// In memory: a restart forgives, which is acceptable for a single-instance host whose only
/// account holds a long password. A global ceiling (four times the per-client one) bounds what an
/// attacker spreading guesses over many addresses can try.
/// </remarks>
public sealed class SignInThrottle {
    private const string Global = "*";

    private readonly ConcurrentDictionary<string, (int Failures, DateTimeOffset Since)> _failures = new();
    private readonly AccountOptions _options;
    private readonly TimeProvider _time;

    public SignInThrottle(IOptions<AccountOptions> options, TimeProvider time) {
        _options = options.Value;
        _time = time;
    }

    private TimeSpan Window => TimeSpan.FromMinutes(Math.Max(1, _options.LockoutMinutes));

    public bool IsLockedOut(string clientKey) =>
        Count(clientKey) >= _options.MaxFailedSignIns || Count(Global) >= _options.MaxFailedSignIns * 4;

    public void RecordFailure(string clientKey) {
        Add(clientKey);
        Add(Global);
    }

    public void Reset(string clientKey) => _failures.TryRemove(clientKey, out _);

    private int Count(string key) {
        if (!_failures.TryGetValue(key, out var entry)) {
            return 0;
        }
        if (_time.GetUtcNow() - entry.Since > Window) {
            _failures.TryRemove(key, out _);
            return 0;
        }
        return entry.Failures;
    }

    private void Add(string key) {
        var now = _time.GetUtcNow();
        _failures.AddOrUpdate(key, (1, now), (_, entry) =>
            now - entry.Since > Window ? (1, now) : (entry.Failures + 1, entry.Since));
    }
}
