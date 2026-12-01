using PhotoReview.Core.Abstractions;
using PhotoReview.Core.Model;
using PhotoReview.Core.Tests.Fakes;

namespace PhotoReview.Core.Tests.FileActions;

/// <summary>
/// RP-RECONCILE-GROUP-BIN-01 (Rust P-465 (2)): a Prepared GROUP Recycle is reconciled like a single one (P-331): every member whose
/// source is gone must be in the Recycle Bin, unless it was a deliberate permanent delete. A line an older build already committed is
/// never re-judged against the bin (the user may have emptied it).
/// </summary>
public sealed class JournalGroupRecycleBinReconcileTests
{
    private static readonly AppPaths Paths = new(@"C:\Users\test\AppData\Local");
    private static readonly DateTime Stamp = new(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc);
    private const string Jpeg = @"C:\photos\a.jpg";
    private const string Raw = @"C:\photos\a.cr2";

    private sealed class Clock : IClock
    {
        public DateTime UtcNow => Stamp;
    }

    private sealed class QueryableBin(Func<string, bool> contains) : IRecycleBin
    {
        public List<string> Asked { get; } = [];
        public void SendToRecycleBin(string path) => throw new NotSupportedException();
        public bool TryRestore(string originalPath, long expectedSize, DateTime expectedLastWriteUtc) => throw new NotSupportedException();
        public bool ContainsRecycledItem(string originalPath, long expectedSize, DateTime expectedLastWriteUtc)
        {
            Asked.Add(originalPath);
            return contains(originalPath);
        }
    }

    private static JournalEntry Group(JournalState state, bool permanentRaw = false) =>
        new("g", FileOperationType.Recycle, state, Jpeg, null, 4, Stamp, Stamp,
            GroupId: "capture-g",
            GroupMembers: [new(Jpeg, null, 4, Stamp), new(Raw, null, 8, Stamp, Permanent: permanentRaw)]);

    private static OperationJournal Create(InMemoryFileSystem fs, IRecycleBin? bin) => new(Paths, fs, new Clock(), recycleBin: bin);

    [Fact]
    public void Reconcile_AllMembersGoneAndInBin_IsCommitted()
    {
        var bin = new QueryableBin(_ => true);
        var journal = Create(new InMemoryFileSystem(), bin);
        journal.Append(Group(JournalState.Prepared));

        var entry = Assert.Single(journal.ReconcilePendingOperations());

        Assert.Equal(JournalState.Committed, entry.State);
        Assert.Equal(2, bin.Asked.Count);
    }

    [Fact]
    public void Reconcile_AMemberGoneButNotInBin_IsFailedPendingUnconfirmed()
    {
        var bin = new QueryableBin(path => path == Jpeg);
        var journal = Create(new InMemoryFileSystem(), bin);
        journal.Append(Group(JournalState.Prepared));

        var entry = Assert.Single(journal.ReconcilePendingOperations());

        Assert.Equal(JournalState.Failed, entry.State);
        Assert.Equal(JournalErrors.PendingUnconfirmed, entry.ErrorCode);
    }

    [Fact]
    public void Reconcile_AMemberStillThere_KeepsTheSourceStillExistsCode()
    {
        var fs = new InMemoryFileSystem();
        fs.AddFile(Raw, "raw data", Stamp);
        var journal = Create(fs, new QueryableBin(_ => true));
        journal.Append(Group(JournalState.Prepared));

        var entry = Assert.Single(journal.ReconcilePendingOperations());

        Assert.Equal(JournalState.Failed, entry.State);
        Assert.Equal(JournalErrors.SourceStillExistsAfterRecovery, entry.ErrorCode);
    }

    [Fact]
    public void Reconcile_PermanentMemberIsNotLookedUpInTheBin()
    {
        var bin = new QueryableBin(path => path == Jpeg);
        var journal = Create(new InMemoryFileSystem(), bin);
        journal.Append(Group(JournalState.Prepared, permanentRaw: true));

        var entry = Assert.Single(journal.ReconcilePendingOperations());

        Assert.Equal(JournalState.Committed, entry.State);
        Assert.Equal([Jpeg], bin.Asked);
    }

    [Fact]
    public void Reconcile_WithoutABin_StaysAsBefore()
    {
        var journal = Create(new InMemoryFileSystem(), bin: null);
        journal.Append(Group(JournalState.Prepared));

        Assert.Equal(JournalState.Committed, Assert.Single(journal.ReconcilePendingOperations()).State);
    }

    [Fact]
    public void Reconcile_BinCannotBeAsked_LeavesTheGroupPrepared()
    {
        var journal = Create(new InMemoryFileSystem(), new QueryableBin(_ => throw new IOException("shell unavailable")));
        journal.Append(Group(JournalState.Prepared));

        Assert.Empty(journal.ReconcilePendingOperations());
        Assert.Equal("g", Assert.Single(journal.ReadPendingOperations()).Id);
    }

    [Fact]
    public void Repair_OfAnOlderBuildCommittedGroup_NeverAsksTheBin()
    {
        var bin = new QueryableBin(_ => false); // the user emptied the bin since
        var journal = Create(new InMemoryFileSystem(), bin);
        var prepared = Group(JournalState.Prepared);
        journal.Append(prepared);
        journal.Append(prepared with { State = JournalState.Committed, TimestampUtc = Stamp.AddSeconds(30), GroupId = null, GroupMembers = null });

        journal.ReconcilePendingOperations();

        Assert.Empty(bin.Asked);
        Assert.Empty(journal.ReadFailedOperations());
    }
}
