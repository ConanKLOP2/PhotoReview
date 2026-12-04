using PhotoReview.Core.Abstractions;
using PhotoReview.Core.Catalog;
using PhotoReview.Core.Localization;
using PhotoReview.Core.Model;
using PhotoReview.Core.Tests.Fakes;

namespace PhotoReview.Core.Tests.FileActions;

/// <summary>
/// Mutation-testing gaps in the data-safety checks of the file actions: re-proving a file right before a retry mutates it,
/// group Move compensation, dismissing a rename that changed nothing, group Recovery verdicts and when a failed undo is
/// dropped. Fakes only; the real Recycle Bin is never touched.
/// </summary>
public sealed class FileActionDataSafetyMutationTests
{
    private static readonly DateTime Stamp = new(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);
    private const string Jpeg = @"C:\photos\a.jpg";
    private const string Raw = @"C:\photos\a.cr2";
    private const string MovedJpeg = @"C:\photos\selected\a.jpg";
    private const string Renamed = @"C:\photos\x.jpg";
    private const string Content = "jpeg";
    private const string LongerContent = "jpeg, edited";

    private readonly InMemoryFileSystem _fs = new();
    private readonly OperationJournal _journal;
    private readonly RecordingBin _bin;

    public FileActionDataSafetyMutationTests()
    {
        _journal = new OperationJournal(new AppPaths(@"C:\Users\test\AppData\Local"), _fs, new FixedClock());
        _bin = new RecordingBin(_fs);
    }

    private FileActionService Service() => new(_journal, _fs, new FixedClock(), _bin);

    /// <summary>Replaces <see cref="Jpeg"/> differing from the journaled file in size only or in write time only.</summary>
    private void ReplaceJpeg(bool sizeOnly)
    {
        if (sizeOnly) _fs.AddFile(Jpeg, LongerContent, Stamp);
        else _fs.AddFile(Jpeg, Content, Stamp.AddMinutes(1));
    }

    private void ReplaceJpegAfterPrepared(bool sizeOnly)
    {
        var done = false;
        _fs.OpenAppendHook = _ =>
        {
            if (!done) { done = true; ReplaceJpeg(sizeOnly); }
            return null;
        };
    }

    // ---- Recovery retry: the file is re-proved right before the mutation ----

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RetryAsync_GroupDeleteMemberReplacedAfterPrepared_IsNotRecycled(bool sizeOnly)
    {
        _fs.AddFile(Jpeg, Content, Stamp);
        _journal.Append(new JournalEntry("group-delete", FileOperationType.Recycle, JournalState.Failed, Jpeg, null,
            Content.Length, Stamp, Stamp, "x", GroupId: "capture",
            GroupMembers: [new JournalGroupMember(Jpeg, null, Content.Length, Stamp)]));
        var failed = Assert.Single(_journal.ReadFailedOperations());
        ReplaceJpegAfterPrepared(sizeOnly);

        var result = await new RecoveryRetryService(_journal, _fs, new FixedClock(), _bin).RetryMoveOrCopyAsync(failed);

        Assert.False(result.Succeeded);
        Assert.Empty(_bin.Recycled);
        Assert.True(_fs.FileExists(Jpeg));
    }

    [Theory]
    [InlineData(FileOperationType.Move, true)]
    [InlineData(FileOperationType.Move, false)]
    [InlineData(FileOperationType.Copy, true)]
    [InlineData(FileOperationType.Copy, false)]
    public async Task RetryAsync_SourceReplacedAfterPrepared_IsNeitherMovedNorCopied(FileOperationType operation, bool sizeOnly)
    {
        _fs.AddFile(Jpeg, Content, Stamp);
        _journal.Append(new JournalEntry("single", operation, JournalState.Failed, Jpeg, MovedJpeg,
            Content.Length, Stamp, Stamp, "x"));
        var failed = Assert.Single(_journal.ReadFailedOperations());
        ReplaceJpegAfterPrepared(sizeOnly);

        var result = await new RecoveryRetryService(_journal, _fs, new FixedClock(), _bin).RetryMoveOrCopyAsync(failed);

        Assert.False(result.Succeeded);
        Assert.Equal(Tr.CoreRecoverySourceChanged, result.Message);
        Assert.True(_fs.FileExists(Jpeg));
        Assert.False(_fs.FileExists(MovedJpeg));
    }

