using PhotoReview.Core.Abstractions;
using PhotoReview.Core.Model;
using PhotoReview.Core.Tests.Fakes;

namespace PhotoReview.Core.Tests.FileActions;

/// <summary>
/// RP-UNDO-RECYCLE-JOURNAL-01 (Rust P-464): undoing a single Recycle is journaled Prepared -> Committed/Failed (as a one-member undo
/// group, the shape Reconcile and Recovery already settle for an undo of a Recycle), before the Recycle Bin is touched.
/// </summary>
public sealed class UndoSingleRecycleJournalTests
{
    private static readonly DateTime Stamp = new(2026, 11, 30, 9, 0, 0, DateTimeKind.Utc);
    private const string Source = @"C:\photos\deleted.jpg";

    private sealed class Clock : IClock
    {
        public DateTime UtcNow => Stamp;
    }

    private sealed class Bin : IRecycleBin
    {
        public bool RestoreResult { get; set; } = true;
        public Exception? Throw { get; set; }
        public Action? OnRestore { get; set; }
        public int RestoreCalls { get; private set; }
        public InMemoryFileSystem? Files { get; set; }
        public void SendToRecycleBin(string path) => throw new NotSupportedException();

        public bool TryRestore(string originalPath, long expectedSize, DateTime expectedLastWriteUtc)
        {
            RestoreCalls++;
            OnRestore?.Invoke();
            if (Throw is not null) throw Throw;
            if (RestoreResult) Files?.AddFile(originalPath, new string('x', checked((int)expectedSize)), expectedLastWriteUtc);
            return RestoreResult;
        }
    }

    private readonly InMemoryFileSystem _fs = new();
    private readonly Bin _bin = new();
    private readonly OperationJournal _journal;
    private readonly UndoService _undo;

    public UndoSingleRecycleJournalTests()
    {
        _bin.Files = _fs;
        _journal = new OperationJournal(new AppPaths(@"C:\Users\test\AppData\Local"), _fs, new Clock());
        _undo = new UndoService(_journal, _fs, _bin, new FileActionService(_journal, _fs, new Clock(), _bin));
        _undo.Register(new FileActionResult(true, FileOperationType.Recycle, Source, null, 100, Stamp, null));
    }

    [Fact]
    public async Task Undo_WritesAPreparedUndoLineBeforeTheBinIsTouched()
    {
        JournalEntry? seen = null;
        _bin.OnRestore = () => seen = Assert.Single(_journal.ReadPendingOperations());

        var result = await _undo.UndoLastAsync();

        Assert.True(result.Succeeded);
        Assert.NotNull(seen);
        Assert.Equal(FileOperationType.Recycle, seen!.Type);
        Assert.True(seen.Undo);
        Assert.Equal(Source, Assert.Single(seen.GroupMembers!).Source);
        Assert.Empty(_journal.ReadPendingAndFailedOperations()); // and it ended Committed
    }

    [Fact]
    public async Task Undo_WhenTheRestoreFails_LeavesAFailedUndoLineAndKeepsTheAction()
    {
        _bin.RestoreResult = false;

        var result = await _undo.UndoLastAsync();

        Assert.False(result.Succeeded);
        var failed = Assert.Single(_journal.ReadFailedOperations());
        Assert.Equal(JournalState.Failed, failed.State);
        Assert.True(failed.Undo);
        Assert.NotNull(_undo.LastUndoAction); // still retryable
    }

    [Fact]
    public async Task Undo_FailedThenRetrySucceeds_LeavesNoPendingOrFailedLine()
    {
        _bin.RestoreResult = false;
        Assert.False((await _undo.UndoLastAsync()).Succeeded);
        Assert.Single(_journal.ReadFailedOperations());

        _bin.RestoreResult = true;
        var retry = await _undo.UndoLastAsync();

        Assert.True(retry.Succeeded);
        Assert.Empty(_journal.ReadPendingAndFailedOperations()); // the earlier Failed line is superseded, not orphaned
        Assert.Null(_undo.LastUndoAction);
    }

    [Fact]
    public async Task Undo_RepeatedFailures_KeepASingleFailedLine()
    {
        _bin.RestoreResult = false;

        Assert.False((await _undo.UndoLastAsync()).Succeeded);
        Assert.False((await _undo.UndoLastAsync()).Succeeded);
        Assert.False((await _undo.UndoLastAsync()).Succeeded);

        Assert.Single(_journal.ReadFailedOperations());
    }

    [Fact]
    public async Task Undo_WhenTheBinThrows_IsJournaledFailed()
    {
        _bin.Throw = new IOException("shell unavailable");

        var result = await _undo.UndoLastAsync();

        Assert.False(result.Succeeded);
        Assert.Equal(Source, Assert.Single(_journal.ReadFailedOperations()).Source);
    }

    [Fact]
    public async Task Undo_WhenTheJournalCannotBeWritten_NeverTouchesTheBin()
    {
        _fs.OpenAppendHook = _ => new IOException("journal unavailable");

        var result = await _undo.UndoLastAsync();

        Assert.False(result.Succeeded);
        Assert.Equal(0, _bin.RestoreCalls);
        Assert.NotNull(_undo.LastUndoAction);
    }

    [Fact]
    public async Task Undo_WhenAnotherFileSitsAtTheSource_WritesNoJournalLine()
    {
        _fs.AddFile(Source, "a newer file", Stamp);

        var result = await _undo.UndoLastAsync();

        Assert.False(result.Succeeded);
        Assert.Equal(0, _bin.RestoreCalls);
        Assert.Empty(_journal.ReadPendingAndFailedOperations());
    }
}
