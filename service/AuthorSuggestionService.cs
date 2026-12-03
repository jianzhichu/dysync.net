using dy.net.model.entity;
using SqlSugar;

namespace dy.net.service;

public sealed class AuthorSuggestionService
{
    private readonly ISqlSugarClient db;
    public AuthorSuggestionService(ISqlSugarClient db) { this.db = db; }

    public async Task<List<string>> SearchAsync(string keyword, string source = "videos", string accountId = null, int take = 10)
    {
        keyword = (keyword ?? "").Trim();
        if (keyword.Length > 100) keyword = keyword[..100];
        take = Math.Clamp(take, 1, 20);
        List<string> names;
        switch (source)
        {
            case "follows":
                names = await db.Queryable<DouyinFollowed>()
                    .Where(x => x.UperName != null && x.UperName != "")
                    .WhereIF(!string.IsNullOrWhiteSpace(accountId), x => x.mySelfId == accountId)
                    .WhereIF(keyword.Length > 0, x => x.UperName.Contains(keyword) || x.DouyinNo.Contains(keyword))
                    .GroupBy(x => x.UperName).OrderBy(x => x.UperName)
                    .Select(x => x.UperName).Take(take).ToListAsync();
                break;
            case "audio":
                names = await db.Queryable<AudioExport>()
                    .Where(x => x.Author != null && x.Author != "")
                    .WhereIF(keyword.Length > 0, x => x.Author.Contains(keyword))
                    .GroupBy(x => x.Author).OrderBy(x => x.Author)
                    .Select(x => x.Author).Take(take).ToListAsync();
                break;
            case "videos":
                names = await db.Queryable<DouyinVideo>()
                    .Where(x => x.Author != null && x.Author != "")
                    .WhereIF(!string.IsNullOrWhiteSpace(accountId), x => x.CookieId == accountId)
                    .WhereIF(keyword.Length > 0, x => x.Author.Contains(keyword))
                    .GroupBy(x => x.Author).OrderBy(x => x.Author)
                    .Select(x => x.Author).Take(take).ToListAsync();
                break;
            default: throw new ArgumentException("不支持的作者数据源");
        }
        return names.Select(name => name.Trim()).Where(name => name.Length > 0).Distinct().ToList();
    }
}
