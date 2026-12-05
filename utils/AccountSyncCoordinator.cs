using System.Collections.Concurrent;

namespace dy.net.utils;

/// <summary>Serializes sync jobs for each account in this process.</summary>
public static class AccountSyncCoordinator
{
    // Keep gates for the process lifetime: removing a gate while it has waiters
    // could create a second lock for the same account.
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Gates = new(StringComparer.Ordinal);

    public static async Task<IDisposable> AcquireAsync(IEnumerable<string> accountIds, CancellationToken token = default)
    {
        var acquired = new List<SemaphoreSlim>();
        try
        {
            // Always acquire multiple accounts in the same order.
            foreach (var id in accountIds.Select(x => string.IsNullOrWhiteSpace(x) ? "unknown-account" : x)
                         .Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal))
            {
                var gate = Gates.GetOrAdd(id, _ => new SemaphoreSlim(1, 1));
                await gate.WaitAsync(token);
                acquired.Add(gate);
            }
            return new Lease(acquired);
        }
        catch
        {
            Release(acquired);
            throw;
        }
    }

    private static void Release(List<SemaphoreSlim> gates)
    {
        for (var i = gates.Count - 1; i >= 0; i--) gates[i].Release();
    }

    private sealed class Lease : IDisposable
    {
        private List<SemaphoreSlim> gates;
        public Lease(List<SemaphoreSlim> gates) => this.gates = gates;
        public void Dispose()
        {
            var owned = Interlocked.Exchange(ref gates, null);
            if (owned != null) Release(owned);
        }
    }
}
