using dy.net.utils;
using Xunit;

namespace dy.net.tests.Unit;

public class AccountSyncCoordinatorTests
{
    [Fact]
    public async Task SameAccountWaitsAndRepeatedDisposeDoesNotReleaseAnotherOwner()
    {
        var id = Guid.NewGuid().ToString();
        var first = await AccountSyncCoordinator.AcquireAsync(new[] { id });
        var second = AccountSyncCoordinator.AcquireAsync(new[] { id });
        Assert.False(second.IsCompleted);
        first.Dispose();
        using var lease = await second.WaitAsync(TimeSpan.FromSeconds(5));
        // Disposing an already released lease must not admit a third concurrent owner.
        first.Dispose();
        using var cancellation = new CancellationTokenSource();
        var third = AccountSyncCoordinator.AcquireAsync(new[] { id }, cancellation.Token);
        Assert.False(third.IsCompleted);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => third);
    }

    [Fact]
    public async Task DifferentAccountsCanProceedIndependently()
    {
        using var first = await AccountSyncCoordinator.AcquireAsync(new[] { Guid.NewGuid().ToString() });
        using var second = await AccountSyncCoordinator.AcquireAsync(new[] { Guid.NewGuid().ToString() })
            .WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task CancelledMultiAccountRequestReleasesPreviouslyAcquiredGates()
    {
        var prefix = Guid.NewGuid().ToString();
        var a = prefix + "a";
        var b = prefix + "b";
        using var blocked = await AccountSyncCoordinator.AcquireAsync(new[] { b });
        using var cancellation = new CancellationTokenSource();
        var batch = AccountSyncCoordinator.AcquireAsync(new[] { b, a, a }, cancellation.Token);
        Assert.False(batch.IsCompleted);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => batch);
        using var available = await AccountSyncCoordinator.AcquireAsync(new[] { a })
            .WaitAsync(TimeSpan.FromSeconds(5));
    }
}
