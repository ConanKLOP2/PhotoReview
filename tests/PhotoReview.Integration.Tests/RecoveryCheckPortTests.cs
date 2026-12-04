using System.IO;
using System.Reflection;
using PhotoReview.App.Presenters;
using PhotoReview.Core.Abstractions;
using PhotoReview.Core.IO;
using PhotoReview.Core.Model;
using PhotoReview.Integration.Tests.Infrastructure;

namespace PhotoReview.Integration.Tests;

/// <summary>
/// The Recovery live check on real temp files and the physical file system, driven through
/// <see cref="RecoveryWindowPresenter"/> on a UI-thread dispatcher: read-only guarantee, overlapping re-check (RV-T61)
/// and the details model of a group row that is being checked again.
/// </summary>
[Trait("Category", "UI")]
[Collection("GlobalState")]
public sealed class RecoveryCheckPortTests
{
    private static readonly DateTime Stamp = new(2026, 3, 4, 5, 6, 7, DateTimeKind.Utc);

    /// <summary>Entries in several verdict states; index order: CanRetry, AlreadyDone, Lost, Conflict, RecycleUnverifiable.</summary>
    private static List<JournalEntry> SampleEntries(string root)
    {
        static string Make(string path, int size)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, new byte[size]);
            File.SetLastWriteTimeUtc(path, Stamp);
            return path;
        }

        JournalEntry Entry(string id, FileOperationType type, JournalState state, string src, string? dst, int size, string? error = null, string? code = null) =>
            new(id, type, state, src, dst, size, Stamp, Stamp, error, code);

        var retrySrc = Make(Path.Combine(root, "shots", "retry-me.jpg"), 2048);
        var doneDst = Make(Path.Combine(root, "keep", "already-there.jpg"), 4096);
        var conflictSrc = Make(Path.Combine(root, "shots", "conflict.jpg"), 1000);
        var conflictDst = Make(Path.Combine(root, "keep", "conflict.jpg"), 1000);
        return
        [
            Entry("1", FileOperationType.Move, JournalState.Failed, retrySrc, Path.Combine(root, "gone-folder", "retry-me.jpg"), 2048, "The process cannot access the file"),
            Entry("2", FileOperationType.Move, JournalState.Prepared, Path.Combine(root, "shots", "already-there.jpg"), doneDst, 4096, "Pending operation could not be confirmed", JournalErrors.PendingUnconfirmed),
            Entry("3", FileOperationType.Copy, JournalState.Failed, Path.Combine(root, "shots", "vanished.jpg"), Path.Combine(root, "keep", "vanished.jpg"), 3000),
            Entry("4", FileOperationType.Move, JournalState.Failed, conflictSrc, conflictDst, 1000),
            Entry("5", FileOperationType.Recycle, JournalState.Prepared, Path.Combine(root, "shots", "recycled.jpg"), null, 500),
        ];
    }

    private sealed class CheckView : IRecoveryCheckView
    {
        public List<bool> RecheckEnabled { get; } = [];
        public int Completed { get; private set; }
        public void SetCheckStatus(string text) { }
        public void SetRecheckEnabled(bool enabled) => RecheckEnabled.Add(enabled);
        public void CheckCompleted() => Completed++;
    }

    /// <summary>Forwards everything to the real file system; <see cref="OnGetFileStat"/> may block the calling (worker) thread.</summary>
    public class HookedFileSystem : DispatchProxy
    {
        public IFileSystem Inner { get; set; } = null!;
        public Action<string>? OnGetFileStat { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod!.Name == nameof(IFileSystem.GetFileStat)) OnGetFileStat?.Invoke((string)args![0]!);
            try { return targetMethod.Invoke(Inner, args); }
            catch (TargetInvocationException ex) { throw ex.InnerException!; }
        }
    }

    [Fact]
    public async Task Recheck_WhileACheckIsRunning_OldRunNeverReEnablesTheButtonOrCompletes()
    {
        using var temp = new PhotoReview.TestSupport.TempRoot("recovery-recheck-overlap");
        var entries = SampleEntries(temp.Path);
        var lastSource = entries[^1].Source; // the run blocks while checking the LAST row, so it finishes its loop once released
        var hits = 0;
        using var releaseFirst = new ManualResetEventSlim();
        using var releaseSecond = new ManualResetEventSlim();
        var firstBlocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondBlocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fs = DispatchProxy.Create<IFileSystem, HookedFileSystem>();
        var hooked = (HookedFileSystem)(object)fs;
        hooked.Inner = new PhysicalFileSystem();
        hooked.OnGetFileStat = path =>
        {
            if (!string.Equals(path, lastSource, StringComparison.OrdinalIgnoreCase)) return;
            switch (Interlocked.Increment(ref hits))
            {
                case 1: firstBlocked.TrySetResult(); Assert.True(releaseFirst.Wait(TimeSpan.FromSeconds(60))); break;
                case 2: secondBlocked.TrySetResult(); Assert.True(releaseSecond.Wait(TimeSpan.FromSeconds(60))); break;
            }
        };
        await StaTestHost.RunAsync(async () =>
        {
            var presenter = new RecoveryWindowPresenter(entries, fileSystem: fs);
            var view = new CheckView();

            var first = presenter.RunChecksAsync(view);
            await firstBlocked.Task.WaitAsync(TimeSpan.FromSeconds(60));

            var second = presenter.RunChecksAsync(view); // "Re-check" while the first run is still checking
            await secondBlocked.Task.WaitAsync(TimeSpan.FromSeconds(60));

            releaseFirst.Set(); // the superseded run now finishes its last row
            await first;
            Assert.Equal([false, false], view.RecheckEnabled); // only the newest run may re-enable Re-check
            Assert.Equal(0, view.Completed);

            releaseSecond.Set();
            await second;
            Assert.Equal([false, false, true], view.RecheckEnabled); // exactly once
            Assert.Equal(1, view.Completed);
            Assert.All(presenter.Rows, row => Assert.NotNull(row.Check));
        });
    }

    [Fact]
    public async Task Check_RunTwice_DoesNotModifyOrTouchAnyFile()
    {
        using var temp = new PhotoReview.TestSupport.TempRoot("recovery-readonly");
        var entries = SampleEntries(temp.Path);
        var before = Snapshot(temp.Path);
        await StaTestHost.RunAsync(async () =>
        {
            var presenter = new RecoveryWindowPresenter(entries);
            await presenter.RunChecksAsync(new CheckView());
            await presenter.RunChecksAsync(new CheckView()); // Re-check
            Assert.Equal(
                [RecoveryVerdict.CanRetry, RecoveryVerdict.AlreadyDone, RecoveryVerdict.Lost, RecoveryVerdict.Conflict, RecoveryVerdict.RecycleUnverifiable],
                presenter.Rows.Select(r => r.Check!.Verdict).ToArray());
        });
        Assert.Equal(before, Snapshot(temp.Path));
    }

    [Fact]
    public async Task Details_OfAGroupRowBeingRechecked_ShowSourceAndDestinationAgain()
    {
        using var temp = new PhotoReview.TestSupport.TempRoot("recovery-group-panels");
        var jpg = Path.Combine(temp.Path, "shots", "pair.jpg");
        var raw = Path.Combine(temp.Path, "shots", "pair.cr3");
        var members = new[]
        {
            new JournalGroupMember(jpg, Path.Combine(temp.Path, "keep", "pair.jpg"), 10, Stamp),
            new JournalGroupMember(raw, Path.Combine(temp.Path, "keep", "pair.cr3"), 100, Stamp),
        };
        var group = new JournalEntry("g", FileOperationType.Move, JournalState.Failed, jpg, members[0].Destination, 10, Stamp, Stamp,
            GroupId: "g", GroupMembers: members);
        await StaTestHost.RunAsync(async () =>
        {
            var presenter = new RecoveryWindowPresenter([group]);
            await presenter.RunChecksAsync(new CheckView());
            var row = presenter.Rows[0];
            Assert.False(RecoveryWindowPresenter.Details(row).SourceVisible); // group rows list their members instead

            // A recheck clears the selected group row's result: the "checking" details must show source/destination again.
            row.SetResult(null);
            var details = RecoveryWindowPresenter.Details(row);

            Assert.True(details.SourceVisible);
            Assert.Equal(jpg, details.Source!.Path);
            Assert.True(details.DestinationVisible);
            Assert.Null(details.GroupMembers);
        });
    }

    /// <summary>Every entry with its size, last-write stamp and content hash, so a rewrite or touch is visible, not just a rename.</summary>
    private static string[] Snapshot(string root) =>
        Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories)
            .Select(path =>
            {
                var relative = Path.GetRelativePath(root, path);
                if (Directory.Exists(path))
                    return $"{relative}|dir|{Directory.GetLastWriteTimeUtc(path).Ticks}";
                var info = new FileInfo(path);
                var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));
                return $"{relative}|{info.Length}|{info.LastWriteTimeUtc.Ticks}|{hash}";
            })
            .Order(StringComparer.Ordinal)
            .ToArray();
}
