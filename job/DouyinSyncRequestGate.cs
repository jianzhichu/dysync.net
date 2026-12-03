using System.Collections.Concurrent;

namespace dy.net.job
{
    /// <summary>
    /// Serializes jobs for the same account without blocking later accounts in a scheduled run.
    /// </summary>
    internal static class DouyinSyncRequestGate
    {
        private static readonly ConcurrentDictionary<string, SemaphoreSlim> Gates = new();

        public static Task<bool> TryEnterAsync(string cookieId, CancellationToken cancellationToken)
        {
            var key = string.IsNullOrWhiteSpace(cookieId) ? "__default__" : cookieId;
            return Gates.GetOrAdd(key, _ => new SemaphoreSlim(1, 1)).WaitAsync(0, cancellationToken);
        }

        public static void Exit(string cookieId)
        {
            var key = string.IsNullOrWhiteSpace(cookieId) ? "__default__" : cookieId;
            if (Gates.TryGetValue(key, out var gate))
            {
                gate.Release();
            }
        }
    }
}
