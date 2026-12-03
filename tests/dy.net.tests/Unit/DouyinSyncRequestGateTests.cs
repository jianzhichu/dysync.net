using System.Reflection;
using dy.net.job;
using Xunit;

namespace dy.net.tests.Unit;

public class DouyinSyncRequestGateTests
{
    private static readonly Type Gate = typeof(DouyinBasicSyncJob).Assembly.GetType("dy.net.job.DouyinSyncRequestGate", true);

    private static Task<bool> TryEnter(string id, CancellationToken token = default) =>
        (Task<bool>)Gate.GetMethod("TryEnterAsync", BindingFlags.Public | BindingFlags.Static).Invoke(null, new object[] { id, token });

    private static void Exit(string id) => Gate.GetMethod("Exit").Invoke(null, new object[] { id });

    [Fact]
    public async Task BusyFirstAccountDoesNotBlockLaterAccountAndCanBeRetried()
    {
        var first = Guid.NewGuid().ToString();
        var second = Guid.NewGuid().ToString();
        Assert.True(await TryEnter(first));
        try
        {
            // Model the scheduled loop: a busy account must return immediately.
            var attempt = TryEnter(first);
            Assert.True(attempt.IsCompleted);
            Assert.False(await attempt);
            Assert.True(await TryEnter(second));
            try { Assert.False(await TryEnter(second)); }
            finally { Exit(second); }
            Assert.False(await TryEnter(first));
        }
        finally { Exit(first); }
        Assert.True(await TryEnter(first));
        Exit(first);
    }

    [Fact]
    public async Task CancellationDoesNotAcquireAccountGate()
    {
        var id = Guid.NewGuid().ToString();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => TryEnter(id, cancellation.Token));
        Assert.True(await TryEnter(id));
        Exit(id);
    }
}