    // ---- Group Move compensation: a moved member that cannot be put back is counted ----

    [Theory]
    [InlineData(true)]  // a new file took the source path: both present
    [InlineData(false)] // the moved file vanished: neither present
    public async Task ExecuteGroupAsync_MovedMemberCannotBePutBack_IsReportedAsRollbackFailure(bool newFileAtSource)
    {
        _fs.AddFile(Jpeg, Content, Stamp);
        _fs.AddFile(Raw, "raw data", Stamp);
        const string failure = "simulated second-member failure";
        _fs.MoveHook = (source, _) =>
        {
            if (source != Raw) return null;
            if (newFileAtSource) _fs.AddFile(Jpeg, LongerContent, Stamp);
            else _fs.Delete(MovedJpeg);
            return new IOException(failure);
        };

        var result = await Service().ExecuteGroupAsync(
            new CaptureGroupActionRequest(new CaptureGroup(Jpeg, Raw), FileOperationType.Move, "selected"));

        Assert.False(result.Succeeded);
        Assert.Equal(Tr.CoreGroupActionRollbackFailed(failure, 1), result.Error);
        Assert.Single(_journal.ReadFailedOperations());
    }

    // ---- A failed rename is dismissed only when it provably changed nothing ----

    private async Task<FileActionResult> FailRename(Action duringRename)
    {
        _fs.AddFile(Jpeg, Content, Stamp);
        _fs.MoveHook = (_, _) =>
        {
            duringRename();
            return new IOException("simulated rename failure");
        };
        return await Service().RenameAsync(new RenameRequest(Jpeg, "x.jpg"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RenameAsync_FailsAndSourceWasReplaced_StaysInRecovery(bool sizeOnly)
    {
        var result = await FailRename(() => ReplaceJpeg(sizeOnly));

        Assert.False(result.Succeeded);
        Assert.Single(_journal.ReadFailedOperations());
    }

    [Fact]
    public async Task RenameAsync_FailsAndTargetHoldsAFileWithTheSourceIdentity_StaysInRecovery()
    {
        var result = await FailRename(() => _fs.AddFile(Renamed, Content, Stamp));

        Assert.False(result.Succeeded);
        Assert.Single(_journal.ReadFailedOperations());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RenameAsync_FailsAndAnUnrelatedFileTookTheTarget_IsDismissed(bool sizeOnly)
    {
        var result = await FailRename(() =>
        {
            if (sizeOnly) _fs.AddFile(Renamed, LongerContent, Stamp);
            else _fs.AddFile(Renamed, Content, Stamp.AddMinutes(1));
        });

        Assert.False(result.Succeeded);
        Assert.Empty(_journal.ReadFailedOperations());
        Assert.True(_fs.FileExists(Jpeg));
    }

    [Fact]
    public async Task RenameAsync_FailsAndTheSourceCannotBeInspected_StaysInRecoveryWithoutThrowing()
    {
        var result = await FailRename(() => _fs.StatHook = path => path == Jpeg ? new IOException("unreadable") : null);

        Assert.False(result.Succeeded);
        Assert.Single(_journal.ReadFailedOperations());
    }

    // ---- Group Recovery verdicts ----

    private static JournalEntry DeleteGroup() => new("group", FileOperationType.Recycle, JournalState.Failed, Jpeg, null,
        Content.Length, Stamp, Stamp, "x", GroupId: "capture", GroupMembers:
        [new JournalGroupMember(Jpeg, null, Content.Length, Stamp), new JournalGroupMember(Raw, null, Content.Length, Stamp)]);

    [Fact]
    public void Check_DeleteGroupWithAnUnreadableMemberAndAPresentOne_IsNotRetryable()
    {
        _fs.AddFile(Jpeg, Content, Stamp);
        _fs.AddFile(Raw, Content, Stamp);
        _fs.StatHook = path => path == Jpeg ? new UnauthorizedAccessException("denied") : null;

        var result = new RecoveryFileCheck(_fs).Check(DeleteGroup());

        Assert.Equal(RecoveryVerdict.NotRecycled, result.Verdict);
    }

    // ---- A failed permanent delete never claims the file is gone ----

    [Fact]
    public async Task ExecuteAsync_PermanentDeleteFails_DoesNotReportPermanentlyDeleted()
    {
        _fs.AddFile(Jpeg, Content, Stamp);
        _bin.HasRecycleBin = false;
        _bin.PermanentDeleteFails = true;

        var result = await Service().ExecuteAsync(
            new FileActionRequest(Jpeg, FileOperationType.Recycle, null!, AllowPermanentDelete: true));

        Assert.False(result.Succeeded);
        Assert.False(result.PermanentlyDeleted);
        Assert.True(_fs.FileExists(Jpeg));
    }

    // ---- A failed undo is dropped only when the file is provably back at its source ----

    private async Task<(UndoService Undo, UndoResult Result)> FailUndo(Action move)
    {
        _fs.AddFile(MovedJpeg, Content, Stamp);
        var undo = new UndoService(_journal, _fs, _bin, moveOverride: (_, _) =>
        {
            move();
            return Task.CompletedTask;
        }, clock: new FixedClock());
        undo.Register(new FileActionResult(true, FileOperationType.Move, Jpeg, MovedJpeg, Content.Length, Stamp, null));
        return (undo, await undo.UndoLastAsync());
    }

    [Fact]
    public async Task UndoLastAsync_MoveThrowsAfterReturningTheFile_StaysRetryable()
    {
        var (undo, result) = await FailUndo(() =>
        {
            _fs.Move(MovedJpeg, Jpeg);
            throw new IOException("reported failure after the rename");
        });

        Assert.False(result.Succeeded);
        Assert.NotNull(undo.LastUndoAction);
    }

    [Fact]
    public async Task UndoLastAsync_VerificationFailsWithTheFileStillAtTheDestination_StaysRetryable()
    {
        var (undo, result) = await FailUndo(() => _fs.Copy(MovedJpeg, Jpeg)); // a move that left its source behind

        Assert.False(result.Succeeded);
        Assert.NotNull(undo.LastUndoAction);
    }

    [Fact]
    public async Task UndoLastAsync_VerificationFailsWithTheFileAtNeitherPath_StaysRetryable()
    {
        var (undo, result) = await FailUndo(() => _fs.Delete(MovedJpeg));

        Assert.False(result.Succeeded);
        Assert.NotNull(undo.LastUndoAction);
    }

    private sealed class FixedClock : IClock
    {
        public DateTime UtcNow => Stamp;
    }

    private sealed class RecordingBin(InMemoryFileSystem fs) : IRecycleBin
    {
        public bool HasRecycleBin { get; set; } = true;
        public bool PermanentDeleteFails { get; set; }
        public List<string> Recycled { get; } = [];

        public bool CanRecycle(string path) => HasRecycleBin;
        public void SendToRecycleBin(string path)
        {
            Recycled.Add(path);
            fs.Delete(path);
        }

        public void DeletePermanently(string path)
        {
            if (PermanentDeleteFails) throw new IOException("simulated delete failure");
            fs.Delete(path);
        }

        public bool TryRestore(string originalPath, long expectedSize, DateTime expectedLastWriteUtc) => false;
        public bool FitsInRecycleBin(string path, long fileSize) => true;
    }
}
