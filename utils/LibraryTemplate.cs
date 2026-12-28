using dy.net.model.entity;

namespace dy.net.utils
{
    /// <summary>
    /// 库管理的文件命名模板渲染。变量均为小写，未识别的占位符原样保留。
    /// </summary>
    public static class LibraryTemplate
    {
        public static string Render(string template, DouyinVideo video)
        {
            if (string.IsNullOrWhiteSpace(template) || video == null)
            {
                return string.Empty;
            }

            var created = video.CreateTime == default ? video.SyncTime : video.CreateTime;
            return template
                .Replace("{author}", video.Author ?? string.Empty)
                .Replace("{title}", video.VideoTitle ?? string.Empty)
                .Replace("{id}", video.AwemeId ?? string.Empty)
                .Replace("{awemeId}", video.AwemeId ?? string.Empty)
                .Replace("{date}", created.ToString("yyyy-MM-dd"))
                .Replace("{year}", created.ToString("yyyy"))
                .Replace("{month}", created.ToString("MM"))
                .Replace("{resolution}", video.Resolution ?? string.Empty);
        }
    }
}
