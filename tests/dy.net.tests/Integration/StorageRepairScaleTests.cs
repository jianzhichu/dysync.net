using dy.net.model.dto;
using dy.net.model.entity;
using dy.net.service;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace dy.net.tests.Integration;

[Collection("StorageRepair")]
public class StorageRepairScaleTests : SqliteTestBase
{
    private class InterruptAtCheckpoint : StorageRepairService
    {
        private readonly CancellationTokenSource cancellation;
        private readonly Func<StorageRepairProgress, bool> predicate;
        public InterruptAtCheckpoint(SqlSugar.ISqlSugarClient db, CancellationTokenSource cancellation, Func<StorageRepairProgress, bool> predicate)
            : base(db, new ConfigurationBuilder().Build()) { this.cancellation = cancellation; this.predicate = predicate; }
        protected override async Task SaveAsync(StorageRepairProgress progress)
        {
            await base.SaveAsync(progress);
            if (predicate(progress)) cancellation.Cancel();
        }
    }

    [Fact]
    public async Task FlatDirectoryWith1200WorksUsesBatchesAndResumesWithoutReindexing()
    {
        var root = Path.Combine(Path.GetTempPath(), "repair-scale-" + Guid.NewGuid()); Directory.CreateDirectory(root);
        try
        {
            var videos = new List<DouyinVideo>();
            for (int i = 0; i < 1200; i++)
            {
                var work = (7577370053222400000L + i).ToString(); var path = Path.Combine(root, work + ".mp4");
                File.WriteAllBytes(path, new byte[i + 1]);
                videos.Add(new() { Id = i.ToString("D8"), AwemeId = work, CookieId = "account", VideoSavePath = path, FileSize = 0 });
            }
            await Db.Insertable(new DouyinCookie { Id = "account", UserName = "test", SavePath = root }).ExecuteCommandAsync();
            await Db.Insertable(videos).ExecuteCommandAsync();
            int indexReads = 0; int indexResets = 0;
            Db.Aop.OnLogExecuting = (sql, _) =>
            {
                if (sql.Contains("dy_storage_repair_file", StringComparison.OrdinalIgnoreCase))
                {
                    if (sql.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase)) indexReads++;
                    if (sql.TrimStart().StartsWith("DELETE", StringComparison.OrdinalIgnoreCase)) indexResets++;
                }
            };
            using var cancellation = new CancellationTokenSource();
            var repair = new InterruptAtCheckpoint(Db, cancellation, state => state.Phase == "repair" && state.Processed >= 100);
            await repair.StartAsync(); await repair.RunAsync(cancellation.Token, new[] { root });
            var interrupted = await repair.GetAsync();
            Assert.Equal("repair", interrupted.Phase); Assert.Equal(100, interrupted.Processed);
            Assert.NotEmpty(interrupted.RepairCursor);
            indexResets = 0;
            var resumed = new StorageRepairService(Db, new ConfigurationBuilder().Build());
            await resumed.RunAsync(default, new[] { root });
            var result = await resumed.GetAsync();
            Assert.Equal("preview", result.Phase); Assert.Equal(1200, result.Processed); Assert.Equal(1200, result.Files);
            Assert.Equal(0, indexResets);
            Assert.True(indexReads < 150, $"Unexpected per-file database lookups: {indexReads}");
            await resumed.ConfirmAsync(new() { RunId = result.RunId, All = true });
            await resumed.RunAsync(default);
            Assert.Equal(720600, (await Db.Queryable<DouyinVideoStatistic>().InSingleAsync("global")).TotalFileSize);
            // Linux also stores physical mount references for the same work/path pair.
            var references = await Db.Queryable<StorageFileReference>().ToListAsync();
            Assert.Equal(
                videos.Select(x => (x.Id, x.VideoSavePath)).OrderBy(x => x.Id).ToArray(),
                references.Select(x => (Id: x.VideoId, x.Path)).Distinct().OrderBy(x => x.Id).ToArray());
            Assert.Equal(0, result.HashedFiles);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task SameSizeDifferentSamplesAvoidReadingWholeLargeFiles()
    {
        var root = Path.Combine(Path.GetTempPath(), "repair-sample-" + Guid.NewGuid()); Directory.CreateDirectory(root);
        try
        {
            for (int i = 0; i < 2; i++)
            {
                using var file = File.Create(Path.Combine(root, $"file-{i}.mp4"));
                file.SetLength(8L * 1024 * 1024); file.Position = 0; file.WriteByte((byte)(i + 1));
            }
            var repair = new StorageRepairService(Db, new ConfigurationBuilder().Build());
            await repair.StartAsync(); await repair.RunAsync(default, new[] { root });
            var result = await repair.GetAsync();
            Assert.Equal("preview", result.Phase); Assert.Equal(2, result.HashCandidates);
            Assert.Equal(0, result.HashedFiles); Assert.Equal(0, result.HashBytesRead);
            Assert.InRange(result.SampleBytesRead, 1, 2 * 3 * 65536);
            Assert.Equal(0, result.Deleted);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task IdenticalSamplesStillRequireFullHashBeforeAnyDeletion()
    {
        var root = Path.Combine(Path.GetTempPath(), "repair-fullhash-" + Guid.NewGuid()); Directory.CreateDirectory(root);
        try
        {
            for (int i = 0; i < 2; i++)
            {
                using var file = File.Create(Path.Combine(root, $"file-{i}.mp4"));
                file.SetLength(1024 * 1024); file.Position = 200000; file.WriteByte((byte)(i + 1));
            }
            var repair = new StorageRepairService(Db, new ConfigurationBuilder().Build());
            await repair.StartAsync(); await repair.RunAsync(default, new[] { root });
            var result = await repair.GetAsync();
            Assert.Equal("preview", result.Phase); Assert.Equal(2, result.HashedFiles);
            Assert.Equal(2 * 1024 * 1024, result.HashBytesRead); Assert.Equal(0, result.Deleted);
            Assert.Equal(2, Directory.GetFiles(root).Length);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task CrashAfterFileDeletionFinishesItsJournalWithoutDeletingTheKeeper()
    {
        var root = Path.Combine(Path.GetTempPath(), "repair-delete-resume-" + Guid.NewGuid()); Directory.CreateDirectory(root);
        try
        {
            File.WriteAllBytes(Path.Combine(root, "first.mp4"), new byte[7]); File.WriteAllBytes(Path.Combine(root, "second.mp4"), new byte[7]);
            using var cancellation = new CancellationTokenSource();
            var repair = new InterruptAtCheckpoint(Db, cancellation, state => state.Phase == "delete");
            await repair.StartAsync(); await repair.RunAsync(default, new[] { root });
            await repair.ConfirmAsync(new() { RunId = (await repair.GetAsync()).RunId, All = true });
            await repair.RunAsync(cancellation.Token);
            Assert.Equal("delete", (await repair.GetAsync()).Phase);
            var duplicate = await Db.Queryable<StorageRepairFile>().Where(x => x.Deduplicate).FirstAsync();
            Assert.NotNull(duplicate);
            await Db.Updateable<StorageRepairFile>().SetColumns(x => x.DeletePending == true).Where(x => x.Id == duplicate.Id).ExecuteCommandAsync();
            File.Delete(duplicate.Path); // Simulate the filesystem change before the database commit.
            var resumed = new StorageRepairService(Db, new ConfigurationBuilder().Build());
            await resumed.RunAsync(default, new[] { root });
            var result = await resumed.GetAsync();
            Assert.True(result.Phase == "complete", Newtonsoft.Json.JsonConvert.SerializeObject(result)); Assert.Equal(1, result.Deleted); Assert.Equal(7, result.DuplicateBytes);
            Assert.True(File.Exists(duplicate.CanonicalPath));
            Assert.Equal(1, await Db.Queryable<StorageRepairLog>().Where(x => x.Action == "deleted").CountAsync());
        }
        finally { Directory.Delete(root, true); }
    }
}
