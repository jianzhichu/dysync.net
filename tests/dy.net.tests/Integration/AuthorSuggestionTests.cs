using dy.net.model.entity;
using dy.net.service;
using Xunit;

namespace dy.net.tests.Integration;

public class AuthorSuggestionTests : SqliteTestBase
{
    private AuthorSuggestionService Service => new(Db);

    [Fact]
    public async Task FollowSuggestionsMatchDouyinNumberAndStayWithinAccount()
    {
        await Db.Insertable(new[]
        {
            new DouyinFollowed { Id = "1", SecUid = "u1", UperName = "Alice", DouyinNo = "12345", mySelfId = "a" },
            new DouyinFollowed { Id = "2", SecUid = "u2", UperName = "Another", DouyinNo = "12345", mySelfId = "b" },
            new DouyinFollowed { Id = "3", SecUid = "u3", UperName = "Alice", DouyinNo = "123456", mySelfId = "a" }
        }).ExecuteCommandAsync();
        Assert.Equal(new[] { "Alice" }, await Service.SearchAsync(" 123 ", "follows", "a"));
        Assert.Empty(await Service.SearchAsync("missing", "follows", "a"));
    }

    [Fact]
    public async Task VideoSuggestionsAreDistinctAndScopedToAccount()
    {
        await Db.Insertable(new[]
        {
            new DouyinVideo { Id = "1", Author = "Video Author", CookieId = "a" },
            new DouyinVideo { Id = "2", Author = "Video Author", CookieId = "a" },
            new DouyinVideo { Id = "3", Author = "Other Author", CookieId = "b" }
        }).ExecuteCommandAsync();
        Assert.Equal(new[] { "Video Author" }, await Service.SearchAsync("Author", "videos", "a"));
    }

    [Fact]
    public async Task AudioSuggestionsOnlyUseAudioRecordsAndLimitResults()
    {
        await Db.Insertable(Enumerable.Range(1, 25).Select(index => new AudioExport
        {
            Id = index.ToString(), VideoId = "v" + index, Author = "Audio " + index.ToString("D2"),
            Format = "m4a", Status = "completed"
        }).ToList()).ExecuteCommandAsync();
        Assert.Equal(10, (await Service.SearchAsync("Audio", "audio")).Count);
        Assert.Equal(20, (await Service.SearchAsync("", "audio", take: 1000)).Count);
        Assert.Empty(await Service.SearchAsync("Audio", "videos"));
    }
}
