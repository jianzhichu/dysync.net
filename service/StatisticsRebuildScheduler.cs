using Quartz;

namespace dy.net.service;

public static class StatisticsRebuildScheduler
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public static async Task RunAsync(IScheduler scheduler, Func<Task> rebuild)
    {
        if (!await Gate.WaitAsync(0))
            throw new InvalidOperationException("视频统计正在重建，请等待完成");

        var resume = false;
        try
        {
            if (scheduler.IsShutdown)
                throw new InvalidOperationException("调度器已关闭，无法重建统计");
            resume = scheduler.IsStarted && !scheduler.InStandbyMode;
            await scheduler.Standby();

            // 发出协作取消信号，待任务退出后再获取视频写入锁，避免互相等待。
            foreach (var job in await scheduler.GetCurrentlyExecutingJobs())
                await scheduler.Interrupt(job.FireInstanceId);
            while ((await scheduler.GetCurrentlyExecutingJobs()).Count > 0)
                await Task.Delay(200);

            await rebuild();
        }
        finally
        {
            try
            {
                if (resume && !scheduler.IsShutdown)
                    await scheduler.Start();
            }
            finally { Gate.Release(); }
        }
    }
}
