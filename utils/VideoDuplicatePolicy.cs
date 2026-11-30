using dy.net.model.dto;
using dy.net.model.entity;
using Newtonsoft.Json;
namespace dy.net.utils;

public static class VideoDuplicatePolicy
{
    public static bool ShouldDownload(AppConfig config, DouyinVideo existing, DouyinCookie cookie, VideoTypeEnum current, bool fileExists)
    {
        if (existing == null) return true;
        var promote = cookie.UseCollectFolder && current == VideoTypeEnum.dy_custom_collect && existing.ViedoType == VideoTypeEnum.dy_collects;
        // Do not chase files that the user deliberately moved while record-only deduplication is enabled.
        if (config.SkipFileExistenceCheck && !(promote && fileExists)) return false;
        if (!fileExists) return !existing.OnlyImgOrOnlyMp3;
        if (cookie.UseCollectFolder && current == VideoTypeEnum.dy_collects && existing.ViedoType == VideoTypeEnum.dy_custom_collect) return false;
        if (promote) return true;
        if (!config.AutoDistinct) return true;
        if (current == existing.ViedoType) return false;
        List<PriorityLevelDto> priorities = null;
        try { priorities = JsonConvert.DeserializeObject<List<PriorityLevelDto>>(config.PriorityLevel ?? "[]"); }
        catch (JsonException) { }
        int Rank(VideoTypeEnum type)
        {
            if (type == VideoTypeEnum.dy_mix) return -2;
            if (type == VideoTypeEnum.dy_series) return -1;
            if (type == VideoTypeEnum.dy_custom_collect) type = VideoTypeEnum.dy_collects;
            return priorities?.FirstOrDefault(p => p.Id == (int)type)?.Sort ?? type switch
            { VideoTypeEnum.dy_favorite => 1, VideoTypeEnum.dy_collects => 2, VideoTypeEnum.dy_follows => 3, _ => int.MaxValue };
        }
        return Rank(current) < Rank(existing.ViedoType);
    }
}
