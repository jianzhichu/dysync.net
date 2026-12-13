using dy.net.model.entity;
using dy.net.service;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace dy.net.tests.Integration;

[Collection("StorageRepair")]
public class StorageRepairUnreferencedTests : SqliteTestBase
{
    [Fact]
    public async Task PreviewProtectsWorksAndExportsAndDeletesOnlyConfirmedMedia()
    {
        var root = Path.Combine(Path.GetTempPath(), "orphan-" + Guid.NewGuid()); Directory.CreateDirectory(root);
        try
        {
            var paths = new[] { "S01E01.mp4", "S01E02.mp4", "S01E03.mp4", "S01E04.mp4", "export.m4a", "S01E01.nfo", "S01E01-thumb.jpg" }.Select(x => Path.Combine(root, x)).ToArray();
            for (var i = 0; i < paths.Length; i++) File.WriteAllBytes(paths[i], new byte[i + 10]);
            await Db.Insertable(new DouyinVideo { Id = "work", VideoSavePath = paths[2] }).ExecuteCommandAsync();
            await Db.Insertable(new AudioExport { Id = "export", VideoId = "work", Format = "m4a", OutputPath = paths[4], Status = "completed" }).ExecuteCommandAsync();
            var repair = new StorageRepairService(Db, new ConfigurationBuilder().Build());
            await repair.StartAsync(); await repair.RunAsync(default, new[] { root });
            var plans = await Db.Queryable<StorageRepairLog>().Where(x => x.Action == "plan_orphan").ToListAsync();
            Assert.Equal(3, plans.Count);
            Assert.All(paths, x => Assert.True(File.Exists(x)));
            var chosen = plans.Single(x => x.Before == paths[0]);
            await repair.ConfirmAsync(new() { RunId = (await repair.GetAsync()).RunId, Ids = new() { chosen.Id } });
            await repair.RunAsync(default);
            Assert.False(File.Exists(paths[0]));
            Assert.All(paths.Skip(1), x => Assert.True(File.Exists(x)));
            Assert.Equal(1, (await repair.GetAsync()).UnreferencedDeleted);
            Assert.Equal(10, (await repair.GetAsync()).UnreferencedDeletedBytes);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task NewReferencesAndChangedFilesAreRetainedAfterConfirmation()
    {
        var root = Path.Combine(Path.GetTempPath(), "orphan-" + Guid.NewGuid()); Directory.CreateDirectory(root);
        try
        {
            var referenced = Path.Combine(root, "referenced.mp4"); var changed = Path.Combine(root, "changed.mp4");
            File.WriteAllBytes(referenced, new byte[10]); File.WriteAllBytes(changed, new byte[11]);
            var repair = new StorageRepairService(Db, new ConfigurationBuilder().Build());
            await repair.StartAsync(); await repair.RunAsync(default, new[] { root });
            var plans = await Db.Queryable<StorageRepairLog>().Where(x => x.Action == "plan_orphan").ToListAsync();
            Assert.Equal(2, plans.Count);
            await Db.Insertable(new DouyinVideo { Id = "new", VideoSavePath = referenced }).ExecuteCommandAsync();
            File.WriteAllBytes(changed, new byte[12]);
            await repair.ConfirmAsync(new() { RunId = (await repair.GetAsync()).RunId, Ids = plans.Select(x => x.Id).ToList() }); await repair.RunAsync(default);
            Assert.True(File.Exists(referenced)); Assert.True(File.Exists(changed));
            Assert.Equal(0, (await repair.GetAsync()).UnreferencedDeleted);
            Assert.Equal(2, await Db.Queryable<StorageRepairLog>().Where(x => x.Action == "orphan_retained").CountAsync());
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task ReferencesThroughAnotherMountProtectPhysicalFile()
    {
        var root = Path.Combine(Path.GetTempPath(), "orphan-alias-" + Guid.NewGuid());
        var mix = Path.Combine(root, "mix"); var mix2 = Path.Combine(root, "mix2"); Directory.CreateDirectory(mix); Directory.CreateDirectory(mix2);
        try
        {
            var path = Path.Combine(mix, "S01E80.mp4"); File.WriteAllBytes(path, new byte[10]);
            // Simulate two bind mounts without requiring an actual mount on the test host.
            await Db.Insertable(new DouyinVideo { Id = "work", VideoSavePath = Path.Combine(mix2, "S01E80.mp4") }).ExecuteCommandAsync();
            var repair = new AliasedRepair(Db, mix, mix2);
            await repair.StartAsync(); await repair.RunAsync(default, new[] { mix, mix2 });
            Assert.Equal(0, await Db.Queryable<StorageRepairLog>().Where(x => x.Action == "plan_orphan").CountAsync());
            Assert.True(File.Exists(path));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task DeleteAllUnreferencedIsSeparateFromRepairAllAndChecksEveryPage()
    {
        var root = Path.Combine(Path.GetTempPath(), "orphan-pages-" + Guid.NewGuid()); Directory.CreateDirectory(root);
        try
        {
            // Distinct lengths avoid hashing duplicates; the orphan list exceeds one DB/UI page.
            for (var i = 1; i <= 105; i++) File.WriteAllBytes(Path.Combine(root, $"S01E{i:000}.mp4"), new byte[i]);
            var missingPath = Path.Combine(root, "7577370053222403355.mp4");
            await Db.Insertable(new DouyinVideo { Id = "missing", AwemeId = "7577370053222403355", VideoSavePath = missingPath }).ExecuteCommandAsync();
            var repair = new StorageRepairService(Db, new ConfigurationBuilder().Build());
            await repair.StartAsync(); await repair.RunAsync(default, new[] { root });
            var state = await repair.GetAsync(); Assert.Equal(105, state.UnreferencedPending);
            await repair.ConfirmAsync(new() { RunId = state.RunId, All = true, OnlyUnreferenced = true }); await repair.RunAsync(default);
            Assert.NotNull(await Db.Queryable<DouyinVideo>().InSingleAsync("missing"));
            Assert.Empty(Directory.GetFiles(root));
            Assert.Equal(105, (await repair.GetAsync()).UnreferencedDeleted);
            Assert.Equal(0, (await repair.GetAsync()).UnreferencedPending);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task ConfirmedDeletionResumesJournalAndReadonlyFileIsRetained()
    {
        var root = Path.Combine(Path.GetTempPath(), "orphan-journal-" + Guid.NewGuid());
        var writable = Path.Combine(root, "mix"); var readOnly = Path.Combine(root, "mix2"); Directory.CreateDirectory(writable); Directory.CreateDirectory(readOnly);
        try
        {
            var deleted = Path.Combine(writable, "gone.mp4"); var retained = Path.Combine(readOnly, "keep.mp4");
            File.WriteAllBytes(deleted, new byte[10]); File.WriteAllBytes(retained, new byte[11]);
            var repair = new AliasedRepair(Db, writable, readOnly, readOnly: true);
            await repair.StartAsync(); await repair.RunAsync(default, new[] { writable, readOnly });
            var state = await repair.GetAsync();
            await repair.ConfirmAsync(new() { RunId = state.RunId, All = true, OnlyUnreferenced = true });
            await Db.Updateable<StorageRepairFile>().SetColumns(x => x.DeletePending == true).Where(x => x.Path == deleted).ExecuteCommandAsync();
            File.Delete(deleted); // Simulate a crash between file removal and the transaction recording success.
            await repair.RunAsync(default);
            Assert.Equal("complete", (await repair.GetAsync()).Phase);
            Assert.Equal(1, (await repair.GetAsync()).UnreferencedDeleted);
            Assert.True(File.Exists(retained));
            Assert.Equal(1, await Db.Queryable<StorageRepairLog>().Where(x => x.Action == "orphan_retained").CountAsync());
        }
        finally { Directory.Delete(root, true); }
    }

    private class AliasedRepair : StorageRepairService
    {
        private readonly string[] mounts;
        public AliasedRepair(SqlSugar.ISqlSugarClient db, string mix, string mix2, bool readOnly = false) : base(db, new ConfigurationBuilder().Build())
        { mounts = new[] { $"1 0 8:1 /media {mix} rw - ext4 /dev/test rw", $"2 0 8:1 /media {mix2} {(readOnly ? "ro" : "rw")} - ext4 /dev/test rw" }; }
        protected override IEnumerable<string> MountLines() => mounts;
    }
}
