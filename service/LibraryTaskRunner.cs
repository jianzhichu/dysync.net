using ClockSnowFlake;
using dy.net.model.dto;
using dy.net.model.entity;
using Microsoft.Extensions.DependencyInjection;
using SqlSugar;

namespace dy.net.service
{
    /// <summary>
    /// 后台任务控制柄：支持暂停、继续与停止。任务在逐条处理之间调用 CheckpointAsync，不打断正在搬移的目录。
    /// </summary>
    public sealed class LibraryTaskControl
    {
        private volatile bool paused;
        private volatile bool stopRequested;

        public bool IsPaused => paused;

        public bool IsStopRequested => stopRequested;

        public void RequestPause()
        {
            paused = true;
        }

        public void RequestResume()
        {
            paused = false;
        }

        public void RequestStop()
        {
            stopRequested = true;
            paused = false;
        }

        public async Task CheckpointAsync()
        {
            while (paused && !stopRequested)
            {
                await Task.Delay(250);
            }
        }

        public void ThrowIfStopped()
        {
            if (stopRequested)
            {
                throw new OperationCanceledException("任务已被用户停止");
            }
        }
    }

    /// <summary>
    /// 库管理后台任务执行器：历史迁移、重复扫描、缺失清理、批量删除、视频体检都放到后台跑，避免页面请求超时。
    /// 进度写 dy_library_task，过程日志写 Serilog（docker logs 可查），任务结束后前端在下次登录时提示。
    /// </summary>
    public class LibraryTaskRunner
    {
        private readonly IServiceScopeFactory scopeFactory;
        private readonly Dictionary<string, LibraryTaskControl> controls = new(StringComparer.Ordinal);
        private readonly object controlLock = new();

        public LibraryTaskRunner(IServiceScopeFactory scopeFactory)
        {
            this.scopeFactory = scopeFactory;
        }

        public async Task<LibraryTaskDto> StartAsync(
            string type,
            string title,
            Func<LibraryService, Action<int, int, string>, LibraryTaskControl, Task<string>> work)
        {
            var id = IdGener.GetLong().ToString();
            var control = new LibraryTaskControl();
            lock (controlLock)
            {
                controls[id] = control;
            }

            using (var scope = scopeFactory.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
                await db.Insertable(new LibraryTask
                {
                    Id = id,
                    Type = type,
                    Title = title,
                    Status = "running",
                    Message = "已开始",
                    CreatedAt = DateTime.Now
                }).ExecuteCommandAsync();
            }

            Serilog.Log.Information("[库管理任务] 开始 {Id} {Type} {Title}", id, type, title);
            _ = Task.Run(() => RunAsync(id, type, title, control, work));
            return await GetAsync(id);
        }

        private async Task RunAsync(
            string id,
            string type,
            string title,
            LibraryTaskControl control,
            Func<LibraryService, Action<int, int, string>, LibraryTaskControl, Task<string>> work)
        {
            var total = 0;
            var done = 0;
            var message = string.Empty;
            var lastFlush = DateTime.MinValue;
            try
            {
                using var scope = scopeFactory.CreateScope();
                var service = scope.ServiceProvider.GetRequiredService<LibraryService>();
                var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
                Action<int, int, string> progress = (progressTotal, progressDone, progressMessage) =>
                {
                    total = progressTotal;
                    done = progressDone;
                    if (!string.IsNullOrWhiteSpace(progressMessage))
                    {
                        message = progressMessage;
                    }

                    if ((DateTime.UtcNow - lastFlush).TotalSeconds < 2)
                    {
                        return;
                    }

                    lastFlush = DateTime.UtcNow;
                    try
                    {
                        var row = db.Queryable<LibraryTask>().Where(x => x.Id == id).First();
                        if (row != null)
                        {
                            row.Total = progressTotal;
                            row.Done = progressDone;
                            row.Message = control.IsPaused ? "已暂停：" + message : message;
                            db.Updateable(row).ExecuteCommand();
                        }
                    }
                    catch (Exception ex)
                    {
                        Serilog.Log.Debug(ex, "[库管理任务] 更新进度失败 {Id}", id);
                    }
                };

                string resultJson;
                try
                {
                    resultJson = await work(service, progress, control);
                }
                catch (OperationCanceledException)
                {
                    resultJson = null;
                }

                var stopped = control.IsStopRequested;
                var finalRow = db.Queryable<LibraryTask>().Where(x => x.Id == id).First();
                if (finalRow != null)
                {
                    finalRow.Status = stopped ? "stopped" : "done";
                    finalRow.Total = total;
                    finalRow.Done = done;
                    finalRow.Message = stopped
                        ? "任务已停止" + (string.IsNullOrWhiteSpace(message) ? "" : "：" + message)
                        : (string.IsNullOrWhiteSpace(message) ? "已完成" : message);
                    finalRow.ResultJson = resultJson;
                    finalRow.FinishedAt = DateTime.Now;
                    finalRow.Acked = false;
                    db.Updateable(finalRow).ExecuteCommand();
                }

                Serilog.Log.Information("[库管理任务] {Status} {Id} {Type}：{Message}", stopped ? "已停止" : "完成", id, type, message);
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "[库管理任务] 失败 {Id} {Type}：{Message}", id, type, ex.Message);
                try
                {
                    using var scope = scopeFactory.CreateScope();
                    var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
                    var row = db.Queryable<LibraryTask>().Where(x => x.Id == id).First();
                    if (row != null)
                    {
                        row.Status = "failed";
                        row.Total = total;
                        row.Done = done;
                        row.Message = ex.Message;
                        row.FinishedAt = DateTime.Now;
                        row.Acked = false;
                        db.Updateable(row).ExecuteCommand();
                    }
                }
                catch (Exception updateEx)
                {
                    Serilog.Log.Warning(updateEx, "[库管理任务] 写入失败状态失败 {Id}", id);
                }
            }
            finally
            {
                lock (controlLock)
                {
                    controls.Remove(id);
                }
            }
        }

