using System.Collections.Specialized;
using dy.net.service;
using Quartz;
using Quartz.Impl;
using Xunit;

namespace dy.net.tests.Integration;

public class StatisticsRebuildSchedulerTests
{
    private static Task<IScheduler> CreateScheduler() => new StdSchedulerFactory(new NameValueCollection
    {
        ["quartz.scheduler.instanceName"] = Guid.NewGuid().ToString(),
        ["quartz.threadPool.threadCount"] = "1",
        ["quartz.jobStore.type"] = "Quartz.Simpl.RAMJobStore, Quartz"
    }).GetScheduler();

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task RestoresOriginalStateOnSuccessAndFailure(bool paused, bool fail)
    {
        var scheduler = await CreateScheduler();
        try
        {
            await scheduler.Start();
            if (paused) await scheduler.Standby();
            var action = () => StatisticsRebuildScheduler.RunAsync(scheduler, () =>
            {
                Assert.True(scheduler.InStandbyMode);
                return fail ? Task.FromException(new IOException("test")) : Task.CompletedTask;
            });
            if (fail) await Assert.ThrowsAsync<IOException>(action);
            else await action();
            Assert.Equal(paused, scheduler.InStandbyMode);
        }
        finally { await scheduler.Shutdown(true); }
    }

    [Fact]
    public async Task CancelsRunningJobBeforeRebuildAndRejectsConcurrentRebuild()
    {
        var scheduler = await CreateScheduler();
        try
        {
            CancelJob.Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
            CancelJob.Stopped = false;
            await scheduler.ScheduleJob(JobBuilder.Create<CancelJob>().Build(),
                TriggerBuilder.Create().StartNow().Build());
            await scheduler.Start();
            await CancelJob.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await StatisticsRebuildScheduler.RunAsync(scheduler, async () =>
            {
                Assert.True(CancelJob.Stopped);
                Assert.Empty(await scheduler.GetCurrentlyExecutingJobs());
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    StatisticsRebuildScheduler.RunAsync(scheduler, () => Task.CompletedTask));
                Assert.True(scheduler.InStandbyMode);
            });
            Assert.False(scheduler.InStandbyMode);
        }
        finally { await scheduler.Shutdown(true); }
    }

    public class CancelJob : IJob
    {
        public static TaskCompletionSource<bool> Started;
        public static bool Stopped;
        public async Task Execute(IJobExecutionContext context)
        {
            Started.TrySetResult(true);
            try { await Task.Delay(Timeout.Infinite, context.CancellationToken); }
            catch (OperationCanceledException) when (context.CancellationToken.IsCancellationRequested) { }
            finally { Stopped = true; }
        }
    }
}
