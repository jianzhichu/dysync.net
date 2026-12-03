using dy.net.model.entity;

namespace dy.net.model.dto
{
    public class AppConfigImportDto
    {
        public int schemaVersion { get; set; } = 2;
        public DateTimeOffset exportedAt { get; set; } = DateTimeOffset.UtcNow;
        public List<DouyinCollectCate> categories { get; set; }

        public List<DouyinFollowed> follows { get; set; }

        public AppConfig conf { get; set; }

        public List<DouyinCookie> cookies { get; set; }
    }
}
