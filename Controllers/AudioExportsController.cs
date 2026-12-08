using dy.net.model.dto;
using dy.net.model.entity;
using dy.net.service;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SqlSugar;
using dy.net.utils;

namespace dy.net.Controllers;

[Authorize]
[ApiController]
[Route("api/audio-exports")]
public class AudioExportsController : ControllerBase
{
    private static readonly SemaphoreSlim CreateGate = AudioExportQueue.CreateGate;
    private readonly ISqlSugarClient db;
    private readonly AudioExportWorker worker;
    public AudioExportsController(ISqlSugarClient db, AudioExportWorker worker) { this.db = db; this.worker = worker; }
    public class CreateRequest
    {
        public string VideoId { get; set; }
        public string ExportId { get; set; }
        public string Format { get; set; }
        public string FileName { get; set; }
        public bool Overwrite { get; set; }
    }

    [HttpPost]
    public async Task<IActionResult> Create(CreateRequest request)
    {
        var format = request.Format?.Trim().ToLowerInvariant();
        if (format != "m4a" && format != "mp3") return ApiResult.Fail("请选择 M4A 或 MP3 格式");
        if (string.IsNullOrWhiteSpace(request.VideoId)) return ApiResult.Fail("请选择视频");
        var video = await db.Queryable<DouyinVideo>().InSingleAsync(request.VideoId);
        if (video == null) return ApiResult.Fail("本地视频不存在，请先完成同步");

        string videoPath;
        try
        {
            videoPath = UserPathGuard.ValidateFile(video.VideoSavePath, "视频保存路径");
        }
        catch (UserPathException ex)
        {
            return ApiResult.Fail(ex.Message);
        }

        if (!System.IO.File.Exists(videoPath)) return ApiResult.Fail("本地视频不存在，请先完成同步");
        await CreateGate.WaitAsync();
        try
        {
            var existing = await db.Queryable<AudioExport>().Where(x => x.VideoId == video.Id).ToListAsync();
            if (existing.Any(x => x.Status == "queued" || x.Status == "processing"))
                return ApiResult.Fail("该视频已有任务排队或处理中，请完成后再导出");
            if (existing.Count > 0 && !request.Overwrite)
                return ApiResult.Fail("该视频已有导出记录，请确认重新导出后再提交");

            var previous = !string.IsNullOrWhiteSpace(request.ExportId)
                ? existing.FirstOrDefault(x => x.Id == request.ExportId)
                : existing.Where(x => x.Format == format).OrderByDescending(x => x.CreatedAt).FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(request.ExportId) && previous == null)
                return ApiResult.Fail("原导出记录不存在，请刷新列表后重试");

            var task = new AudioExport
            {
                Id = previous?.Id ?? Guid.NewGuid().ToString("N"), VideoId = video.Id, VideoTitle = video.VideoTitle, Author = video.Author,
                PreviousOutputPath = previous == null ? null : previous.PreviousOutputPath ?? worker.GetOutputPath(previous),
                Format = format, FileName = AudioExportFileName.Create(request.FileName, videoPath, video.VideoTitle, format), Status = "queued", CreatedAt = DateTime.Now
            };
            var config = worker.IsFpk ? await db.Queryable<AppConfig>().FirstAsync() : null;
            try { task.OutputPath = worker.ResolveOutputPath(task, config?.AudioExportPath); }
            catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException || ex is NotSupportedException)
            { return ApiResult.Fail(ex.Message); }
            if (previous == null) await db.Insertable(task).ExecuteCommandAsync();
            else await db.Updateable(task).ExecuteCommandAsync();
            return ApiResult.Success(task);
        }
        finally { CreateGate.Release(); }
    }

    [HttpGet]
    public async Task<IActionResult> List(int page = 1, int pageSize = 10, string author = null, string title = null, string status = null, string format = null)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        RefAsync<int> total = 0;
        var query = db.Queryable<AudioExport>();
        if (!string.IsNullOrWhiteSpace(author))
        {
            author = author.Trim();
            query = query.Where(x => x.Author.Contains(author) || SqlFunc.Subqueryable<DouyinVideo>().Where(v => v.Id == x.VideoId && v.Author.Contains(author)).Any());
        }
        if (!string.IsNullOrWhiteSpace(title)) query = query.Where(x => x.VideoTitle.Contains(title.Trim()));
        if (!string.IsNullOrWhiteSpace(status)) query = query.Where(x => x.Status == status);
        if (!string.IsNullOrWhiteSpace(format)) query = query.Where(x => x.Format == format);
        var records = await query.OrderByDescending(x => x.CreatedAt)
            .OrderByDescending(x => x.Id).ToPageListAsync(page, pageSize, total);
        var ids = records.Select(x => x.VideoId).Distinct().ToList();
        if (ids.Count > 0)
        {
            var videos = await db.Queryable<DouyinVideo>().Where(x => ids.Contains(x.Id)).ToListAsync();
            foreach (var record in records)
                record.Author ??= videos.FirstOrDefault(x => x.Id == record.VideoId)?.Author;
        }
        return ApiResult.Success(new { records, total = total.Value });
    }

    [HttpGet("video/{videoId}")]
    public async Task<IActionResult> History(string videoId) => ApiResult.Success(
        await db.Queryable<AudioExport>().Where(x => x.VideoId == videoId).OrderByDescending(x => x.CreatedAt).ToListAsync());

    [HttpGet("{id}/download")]
    public async Task<IActionResult> Download(string id)
    {
        var task = await db.Queryable<AudioExport>().InSingleAsync(id);
        if (task == null || task.Status != "completed") return NotFound("音频尚未导出成功");

        string path;
        try
        {
            path = UserPathGuard.ValidateFile(worker.GetOutputPath(task), "音频导出路径");
        }
        catch (UserPathException)
        {
            return NotFound("音频文件已不存在");
        }

        if (!System.IO.File.Exists(path)) return NotFound("音频文件已不存在");
        var name = string.Concat((task.VideoTitle ?? "音频").Take(100).Select(c =>
            char.IsControl(c) || "<>:\"/\\|?*".Contains(c) ? '_' : c));
        return PhysicalFile(path, task.Format == "mp3" ? "audio/mpeg" : "audio/mp4", task.FileName ?? (name + "." + task.Format), true);
    }
}

