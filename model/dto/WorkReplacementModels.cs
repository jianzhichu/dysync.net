namespace dy.net.model.dto;

public sealed class ReplacementMediaSource
{
    public bool IsImage { get; init; }
    public List<string> Urls { get; init; } = new();
    public List<string> PosterUrls { get; init; } = new();
}

public sealed class PreparedWorkReplacement
{
    public string VideoPath { get; set; }
    public string LocalVideoPath { get; set; }
    public string LocalDirectory { get; set; }
    public List<string> LocalArtifacts { get; set; } = new();
    public List<string> StoredArtifacts { get; set; } = new();
    public string FileHash { get; set; }
    public long FileSize { get; set; }
    public string Resolution { get; set; }
    public int IsMergeVideo { get; set; }
    public string VideoUrl { get; set; }
}

public sealed class ReplacementDownloadException : IOException
{
    public MediaDownloadResult Result { get; }
    public ReplacementDownloadException(MediaDownloadResult result) : base("未替换，原版本已保留：" + result.Message)
    {
        Result = new MediaDownloadResult
        {
            Success = false, ActualSavePath = result.ActualSavePath, FailureKind = result.FailureKind,
            HttpStatusCode = result.HttpStatusCode, SourceHost = result.SourceHost,
            AttemptedUrlCount = result.AttemptedUrlCount, RetryAfter = result.RetryAfter, Message = Message
        };
    }
}