        public async Task<bool> PauseAsync(string id)
        {
            var control = FindControl(id);
            if (control == null)
            {
                return false;
            }

            control.RequestPause();
            await UpdateMessageAsync(id, "已暂停");
            return true;
        }

        public async Task<bool> ResumeAsync(string id)
        {
            var control = FindControl(id);
            if (control == null)
            {
                return false;
            }

            control.RequestResume();
            await UpdateMessageAsync(id, "继续运行");
            return true;
        }

        public async Task<bool> StopAsync(string id)
        {
            var control = FindControl(id);
            if (control == null)
            {
                return false;
            }

            control.RequestStop();
            await UpdateMessageAsync(id, "正在停止，等待当前条目处理完成");
            return true;
        }

        private LibraryTaskControl FindControl(string id)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                return null;
            }

            lock (controlLock)
            {
                return controls.TryGetValue(id, out var control) ? control : null;
            }
        }

        private async Task UpdateMessageAsync(string id, string message)
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
                var row = await db.Queryable<LibraryTask>().Where(x => x.Id == id).FirstAsync();
                if (row != null && row.Status == "running")
                {
                    row.Message = message;
                    await db.Updateable(row).ExecuteCommandAsync();
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Debug(ex, "[库管理任务] 更新状态失败 {Id}", id);
            }
        }

        public async Task<LibraryTaskDto> GetAsync(string id)
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var task = await db.Queryable<LibraryTask>().Where(x => x.Id == id).FirstAsync();
            return task == null ? null : ToDto(task);
        }

        public async Task<List<LibraryTaskDto>> GetRecentAsync(int take = 10)
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var rows = await db.Queryable<LibraryTask>()
                .OrderBy(x => x.CreatedAt, OrderByType.Desc)
                .Take(Math.Clamp(take, 1, 50))
                .ToListAsync();
            var cutoff = DateTime.Now.AddHours(-12);
            foreach (var row in rows.Where(x => x.Status == "running" && x.CreatedAt < cutoff && FindControl(x.Id) == null))
            {
                // 服务重启会让后台线程消失，超时未结束的任务标注为中断，避免前端一直转圈
                row.Status = "failed";
                row.Message = "任务长时间未结束，可能因服务重启而中断，请重新发起";
                row.FinishedAt = DateTime.Now;
                row.Acked = false;
                await db.Updateable(row).ExecuteCommandAsync();
            }

            return rows.Select(ToDto).ToList();
        }

        public async Task<List<LibraryTaskDto>> GetUnackedFinishedAsync()
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var rows = await db.Queryable<LibraryTask>()
                .Where(x => !x.Acked && x.FinishedAt != null)
                .OrderBy(x => x.FinishedAt, OrderByType.Desc)
                .Take(10)
                .ToListAsync();
            return rows.Select(ToDto).ToList();
        }

        public async Task AckAsync(string id)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                return;
            }

            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var row = await db.Queryable<LibraryTask>().Where(x => x.Id == id).FirstAsync();
            if (row != null && !row.Acked)
            {
                row.Acked = true;
                await db.Updateable(row).ExecuteCommandAsync();
            }
        }

        private LibraryTaskDto ToDto(LibraryTask task)
        {
            var control = FindControl(task.Id);
            return new LibraryTaskDto
            {
                Id = task.Id,
                Type = task.Type,
                Title = task.Title,
                Status = task.Status,
                Paused = control?.IsPaused == true,
                Total = task.Total,
                Done = task.Done,
                Message = task.Message,
                ResultJson = task.ResultJson,
                CreatedAt = task.CreatedAt,
                FinishedAt = task.FinishedAt,
                Acked = task.Acked
            };
        }
    }
}
