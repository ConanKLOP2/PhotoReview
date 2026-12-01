using PhotoReview.Core.Abstractions;
using PhotoReview.Core.Catalog;
using PhotoReview.Core.Localization;
using PhotoReview.Core.Model;
using PhotoReview.Core.Tests.Fakes;

namespace PhotoReview.Core.Tests.FileActions;

/// <summary>
/// RP-MUTATE-RESTAT-01 (Rust P-463): Move and Copy re-check the preflight fingerprint of the source right before the mutation,
/// so a file replaced or removed after the Prepared line is never moved or copied as if it were the file the user chose.
/// </summary>
public sealed class MutationRestatTests
{
    private static readonly DateTime Stamp = new(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc);
    private const string Source = @"C:\photos\a.jpg";
    private const string Dest = @"C:\photos\selected\a.jpg";
    private const string Jpeg = @"C:\photos\g.jpg";
    private const string Raw = @"C:\photos\g.cr2";
    private const string MovedRaw = @"C:\photos\selected\g.cr2";

    private static (InMemoryFileSystem Fs, OperationJournal Journal, FileActionService Service) CreateWorld()
    {
        var fs = new InMemoryFileSystem();
        fs.AddFile(Source, "photo", Stamp);
        fs.AddFile(Jpeg, "jpeg", Stamp);
        fs.AddFile(Raw, "raw data", Stamp);
        var journal = new OperationJournal(new AppPaths(@"C:\Users\test\AppData\Local"), fs, new FixedClock());
        return (fs, journal, new FileActionService(journal, fs, new FixedClock(), new CapacityBin(fs, long.MaxValue)));
    }

    /// <summary>Runs <paramref name="change"/> once, the moment the journal appends its Prepared line (after the preflight, before the mutation).</summary>
    private static void ChangeAfterPrepared(InMemoryFileSystem fs, Action change)
    {
        var done = false;
        fs.OpenAppendHook = _ =>
        {
            if (!done) { done = true; change(); }
            return null;
        };
    }

    [Theory]
    [InlineData(FileOperationType.Move)]
    [InlineData(FileOperationType.Copy)]
    public async Task ExecuteAsync_SourceReplacedAfterPrepared_IsNeitherMovedNorCopiedAndFailsWithVerifyError(FileOperationType operation)
    {
        var (fs, journal, service) = CreateWorld();
        ChangeAfterPrepared(fs, () => fs.AddFile(Source, "a different, longer photo", Stamp.AddMinutes(5)));

        var result = await service.ExecuteAsync(new FileActionRequest(Source, operation, "selected"));

        Assert.False(result.Succeeded);
        Assert.Equal(JournalErrors.VerifySizeChanged, journal.ReadFailedOperations().Single().ErrorCode);
        Assert.False(fs.FileExists(Dest));
        Assert.Equal(25, fs.GetFileStat(Source)!.Length);
    }

    [Theory]
    [InlineData(FileOperationType.Move)]
    [InlineData(FileOperationType.Copy)]
    public async Task ExecuteAsync_OnlyWriteTimeChangedAfterPrepared_IsRefused(FileOperationType operation)
    {
        var (fs, _, service) = CreateWorld();
        ChangeAfterPrepared(fs, () => fs.AddFile(Source, "photo", Stamp.AddSeconds(1))); // same size, new write time

        var result = await service.ExecuteAsync(new FileActionRequest(Source, operation, "selected"));

        Assert.False(result.Succeeded);
        Assert.False(fs.FileExists(Dest));
    }

    [Theory]
    [InlineData(FileOperationType.Move)]
    [InlineData(FileOperationType.Copy)]
    public async Task ExecuteAsync_SourceRemovedAfterPrepared_FailsWithSourceMissing(FileOperationType operation)
    {
        var (fs, journal, service) = CreateWorld();
        ChangeAfterPrepared(fs, () => fs.Delete(Source));

        var result = await service.ExecuteAsync(new FileActionRequest(Source, operation, "selected"));

        Assert.False(result.Succeeded);
        Assert.Equal(Tr.CoreFileActionSourceMissing(Source), result.Error);
        Assert.Single(journal.ReadFailedOperations());
        Assert.False(fs.FileExists(Dest));
    }

    [Theory]
    [InlineData(FileOperationType.Move)]
    [InlineData(FileOperationType.Copy)]
    public async Task ExecuteAsync_SourceUnchanged_StillSucceeds(FileOperationType operation)
    {
        var (fs, _, service) = CreateWorld();

        var result = await service.ExecuteAsync(new FileActionRequest(Source, operation, "selected"));

        Assert.True(result.Succeeded);
        Assert.True(fs.FileExists(Dest));
        Assert.Equal(operation == FileOperationType.Copy, fs.FileExists(Source));
    }

    [Theory]
    [InlineData(FileOperationType.Move)]
    [InlineData(FileOperationType.Copy)]
    public async Task ExecuteGroupAsync_SecondMemberReplacedWhileFirstIsMoved_StopsBeforeTouchingIt(FileOperationType operation)
    {
        var (fs, journal, service) = CreateWorld();
        // The first member's mutation edits the second member's source: it is no longer the file the manifest recorded.
        fs.MoveHook = (source, _) => { if (source == Jpeg) fs.AddFile(Raw, "edited meanwhile, longer", Stamp.AddMinutes(1)); return null; };
        fs.CopyHook = (source, _) => { if (source == Jpeg) fs.AddFile(Raw, "edited meanwhile, longer", Stamp.AddMinutes(1)); return null; };

        var result = await service.ExecuteGroupAsync(new CaptureGroupActionRequest(new CaptureGroup(Jpeg, Raw), operation, "selected"));

        Assert.False(result.Succeeded);
        Assert.False(fs.FileExists(MovedRaw));                 // the replaced member was never moved or copied
        Assert.Equal(24, fs.GetFileStat(Raw)!.Length);         // and the edited file is untouched
        Assert.True(fs.FileExists(Jpeg));                      // the first member is rolled back (Move) or still the original (Copy)
        Assert.Equal(new JournalCodedException(JournalErrors.VerifySizeChanged).Message, result.Error);
        // A Copy leaves its (complete) first copy for Recovery to judge, a Move is fully put back: either way the only reason on record is the verify error.
        Assert.All(journal.ReadPendingAndFailedOperations(), entry => Assert.Equal(JournalErrors.VerifySizeChanged, entry.ErrorCode));
    }

    private sealed class FixedClock : IClock
    {
        public DateTime UtcNow => Stamp;
    }

    private sealed class CapacityBin(InMemoryFileSystem fs, long capacity) : IRecycleBin
    {
        public void SendToRecycleBin(string path) => fs.Delete(path);
        public bool TryRestore(string originalPath, long expectedSize, DateTime expectedLastWriteUtc) => false;
        public bool FitsInRecycleBin(string path, long fileSize) => fileSize <= capacity;
    }
}
