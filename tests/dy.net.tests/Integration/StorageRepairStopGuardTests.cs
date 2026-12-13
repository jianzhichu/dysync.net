using System.Collections.Specialized;
using dy.net.model.entity;
using dy.net.service;
using Microsoft.Extensions.Configuration;
using Quartz;
using Quartz.Impl;
using Xunit;

namespace dy.net.tests.Integration;

[Collection("StorageRepair")]
public class StorageRepairStopGuardTests : SqliteTestBase
{
    [Fact]
    public async Task EnabledAccountBlocksRepairWithoutCreatingATask()
    {
        await Db.Insertable(new DouyinCookie { Id = "account", UserName = "仍在同步的账号", Status = 1 }).ExecuteCommandAsync();
        var repair = new StorageRepairService(Db, new ConfigurationBuilder().Build());
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => repair.StartAsync());
        Assert.Contains("仍在同步的账号", error.Message);
        Assert.Equal("idle", (await repair.GetAsync()).Phase);
        Assert.False(StorageRepairRuntime.Active);
        Assert.Equal(0, await Db.Queryable<StorageRepairFile>().CountAsync());
    }

    [Fact]
    public async Task ActiveAudioExportBlocksRepair()
    {
        await Db.Insertable(new AudioExport { Id = "audio", VideoId = "video", Status = "processing", Format = "mp3", FileName = "audio.mp3" }).ExecuteCommandAsync();
        var repair = new StorageRepairService(Db, new ConfigurationBuilder().Build());
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => repair.StartAsync());
        Assert.Contains("音频导出", error.Message);
        Assert.Equal("idle", (await repair.GetAsync()).Phase);
        Assert.False(StorageRepairRuntime.Active);
    }

    public class BlockingJob : IJob
    {
        public static TaskCompletionSource<bool> Started;
        public static TaskCompletionSource<bool> Release;
        public async Task Execute(IJobExecutionContext context) { Started.TrySetResult(true); await Release.Task; }
    }

    [Fact]
    public async Task ExecutingJobBlocksRepairEvenAfterAccountSyncIsDisabled()
    {
        var factory = new StdSchedulerFactory(new NameValueCollection
        {
            ["quartz.scheduler.instanceName"] = "repair-guard-" + Guid.NewGuid(),
            ["quartz.threadPool.threadCount"] = "1",
            ["quartz.jobStore.type"] = "Quartz.Simpl.RAMJobStore, Quartz"
        });
        var scheduler = await factory.GetScheduler();
        BlockingJob.Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        BlockingJob.Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            await scheduler.ScheduleJob(JobBuilder.Create<BlockingJob>().WithIdentity("running-sync").Build(), TriggerBuilder.Create().StartNow().Build());
            await scheduler.Start();
            await BlockingJob.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var repair = new StorageRepairService(Db, new ConfigurationBuilder().Build(), factory);
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => repair.StartAsync());
            Assert.Contains("尚未退出", error.Message);
            Assert.False(scheduler.InStandbyMode);
            Assert.False(StorageRepairRuntime.Active);
        }
        finally { BlockingJob.Release.TrySetResult(true); await scheduler.Shutdown(true); }
    }

    [Fact]
    public async Task WorkerRechecksStopStateBeforeTouchingFiles()
    {
        var repair = new StorageRepairService(Db, new ConfigurationBuilder().Build());
        await repair.StartAsync();
        await Db.Insertable(new DouyinCookie { Id = "account", UserName = "changed", Status = 1 }).ExecuteCommandAsync();
        await repair.RunAsync(default);
        var state = await repair.GetAsync();
        Assert.Equal("failed", state.Phase);
        Assert.Contains("changed", state.Message);
        Assert.Equal(0, state.Files);
        Assert.False(StorageRepairRuntime.Active);
    }
}
