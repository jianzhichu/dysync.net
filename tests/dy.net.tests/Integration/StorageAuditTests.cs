using dy.net.model.entity;
using dy.net.service;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace dy.net.tests.Integration;

public class StorageAuditTests : SqliteTestBase
{
    [Fact]
    public async Task LargeDirectoryCrossesAllBatchBoundariesAndCapsDetails()
    {
        var root = Path.Combine(Path.GetTempPath(), "audit-batch-" + Guid.NewGuid()); Directory.CreateDirectory(root);
        try
        {
            var videos = new List<DouyinVideo>();
            for (var i = 1; i <= 1250; i++)
            {
                var path = Path.Combine(root, i.ToString("D5") + ".mp4");
                File.WriteAllBytes(path, new byte[i]);
                videos.Add(new() { Id = i.ToString("D5"), VideoSavePath = path, FileSize = i });
            }
            await Db.Insertable(new DouyinCookie { Id = "account", UserName = "audit", SavePath = root }).ExecuteCommandAsync();
            await Db.Insertable(videos).ExecuteCommandAsync();
            var audit = new StorageAuditService(Db, new StorageRepairService(Db, new ConfigurationBuilder().Build()));
            var report = await audit.AuditAsync(null, 2, default);
            Assert.True(report.Complete); Assert.Equal(1250, report.DirectoryFiles); Assert.Equal(781875, report.DirectoryBytes);
            Assert.Equal(report.DatabaseWorkBytes, report.WorkReferenceBytes); Assert.Equal(0, report.NonWorkBytes);
            Assert.Equal(0, report.MissingWorkReferences);
            var samples = Assert.Single(report.Categories).LargestFiles;
            Assert.Equal(new long[] { 1250, 1249 }, samples.Select(x => x.Bytes));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task AuditExplainsAllBytesAndRepeatedReferencesWithoutChangingBusinessData()
    {
        var root = Path.Combine(Path.GetTempPath(), "audit-test-" + Guid.NewGuid()); Directory.CreateDirectory(root);
        try
        {
            string Add(string relative, int bytes) { var path = Path.Combine(root, relative); Directory.CreateDirectory(Path.GetDirectoryName(path)); File.WriteAllBytes(path, new byte[bytes]); return path; }
            var main = Add("main.mp4", 100); var cover = Add("poster.jpg", 7);
            Add("main.nfo", 5); var avatar = Add(Path.Combine(".actors", "actor.jpg"), 3);
            var orphan = Add("orphan.mp4", 11); Add(Path.Combine("db", "data.db"), 13);
            Add("image.jpg", 17); Add("unknown.bin", 19); var audio = Add("export.mp3", 23);
            await Db.Insertable(new DouyinCookie { Id = "account", UserName = "audit", SavePath = root }).ExecuteCommandAsync();
            await Db.Insertable(new[] {
                new DouyinVideo { Id = "a", VideoSavePath = main, VideoCoverSavePath = cover, AuthorAvatar = avatar, FileSize = 999 },
                new DouyinVideo { Id = "b", VideoSavePath = main, FileSize = 888 },
                new DouyinVideo { Id = "c", VideoSavePath = Path.Combine(root,"missing.mp4") }
            }).ExecuteCommandAsync();
            await Db.Insertable(new AudioExport { Id = "audio", VideoId = "a", Format = "mp3", Status = "completed", CreatedAt = DateTime.UtcNow, OutputPath = audio }).ExecuteCommandAsync();
            var repair = new StorageRepairService(Db, new ConfigurationBuilder().Build());
            var audit = new StorageAuditService(Db, repair);
            var report = await audit.AuditAsync(null, 1, default);
            Assert.True(report.Complete, string.Join(";", report.ErrorSamples)); Assert.Equal(198, report.DirectoryBytes); Assert.Equal(9, report.DirectoryFiles);
            Assert.Equal(107, report.WorkUniqueBytes); Assert.Equal(207, report.WorkReferenceBytes); Assert.Equal(100, report.RepeatedWorkReferenceBytes);
            Assert.Equal(91, report.NonWorkBytes); Assert.Equal(-9, report.DirectoryMinusWorkReferenceBytes);
            Assert.Equal(1887, report.DatabaseWorkBytes); Assert.Equal(1, report.MissingWorkReferences);
            Assert.Equal(198, report.Categories.Sum(x => x.Bytes)); Assert.Equal(198, report.Roots.Sum(x => x.Bytes));
            Assert.Equal(198, Assert.Single(report.Roots).Categories.Sum(x => x.Bytes));
            Assert.Equal(orphan, Assert.Single(report.Categories.Single(x => x.Category == "unreferenced_media").LargestFiles).Path);
            Assert.Equal(3, report.Categories.Single(x => x.Category == "actor_avatar").Bytes);
            Assert.Equal(13, report.Categories.Single(x => x.Category == "application_data").Bytes);
            Assert.Equal(23, report.Categories.Single(x => x.Category == "other_database_reference").Bytes);
            Assert.Equal(999, (await Db.Queryable<DouyinVideo>().InSingleAsync("a")).FileSize);
            Assert.Equal(0, await Db.Queryable<StorageRepairLog>().CountAsync()); Assert.True(File.Exists(orphan));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task AuditSupportsSubdirectoriesAndRejectsPathsOutsideConfiguredStorage()
    {
        var root = Path.Combine(Path.GetTempPath(), "audit-scope-" + Guid.NewGuid()); var sub = Path.Combine(root, "sub"); Directory.CreateDirectory(sub);
        try
        {
            var inside = Path.Combine(sub, "inside.mp4"); var outside = Path.Combine(root, "outside.mp4");
            File.WriteAllBytes(inside, new byte[4]); File.WriteAllBytes(outside, new byte[5]);
            await Db.Insertable(new DouyinCookie { Id = "account", UserName = "audit", SavePath = root }).ExecuteCommandAsync();
            await Db.Insertable(new[] { new DouyinVideo { Id = "a", VideoSavePath = inside, FileSize = 4 }, new DouyinVideo { Id = "b", VideoSavePath = outside, FileSize = 5 } }).ExecuteCommandAsync();
            var audit = new StorageAuditService(Db, new StorageRepairService(Db, new ConfigurationBuilder().Build()));
            var report = await audit.AuditAsync(sub, 0, default);
            Assert.Equal(4, report.DirectoryBytes); Assert.Equal(9, report.DatabaseWorkBytes); Assert.Equal(1, report.OutsideScopeWorkReferences);
            Assert.All(report.Categories, x => Assert.Empty(x.LargestFiles));
            await Assert.ThrowsAsync<ArgumentException>(() => audit.AuditAsync(Path.GetTempPath(), 1, default));
        }
        finally { Directory.Delete(root, true); }
    }
}
