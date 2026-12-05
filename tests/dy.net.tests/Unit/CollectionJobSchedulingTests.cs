using System.Collections.Specialized;
using dy.net.job;
using dy.net.model.dto;
using dy.net.service;
using Quartz;
using Quartz.Impl;
using Quartz.Impl.Matchers;
using Xunit;

namespace dy.net.tests.Unit;

public class CollectionJobSchedulingTests
{
    [Fact]
    public async Task LegacyCustomRequestUsesMergedJobAndRemovesOldSchedule()
    {
        var factory = new StdSchedulerFactory(new NameValueCollection
        {
            ["quartz.scheduler.instanceName"] = "collection-test-" + Guid.NewGuid(),
            ["quartz.threadPool.threadCount"] = "1",
            ["quartz.jobStore.type"] = "Quartz.Simpl.RAMJobStore, Quartz"
        });
        var scheduler = await factory.GetScheduler();
        try
        {
            var legacyKey = new JobKey("dy.job.key.custom_collect", "dysync.net");
            await scheduler.AddJob(JobBuilder.Create<DouyinCollectCustomSyncJob>()
                .WithIdentity(legacyKey).StoreDurably().Build(), false);
            var service = new DouyinQuartzJobService(factory, null);
            Assert.True(await service.StartJobAsync(VideoTypeEnum.dy_custom_collect, "30"));
            Assert.False(await scheduler.CheckExists(legacyKey));
            var key = Assert.Single(await scheduler.GetJobKeys(GroupMatcher<JobKey>.GroupEquals("dysync.net")));
            var detail = await scheduler.GetJobDetail(key);
            Assert.Equal(typeof(DouyinCollectSyncJob), detail.JobType);
            Assert.True(detail.ConcurrentExecutionDisallowed);
            Assert.Single(await scheduler.GetTriggersOfJob(key));
            Assert.True(await service.StartJobAsync(VideoTypeEnum.dy_collects, "30"));
            Assert.Single(await scheduler.GetJobKeys(GroupMatcher<JobKey>.GroupEquals("dysync.net")));
            Assert.Single(await scheduler.GetTriggersOfJob(key));
        }
        finally { await scheduler.Shutdown(); }
    }
}
