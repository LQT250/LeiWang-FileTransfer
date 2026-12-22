namespace LeiWang;

/// <summary>按来源 IP 统计凭证失败次数，超过阈值后临时封禁，用于抵御暴力猜测。</summary>
public sealed class RateLimiter
{
    private readonly object _lock = new();
    private readonly Dictionary<string, (int Failures, DateTime BlockedUntil)> _entries = new();
    private readonly int _maxFailures;
    private readonly TimeSpan _blockDuration;

    public RateLimiter(int maxFailures, TimeSpan blockDuration)
    {
        _maxFailures = Math.Max(1, maxFailures);
        _blockDuration = blockDuration;
    }

    public bool IsBlocked(string ip)
    {
        lock (_lock)
        {
            return _entries.TryGetValue(ip, out var entry) && entry.BlockedUntil > DateTime.UtcNow;
        }
    }

    /// <summary>登记一次失败。返回该 IP 是否因此进入封禁状态。</summary>
    public bool RegisterFailure(string ip)
    {
        lock (_lock)
        {
            (int failures, DateTime blockedUntil) = _entries.TryGetValue(ip, out var entry)
                ? entry
                : (0, DateTime.MinValue);

            if (blockedUntil > DateTime.UtcNow)
            {
                return true;
            }

            failures++;
            bool blocked = failures >= _maxFailures;
            _entries[ip] = (failures, blocked ? DateTime.UtcNow.Add(_blockDuration) : DateTime.MinValue);
            return blocked;
        }
    }

    public void Reset(string ip)
    {
        lock (_lock)
        {
            _entries.Remove(ip);
        }
    }
}
