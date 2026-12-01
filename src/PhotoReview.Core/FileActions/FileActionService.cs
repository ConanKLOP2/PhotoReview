using PhotoReview.Core.Abstractions;
using PhotoReview.Core.Catalog;
using PhotoReview.Core.IO;
using PhotoReview.Core.Localization;
using PhotoReview.Core.Model;

namespace PhotoReview.Core.FileActions;

/// <summary>
/// Dịch vụ điều phối thực thi các thao tác tệp tin (Move, Copy, Recycle) kèm ghi nhật ký (OperationJournal)
/// và cổng bảo vệ tránh thao tác đồng thời (INV-4).
/// </summary>
public sealed class FileActionService
{
    private readonly OperationJournal _journal;
    private readonly IFileSystem _fileSystem;
    private readonly IClock _clock;
    private readonly IRecycleBin _recycleBin;
    private readonly Func<string, string, Task>? _moveOverride;

    private readonly InProgressGate _gate = new();

    public FileActionService(
        OperationJournal journal,
        IFileSystem fileSystem,
        IClock clock,
        IRecycleBin recycleBin,
        Func<string, string, Task>? moveOverride = null)
    {
        _journal = journal ?? throw new ArgumentNullException(nameof(journal));
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _recycleBin = recycleBin ?? throw new ArgumentNullException(nameof(recycleBin));
        _moveOverride = moveOverride;
    }

    /// <summary>
    /// Cho biết hiện tại có thao tác tệp tin nào đang chạy hay không.
    /// </summary>
    public bool IsBusy => _gate.IsBusy;

    /// <summary>
    /// Thử khóa cổng thao tác tệp tin (INV-4). Trả về lease nếu khóa được (Dispose lease để mở cổng), null nếu đang bận.
    /// Only the lease holder can release the gate (RP-GATE-END-01); there is no public End().
    /// </summary>
    public InProgressGate.Lease? TryBegin() => _gate.TryBegin();

    /// <summary>
    /// Q-R8: true when a Recycle of <paramref name="path"/> cannot go to a Recycle Bin (removable/network/unknown drive), i.e.
    /// it would be a PERMANENT delete. Callers use it to decide whether the user must confirm (and whether the setting applies).
    /// </summary>
    public bool LacksRecycleBin(string path) => !_recycleBin.CanRecycle(path);

    /// <summary>
    /// Executes one capture-group operation. Every member is preflighted before the group manifest is journaled;
    /// the manifest is Prepared before the first mutation and remains one Recovery item if any member fails.
    /// </summary>
    public async Task<CaptureGroupActionResult> ExecuteGroupAsync(
        CaptureGroupActionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Group);
        var groupId = Guid.NewGuid().ToString("N");
        var gate = TryBegin();
        if (gate is null)
        {
            return new(false, true, request.Operation, groupId, null, [], Tr.CoreFileActionBusy);
        }

        JournalTransaction? tx = null;
        List<JournalGroupMember> manifest = [];
        var missingSources = new List<string>();
        // Members whose operation finished and verified, and the one being processed when the failure hit: the inputs of
        // the compensation below (Copy: delete the copies this operation made; Move: put the moved files back).
        var done = new List<JournalGroupMember>();
        JournalGroupMember? inFlight = null;
        // Ownership of the in-flight Copy destination: only the proof the copy implementation raised when it created the file
        // counts (R01). It is never assumed before the copy runs, nor inferred from a throw, a length or the preflight.
        var inFlightCopyProof = new CopyCreationProof();
        // R01b: destination -> what it looked like right after this operation created it (size + write time). The compensation deletes a
        // copy only while it is still exactly that file; a foreign replacement (even of the same size) or an unobserved copy is kept.
        var createdCopies = new Dictionary<string, FileStat>(StringComparer.OrdinalIgnoreCase);
        // Folders THIS call created for the destination (deepest first); removed again only if the journal's Prepared line cannot be written.
        IReadOnlyList<string> createdDestinationFolders = [];
        try
        {
            if (request.Group.Paths.Count < 2)
                throw new IOException(Tr.CoreFileActionGroupNeedsTwoPaths);
            if (request.Operation is not (FileOperationType.Move or FileOperationType.Copy or FileOperationType.Recycle))
                throw new NotSupportedException(Tr.CoreFileActionUnsupportedOperation(request.Operation));

            var renames = request.DestinationFileNames;
            if (renames is not null && request.Operation != FileOperationType.Move)
                throw new NotSupportedException(Tr.CoreFileActionUnsupportedOperation(request.Operation));
            var members = new List<JournalGroupMember>(request.Group.Paths.Count);
            var alreadyNamed = new List<string>();
            string? destinationFolder = null;
            if (renames is null && request.Operation is FileOperationType.Move or FileOperationType.Copy)
            {
                if (string.IsNullOrWhiteSpace(request.Destination))
                    throw new IOException(Tr.CoreFileActionNoDestination);
                if (ActionDestinationPolicy.Validate(request.Destination) != ActionDestinationCheck.Ok)
                    throw new JournalCodedException(JournalErrors.DestinationOutsideSource);
                var firstSourceFolder = Path.GetFullPath(Path.GetDirectoryName(request.Group.Paths[0]) ?? string.Empty);
                destinationFolder = Path.GetFullPath(Path.IsPathRooted(request.Destination)
                    ? request.Destination
                    : Path.Combine(firstSourceFolder, request.Destination));
                if (IsSamePath(destinationFolder, firstSourceFolder))
                    throw new IOException(Tr.CoreFileActionSameFolder);
                if (!Path.IsPathRooted(request.Destination)
                    && !destinationFolder.StartsWith(firstSourceFolder.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
                        StringComparison.OrdinalIgnoreCase))
                    throw new JournalCodedException(JournalErrors.DestinationOutsideSource);
            }

            var imagePaths = request.Group.ImagePaths.ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var source in request.Group.Paths)
            {
                cancellationToken.ThrowIfCancellationRequested();
                // A stale group: a partner (RAW/JPEG/XMP) vanished outside the app. It is skipped and reported instead of
                // making the whole capture un-actionable; the action then covers the members that still exist.
                var stat = _fileSystem.GetFileStat(source);
                if (stat is null)
                {
                    missingSources.Add(source);
                    continue;
                }
                string? destination = null;
                if (destinationFolder is not null)
                {
                    var sourceFolder = Path.GetFullPath(Path.GetDirectoryName(source) ?? string.Empty);
                    if (!Path.IsPathRooted(request.Destination!)
                        && !string.Equals(sourceFolder, Path.GetFullPath(Path.GetDirectoryName(request.Group.Paths[0]) ?? string.Empty), StringComparison.OrdinalIgnoreCase))
                        throw new JournalCodedException(JournalErrors.DestinationOutsideSource);
                    destination = Path.Combine(destinationFolder, Path.GetFileName(source));
                    if (_fileSystem.FileExists(destination))
                        throw new IOException(Tr.CoreFileActionDestinationExists(destination));
                    if (!Path.IsPathRooted(request.Destination!)
                        && ActionDestinationPolicy.ValidateNoEscapeViaReparsePoint(sourceFolder, destination, _fileSystem) != ActionDestinationCheck.Ok)
                        throw new JournalCodedException(JournalErrors.DestinationOutsideSource);
                }
                else if (renames is not null)
                {
                    // FEAT-RENAME: same-folder rename of this member. Each target is validated like a single rename; a case-only
                    // target is judged by the stored spelling, never by a case-insensitive FileExists (CaseOnlyRename).
                    if (!renames.TryGetValue(source, out var newName) || !IsUsableRenameTarget(newName))
                        throw new IOException(Tr.CoreFileActionRenameInvalidName(newName ?? Path.GetFileName(source)));
                    destination = Path.Combine(Path.GetDirectoryName(source) ?? string.Empty, newName);
                    var (conflict, named) = CaseOnlyRename.ProbeTarget(_fileSystem, source, destination);
                    if (conflict) throw new IOException(Tr.CoreFileActionDestinationExists(destination));
                    if (named || string.Equals(source, destination, StringComparison.Ordinal))
                    {
                        alreadyNamed.Add(source); // already carries the requested spelling: nothing to do for this member
                        continue;
                    }
                }

                var permanent = false;
                if (request.Operation == FileOperationType.Recycle)
                {
                    permanent = !_recycleBin.CanRecycle(source);
                    if (permanent && !request.AllowPermanentDelete)
                        throw new IOException(Tr.CoreRecycleUnsupportedDrive(Path.GetFileName(source)));
                }

                members.Add(new JournalGroupMember(source, destination, stat.Length, stat.LastWriteUtc, permanent));
            }

            if (renames is not null)
            {
                // Targets must not collide with each other nor take the name of another member that is about to be renamed.
                var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var member in members)
                {
                    if (!targets.Add(member.Destination!))
                        throw new IOException(Tr.CoreFileActionDestinationExists(member.Destination!));
                }

                foreach (var member in members)
                {
                    if (members.Any(other => !ReferenceEquals(other, member)
                            && string.Equals(other.Source, member.Destination, StringComparison.OrdinalIgnoreCase)))
                        throw new IOException(Tr.CoreFileActionDestinationExists(member.Destination!));
                }

                if (members.Count == 0 && alreadyNamed.Count > 0)
                    return new(true, false, request.Operation, groupId, null, [], null, SkippedMissing: missingSources.Count > 0 ? missingSources : null);
            }

            // Only a sidecar left (or nothing): the photo itself is gone, there is nothing to act on.
            if (!members.Concat(alreadyNamed.Select(path => new JournalGroupMember(path, null, 0, DateTime.MinValue)))
                    .Any(member => imagePaths.Contains(member.Source)))
            {
                var gone = missingSources.FirstOrDefault(imagePaths.Contains) ?? request.Group.Paths[0];
                throw new FileNotFoundException(Tr.CoreFileActionSourceMissing(gone), gone);
            }

            if (request.Operation == FileOperationType.Recycle)
            {
                // F-WIN-2 for the whole capture: the bin of a volume must hold ALL of that volume's members together,
                // otherwise the shell deletes the overflow permanently while the journal says "recycle".
                if (RecycleBinCapacity.FirstOverflow(_recycleBin, members) is { } overflow)
                    throw new IOException(Tr.CoreRecycleBinCannotHold(Path.GetFileName(overflow.Source)));
            }
            manifest = members;

            if (destinationFolder is not null) createdDestinationFolders = CreateDestinationFolder(destinationFolder);
            var firstMember = manifest[0];
            var prepared = new JournalEntry(
                Guid.NewGuid().ToString("N"), request.Operation, JournalState.Prepared,
                firstMember.Source, firstMember.Destination, firstMember.Size, firstMember.LastWriteUtc, _clock.UtcNow,
                Permanent: manifest.All(member => member.Permanent) && manifest.Any(member => member.Permanent) ? true : null,
                GroupId: groupId, GroupMembers: manifest);
            tx = new JournalTransaction(_journal, _clock, prepared);
            await tx.BeginAsync().ConfigureAwait(false);

            foreach (var member in manifest)
            {
                cancellationToken.ThrowIfCancellationRequested();
                // RP-MUTATE-RESTAT-01 (Rust P-463): the manifest holds the preflight fingerprint; a member replaced or removed since
                // then must not be moved or copied as if it were still that file. Checked before it counts as in flight.
                if (request.Operation is FileOperationType.Move or FileOperationType.Copy)
                    VerifySourceUnchanged(member.Source, member.Destination, member.Size, member.LastWriteUtc);
                inFlight = member;
                inFlightCopyProof = new CopyCreationProof();
                if (request.Operation == FileOperationType.Copy)
                {
                    // Create-new copy: a file that appeared after the preflight is never overwritten and never claimed as ours,
                    // so the compensation cannot delete it. Only the copy implementation's proof of creation makes the destination
                    // ours: a throw before it created anything (e.g. the source vanished) leaves a foreign destination untouched.
                    var proof = inFlightCopyProof;
                    var created = await Task.Run(() => _fileSystem.TryCopyNew(member.Source, member.Destination!, proof), cancellationToken)
                        .ConfigureAwait(false);
                    if (!created)
                        throw new IOException(Tr.CoreFileActionDestinationExists(member.Destination!));
                    var copied = _fileSystem.GetFileStat(member.Destination!);
                    if (copied is not null) createdCopies[member.Destination!] = copied;
                    VerifyGroupDestination(member, copied);
                }
                else if (request.Operation == FileOperationType.Move)
                {
                    // A cross-volume Move is copy + delete and can leave a partial destination, but File.Move gives no proof that THIS
                    // call created it (D-06): a stat before the Move or a shorter length cannot tell it from a foreign file that
                    // appeared meanwhile. So a failed in-flight Move never deletes its destination; Recovery judges the leftover.
                    if (_moveOverride is not null)
                        await _moveOverride(member.Source, member.Destination!).ConfigureAwait(false);
                    else
                        await Task.Run(() => _fileSystem.Move(member.Source, member.Destination!), cancellationToken).ConfigureAwait(false);
                    VerifyGroupMove(member);
                }
                else if (member.Permanent)
                {
                    await Task.Run(() => _recycleBin.DeletePermanently(member.Source), cancellationToken).ConfigureAwait(false);
                    if (_fileSystem.FileExists(member.Source)) throw new JournalCodedException(JournalErrors.SourceStillExistsAfterRecovery);
                }
                else
                {
                    await Task.Run(() => _recycleBin.SendToRecycleBin(member.Source), cancellationToken).ConfigureAwait(false);
                    if (_fileSystem.FileExists(member.Source)) throw new JournalCodedException(JournalErrors.SourceStillExistsAfterRecovery);
                }
                done.Add(member);
                inFlight = null;
            }

            tx.MarkMutationCompleted();
            var committed = tx.Commit(out var commitError);
            var complete = manifest.Select(member => new CaptureGroupMemberResult(member, true, false)).ToArray();
            return new(true, false, request.Operation, groupId, committed, complete, null,
                JournalPersisted: commitError is null, JournalError: commitError,
                PermanentlyDeleted: request.Operation == FileOperationType.Recycle && manifest.Any(member => member.Permanent),
                SkippedMissing: missingSources.Count > 0 ? missingSources : null);
        }
        catch (Exception ex)
        {
            // Failed before the Prepared line exists (e.g. the journal cannot be written): nothing was moved or copied, so the empty
            // folder this call just created must not stay behind. Never throws; the original failure below is unchanged.
            if (tx is not { IsPrepared: true }) RemoveCreatedEmptyFolders(createdDestinationFolders);
            try
            {
                // Compensate first (the outcome decides what the journal says), then inspect the real state.
                var stuck = 0;
                if (tx is { IsPrepared: true } && request.Operation is FileOperationType.Move or FileOperationType.Copy)
                {
                    stuck = await Task.Run(() => request.Operation == FileOperationType.Copy
                        ? RemoveCreatedCopies(done, inFlight, inFlightCopyProof.DestinationCreated, createdCopies)
                        : RestoreMovedMembers(done, inFlight)).ConfigureAwait(false);
                }

                var states = manifest.Select(member => InspectGroupMember(request.Operation, member, ex.Message)).ToArray();
                // Only the message shown to the user carries the (localized) rollback note; the journal always keeps the ORIGINAL
                // failure (invariant code + English text, so Recovery can localize it).
                var message = stuck > 0 ? Tr.CoreGroupActionRollbackFailed(ex.Message, stuck) : ex.Message;

                // Fully rolled back = every member is provably back in its original state (source untouched, nothing at the
                // destination). Nothing is left to retry, so it is not a Recovery item (an unconditional Failed record would
                // offer "retry" for an operation the user cancelled that left the disk unchanged).
                var rolledBack = stuck == 0 && states.Length > 0 && tx is { IsPrepared: true }
                    && request.Operation is FileOperationType.Move or FileOperationType.Copy
                    && states.All(state => state is { StateKnown: true, Completed: false, Conflict: false, SourceExists: true, DestinationExists: false });
                string? journalError = null;
                var failed = rolledBack ? tx!.DismissRolledBack(out journalError) : tx?.Fail(ex, out journalError);
                return new(false, false, request.Operation, groupId, failed, states, message,
                    JournalPersisted: journalError is null,
                    JournalError: journalError,
                    PermanentlyDeleted: request.Operation == FileOperationType.Recycle && states.Any(member => member.Completed && member.Member.Permanent),
                    SkippedMissing: missingSources.Count > 0 ? missingSources : null);
            }
            catch (Exception compensationFailure) when (compensationFailure is not OutOfMemoryException)
            {
                // The compensation or the state inspection itself failed with a type it does not expect (a fake, a filter driver, ...).
                // It must not escape to the caller: no outcome line is written, so the Prepared line stays and startup reconcile judges
                // the disk later; every member is reported as not completed with an unproven state (never as cleanly rolled back).
                var unknown = manifest.Select(member => new CaptureGroupMemberResult(member, false, true, ex.Message, StateKnown: false)).ToArray();
                return new(false, false, request.Operation, groupId, null, unknown,
                    Tr.CoreGroupActionRollbackFailed(ex.Message, manifest.Count),
                    PermanentlyDeleted: false,
                    SkippedMissing: missingSources.Count > 0 ? missingSources : null);
            }
        }
        finally
        {
            tx?.Dispose();
            gate.Dispose();
        }
    }

    /// <summary>
    /// Creates <paramref name="destinationFolder"/> and returns the folders this call actually brought into existence (deepest
    /// first): the folder itself and any missing parents. A folder that already existed is never in the list, so the failure cleanup
    /// cannot remove something that was not ours.
    /// </summary>
    private List<string> CreateDestinationFolder(string destinationFolder)
    {
        var missing = new List<string>();
        for (var folder = Path.TrimEndingDirectorySeparator(destinationFolder);
             !string.IsNullOrEmpty(folder) && !_fileSystem.DirectoryExists(folder);
             folder = Path.GetDirectoryName(folder))
        {
            missing.Add(folder);
        }

        _fileSystem.CreateDirectory(destinationFolder);
        return missing;
    }

    /// <summary>
    /// Best-effort cleanup of folders this call created: each is removed only while it is empty (the file system refuses a folder with
    /// content), deepest first, stopping at the first one that stays. Any error is swallowed so it can never mask the original failure.
    /// </summary>
    private void RemoveCreatedEmptyFolders(IReadOnlyList<string> createdFolders)
    {
        foreach (var folder in createdFolders)
        {
            try
            {
                if (!_fileSystem.TryDeleteEmptyDirectory(folder)) return;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return;
            }
        }
    }

    /// <summary>
    /// Copy compensation: deletes the destination files this operation created so a failed or cancelled Copy leaves no
    /// half capture behind (and a re-run is not blocked by the "destination exists" preflight). A verified copy is only
    /// deleted while it is still exactly the file observed right after its copy (size and write time, R01b), so a replacement made
    /// later is reported as not cleaned up instead of deleted; the member being copied when the failure hit is only touched
    /// when <see cref="IFileSystem.TryCopyNew"/> proved this operation created its destination AND it is still the observed file
    /// (so it is our partial file, never a foreign one that appeared between the preflight and the copy or replaced it afterwards).
    /// Sources and the Recycle Bin are never touched. Returns how many files could not be cleaned up.
    /// </summary>
    private int RemoveCreatedCopies(
        IReadOnlyList<JournalGroupMember> done, JournalGroupMember? inFlight, bool inFlightDestinationIsOurs,
        Dictionary<string, FileStat> createdCopies)
    {
        var stuck = 0;
        foreach (var member in done.Reverse())
        {
            try
            {
                var stat = _fileSystem.GetFileStat(member.Destination!);
                if (stat is null) continue;
                if (!createdCopies.TryGetValue(member.Destination!, out var created)
                    || stat.Length != member.Size || !PartialDestinationCleanup.IsSameFile(stat, created))
                {
                    stuck++;
                    continue;
                }
                _fileSystem.Delete(member.Destination!);
                if (_fileSystem.FileExists(member.Destination!)) stuck++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                stuck++;
            }
        }

        if (inFlight?.Destination is { } partial && inFlightDestinationIsOurs)
        {
            try
            {
                if (_fileSystem.GetFileStat(partial) is { } now)
                {
                    if (!createdCopies.TryGetValue(partial, out var created) || !PartialDestinationCleanup.IsSameFile(now, created))
                    {
                        stuck++; // not the file this operation created (or never observed): kept for the user
                    }
                    else
                    {
                        _fileSystem.Delete(partial);
                        if (_fileSystem.FileExists(partial)) stuck++;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                stuck++;
            }
        }

        return stuck;
    }

    /// <summary>
    /// Move compensation: puts members that were already moved back to their sources so a failed or cancelled Move does
    /// not leave a split pair. A member is moved back only when that is provably safe: its source is absent and its
    /// destination is still the file that was moved (same size and last-write time). Anything else (a new file at the
    /// source, an edited or vanished destination) is left alone. A plain file-system move is used, not the forward Move
    /// override. The member being moved when the failure hit (a cross-volume Move is copy + delete) may have left a partial
    /// copy at its destination while its source is still there: it is never deleted (D-06), because File.Move gives no proof
    /// that this operation created it, so it cannot be told from a foreign file; Recovery judges the leftover. Returns how many
    /// already-moved members could not be put back.
    /// </summary>
    private int RestoreMovedMembers(IReadOnlyList<JournalGroupMember> done, JournalGroupMember? inFlight)
    {
        var stuck = 0;
        var candidates = new List<(JournalGroupMember Member, bool WasDone)>();
        if (inFlight is not null) candidates.Add((inFlight, false));
        foreach (var member in done.Reverse()) candidates.Add((member, true));

        foreach (var (member, wasDone) in candidates)
        {
            try
            {
                var source = CaseOnlyRename.StatAs(_fileSystem, member.Source, member.Destination);
                var destination = CaseOnlyRename.StatAs(_fileSystem, member.Destination!, member.Source);
                if (source is not null && destination is null) continue; // already back
                if (source is not null || destination is null)
                {
                    // Both present (a conflict) or neither (lost): only a finished member counts as "could not be put back".
                    if (wasDone) stuck++;
                    continue;
                }

                // RV-C01: destination-side compare, tolerant of a destination volume that rounds the write time (FAT 2 s).
                if (!FileFingerprint.MatchesMovedDestination(destination, member.Size, member.LastWriteUtc))
                {
                    stuck++;
                    continue;
                }

                _fileSystem.Move(member.Destination!, member.Source);
                var back = _fileSystem.GetFileStat(member.Source);
                if (back is null || back.Length != member.Size || CaseOnlyRename.ExistsAs(_fileSystem, member.Destination!, member.Source)) stuck++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                stuck++;
            }
        }

        return stuck;
    }

    /// <summary>
    /// RP-MUTATE-RESTAT-01 (Rust P-463): the source must still be exactly the file the preflight saw (size and write time on the same
    /// volume, so an exact compare). A missing source is the usual source-missing error; a replaced one is the coded verify error.
    /// Throws before anything is mutated; the journal line then ends Failed and a Recovery retry re-judges the file.
    /// </summary>
    private void VerifySourceUnchanged(string source, string? destination, long size, DateTime lastWriteUtc)
    {
        var stat = CaseOnlyRename.StatAs(_fileSystem, source, destination)
            ?? throw new FileNotFoundException(Tr.CoreFileActionSourceMissing(source), source);
        if (stat.Length != size || stat.LastWriteUtc != lastWriteUtc)
            throw new JournalCodedException(JournalErrors.VerifySizeChanged);
    }

    private static void VerifyGroupDestination(JournalGroupMember member, FileStat? destination)
    {
        if (destination is null || destination.Length != member.Size)
            throw new JournalCodedException(JournalErrors.VerifySizeChanged);
    }

    private void VerifyGroupMove(JournalGroupMember member)
    {
        if (CaseOnlyRename.ExistsAs(_fileSystem, member.Source, member.Destination)) throw new JournalCodedException(JournalErrors.MoveSourceNotRemoved);
        VerifyGroupDestination(member, _fileSystem.GetFileStat(member.Destination!));
    }

    private CaptureGroupMemberResult InspectGroupMember(FileOperationType operation, JournalGroupMember member, string error)
    {
        try
        {
            if (operation == FileOperationType.Recycle)
            {
                var source = _fileSystem.GetFileStat(member.Source);
                return new(member, source is null, source is not null &&
                    (source.Length != member.Size || source.LastWriteUtc != member.LastWriteUtc), source is null ? null : error,
                    SourceExists: source is not null);
            }

            // FEAT-RENAME 2.4: a case-only member pair is told apart by the stored spelling (plain pairs: plain stats).
            var destination = member.Destination is null ? null : CaseOnlyRename.StatAs(_fileSystem, member.Destination, member.Source);
            var sourceStat = CaseOnlyRename.StatAs(_fileSystem, member.Source, member.Destination);
            var completed = operation == FileOperationType.Move
                ? sourceStat is null && destination?.Length == member.Size
                : destination?.Length == member.Size;
            // A Move member the compensation put back made a round trip through the destination volume, which may have rounded
            // its write time (RV-C01): tolerant compare. A Copy source never left its volume: exact.
            var sourceUnchanged = sourceStat is not null && (operation == FileOperationType.Move
                ? FileFingerprint.MatchesMovedDestination(sourceStat, member.Size, member.LastWriteUtc)
                : sourceStat.Length == member.Size && sourceStat.LastWriteUtc == member.LastWriteUtc);
            var conflict = !completed && (!sourceUnchanged || destination is not null);
            return new(member, completed, conflict, completed ? null : error,
                SourceExists: sourceStat is not null, DestinationExists: destination is not null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return new(member, false, true, ex.Message, StateKnown: false);
        }
    }

    /// <summary>
    /// FEAT-RENAME-DESIGN: renames one file inside its own folder as a journaled Move (Source -> same folder + new name; no new
    /// journal type, an older build reads it as the Move it is). Never overwrites: a target that is taken by another file is
    /// refused before anything is journaled. A rename that changes only the letter case is a real rename (see
    /// <see cref="CaseOnlyRename"/>); a request for the spelling the file already has succeeds with
    /// <see cref="FileActionResult.NoChange"/> and no journal line. A failure that provably changed nothing is journaled
    /// <see cref="JournalState.Dismissed"/> (nothing to retry in Recovery); anything unclear stays Failed.
    /// </summary>
    public Task<FileActionResult> RenameAsync(RenameRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var folder = Path.GetDirectoryName(request.Source) ?? string.Empty;
        return ExecuteCoreAsync(new FileActionRequest(request.Source, FileOperationType.Move, folder), request.NewFileName, cancellationToken);
    }

    /// <summary>
    /// FEAT-RENAME-DESIGN: renames a whole capture (JPEG + RAW [+ XMP]) to <paramref name="typedStem"/> in ONE journal group
    /// transaction: every member keeps its own extension, an XMP sidecar follows its owner (<c>base.xmp</c> or
    /// <c>file.ext.xmp</c>). All targets are preflighted before the manifest is journaled; a failure part-way rolls the moved
    /// members back (the group Move compensation).
    /// </summary>
    public Task<CaptureGroupActionResult> RenameGroupAsync(CaptureGroup group, string typedStem, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(group);
        var plan = CaptureGroupRenamePlan.Build(group, typedStem);
        if (!plan.Check.IsValid || plan.FileNames is null)
        {
            var invalid = Tr.CoreFileActionRenameInvalidName(typedStem ?? string.Empty);
            return Task.FromResult(new CaptureGroupActionResult(false, false, FileOperationType.Move, string.Empty, null, [], invalid));
        }

        return ExecuteGroupAsync(new CaptureGroupActionRequest(group, FileOperationType.Move, null, false, plan.FileNames), cancellationToken);
    }

    /// <summary>
    /// Thực thi yêu cầu thao tác tệp tin không đồng bộ.
    /// </summary>
    public Task<FileActionResult> ExecuteAsync(FileActionRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ExecuteCoreAsync(request, renameFileName: null, cancellationToken);
    }

    private async Task<FileActionResult> ExecuteCoreAsync(FileActionRequest request, string? renameFileName, CancellationToken cancellationToken)
    {

        var gate = TryBegin();
        if (gate is null)
        {
            return new FileActionResult(
                Succeeded: false,
                Operation: request.Operation,
                Source: request.Source,
                DestinationPath: null,
                Size: 0,
                LastWriteUtc: DateTime.MinValue,
                Error: Tr.CoreFileActionBusy,
                Rejected: true);
        }

        var operationId = Guid.NewGuid().ToString("N");
        JournalTransaction? tx = null;
        string? destinationPath = null;
        long sourceSize = 0;
        var sourceLastWriteUtc = DateTime.MinValue;
        var permanent = false;
        // RV-C03 / R01: proof that this Copy created its destination, raised by the copy implementation itself. Never assumed
        // before the copy runs: a throw that happened before anything was created (source vanished while a foreign file
        // appeared at the destination) must leave that foreign file alone.
        var copyProof = new CopyCreationProof();
        // R01a/b: what the destination looked like right after THIS Copy created it. The failure cleanup deletes only a file that still
        // has this size and write time; without an observation (the stat failed) nothing is deleted.
        FileStat? copiedStat = null;
        // Folders THIS call created for the destination (deepest first); removed again only if the Prepared line cannot be written.
        IReadOnlyList<string> createdDestinationFolders = [];

        try
        {
            if (request.Operation is FileOperationType.Move or FileOperationType.Copy)
            {
                if (string.IsNullOrWhiteSpace(request.Destination))
                    throw new IOException(Tr.CoreFileActionNoDestination);

                // Enforce the whole ActionDestinationPolicy at run time, not only what Settings validated (review r7):
                // drive-relative "a:b" and rooted-without-drive "\photos" resolve against whatever drive/current
                // directory the process has, i.e. neither an explicit absolute path nor a folder inside the photo folder.
                if (ActionDestinationPolicy.Validate(request.Destination) != ActionDestinationCheck.Ok)
                    throw new JournalCodedException(JournalErrors.DestinationOutsideSource);

                var source = request.Source;
                FileStat? renamedSourceStat = null;
                string destinationFolder;
                string sourceFolder;
                if (renameFileName is not null)
                {
                    // FEAT-RENAME: same folder, new name. The "same folder" refusal below is deliberately NOT applied: it guards
                    // Move/Copy-into-self, and a rename has no destination folder. Nothing here can leave the folder.
                    if (!IsUsableRenameTarget(renameFileName))
                        throw new IOException(Tr.CoreFileActionRenameInvalidName(renameFileName));
                    sourceFolder = Path.GetFullPath(Path.GetDirectoryName(source) ?? string.Empty);
                    destinationFolder = sourceFolder;
                    destinationPath = Path.Combine(sourceFolder, renameFileName);
                    renamedSourceStat = _fileSystem.GetFileStat(source)
                        ?? throw new FileNotFoundException(Tr.CoreFileActionSourceMissing(source), source);
                    var (conflict, named) = CaseOnlyRename.ProbeTarget(_fileSystem, source, destinationPath);
                    if (conflict)
                        throw new IOException(Tr.CoreFileActionDestinationExists(destinationPath));
                    if (named || string.Equals(source, destinationPath, StringComparison.Ordinal))
                    {
                        return new FileActionResult(true, request.Operation, source, destinationPath,
                            renamedSourceStat.Length, renamedSourceStat.LastWriteUtc, null, NoChange: true);
                    }
                }
                else
                {
                destinationFolder = Path.IsPathRooted(request.Destination)
                    ? request.Destination
                    : Path.Combine(Path.GetDirectoryName(source) ?? string.Empty, request.Destination);

                destinationFolder = Path.GetFullPath(destinationFolder);
                sourceFolder = Path.GetFullPath(Path.GetDirectoryName(source) ?? string.Empty);

                if (IsSamePath(destinationFolder, sourceFolder))
                    throw new IOException(Tr.CoreFileActionSameFolder);

                if (!Path.IsPathRooted(request.Destination)
                    && !destinationFolder.StartsWith(sourceFolder.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    throw new JournalCodedException(JournalErrors.DestinationOutsideSource);

                destinationPath = Path.Combine(destinationFolder, Path.GetFileName(source));

                // SEC-01: the lexical checks above (Validate + the StartsWith above) can be satisfied by a
                // destination that traverses an existing symlink/junction whose real target is outside the photo
                // folder. Only a relative destination is checked — an absolute one is an explicit user choice
                // that is allowed to leave the folder (unchanged behavior).
                if (!Path.IsPathRooted(request.Destination)
                    && ActionDestinationPolicy.ValidateNoEscapeViaReparsePoint(sourceFolder, destinationPath, _fileSystem) != ActionDestinationCheck.Ok)
                    throw new JournalCodedException(JournalErrors.DestinationOutsideSource);

                if (_fileSystem.FileExists(destinationPath))
                    throw new IOException(Tr.CoreFileActionDestinationExists(destinationPath));
                }

                var sourceStat = renamedSourceStat ?? _fileSystem.GetFileStat(source)
                    ?? throw new FileNotFoundException(Tr.CoreFileActionSourceMissing(source), source);

                sourceSize = sourceStat.Length;
                sourceLastWriteUtc = sourceStat.LastWriteUtc;

                // Only after every pre-check passed: a missing source must not leave an empty destination folder behind.
                // (A rename stays in the existing source folder: nothing to create, nothing to clean up.)
                if (renameFileName is null) createdDestinationFolders = CreateDestinationFolder(destinationFolder);

                tx = new JournalTransaction(_journal, _clock, new JournalEntry(
                    operationId,
                    request.Operation,
                    JournalState.Prepared,
                    source,
                    destinationPath,
                    sourceSize,
                    sourceLastWriteUtc,
                    _clock.UtcNow));
                await tx.BeginAsync().ConfigureAwait(false);

                // RP-MUTATE-RESTAT-01 (Rust P-463): re-check the preflight fingerprint right before the mutation.
                VerifySourceUnchanged(source, destinationPath, sourceSize, sourceLastWriteUtc);

                if (request.Operation == FileOperationType.Copy)
                {
                    // Create-new copy (RV-C03): a file that appeared at the destination after the preflight is never
                    // overwritten and never claimed as ours, so the failure cleanup below cannot delete it.
                    var created = await Task.Run(() => _fileSystem.TryCopyNew(source, destinationPath, copyProof), cancellationToken)
                        .ConfigureAwait(false);
                    if (!created)
                        throw new IOException(Tr.CoreFileActionDestinationExists(destinationPath));
                    copiedStat = _fileSystem.GetFileStat(destinationPath);
                }
                else
                {
                    if (_moveOverride is not null)
                    {
                        await _moveOverride(source, destinationPath).ConfigureAwait(false);
                    }
                    else
                    {
                        await Task.Run(() => _fileSystem.Move(source, destinationPath), cancellationToken).ConfigureAwait(false);
                    }
                }

                // Journaled after Prepared: persisted as a code + English, shown via ex.Message (UI language).
                if (request.Operation == FileOperationType.Move)
                    tx.VerifyMoved(_fileSystem, source, destinationPath, JournalErrors.VerifySizeChanged);
                else
                    tx.VerifyDestination(copiedStat, JournalErrors.VerifySizeChanged);

                _ = tx.Commit(out var journalError);
                if (journalError is not null)
                {
                    return new FileActionResult(true, request.Operation, source, destinationPath,
                        sourceSize, sourceLastWriteUtc, null, JournalPersisted: false,
                        JournalError: journalError);
                }

                return new FileActionResult(
                    Succeeded: true,
                    Operation: request.Operation,
                    Source: source,
                    DestinationPath: destinationPath,
                    Size: sourceSize,
                    LastWriteUtc: sourceLastWriteUtc,
                    Error: null);
            }
            else if (request.Operation == FileOperationType.Recycle)
            {
                var source = request.Source;
                var sourceStat = _fileSystem.GetFileStat(source)
                    ?? throw new FileNotFoundException(Tr.CoreFileActionSourceMissing(source), source);

                sourceSize = sourceStat.Length;
                sourceLastWriteUtc = sourceStat.LastWriteUtc;

                // Q-R8: on a drive without a Recycle Bin the file is only deleted (permanently) when the caller opted in
                // (setting + confirmation). Otherwise refuse BEFORE anything is journaled, exactly as R2-F-05 requires.
                permanent = !_recycleBin.CanRecycle(source);
                if (permanent && !request.AllowPermanentDelete)
                    throw new IOException(Tr.CoreRecycleUnsupportedDrive(Path.GetFileName(source)));

                // F-WIN-2: a fixed drive whose Recycle Bin is turned off, or too small for this file, makes the shell delete
                // it permanently without asking while the journal would say "recycle" (Ctrl+Z could not restore it).
                // Refuse BEFORE anything is journaled; the size is the stat above, so no extra file-system read.
                // AllowPermanentDelete does not apply here: it only covers drives that have no Recycle Bin at all.
                if (!permanent && !_recycleBin.FitsInRecycleBin(source, sourceSize))
                    throw new IOException(Tr.CoreRecycleBinCannotHold(Path.GetFileName(source)));

                tx = new JournalTransaction(_journal, _clock, new JournalEntry(
                    operationId,
                    FileOperationType.Recycle,
                    JournalState.Prepared,
                    source,
                    null,
                    sourceSize,
                    sourceLastWriteUtc,
                    _clock.UtcNow,
                    Permanent: permanent ? true : null));
                await tx.BeginAsync().ConfigureAwait(false);

                if (permanent)
                    await Task.Run(() => _recycleBin.DeletePermanently(source), cancellationToken).ConfigureAwait(false);
                else
                    await Task.Run(() => _recycleBin.SendToRecycleBin(source), cancellationToken).ConfigureAwait(false);

                // B-06 (same post-check as the group Recycle): a shell that reports success while the source is still there must
                // not be committed as a recycled file; fail with the same coded error so Recovery shows it.
                if (_fileSystem.FileExists(source))
                    throw new JournalCodedException(JournalErrors.SourceStillExistsAfterRecovery);
                tx.MarkMutationCompleted();

                _ = tx.Commit(out var journalError);
                if (journalError is not null)
                {
                    return new FileActionResult(true, FileOperationType.Recycle, source, null,
                        sourceSize, sourceLastWriteUtc, null, JournalPersisted: false,
                        JournalError: journalError, PermanentlyDeleted: permanent);
                }

                return new FileActionResult(
                    Succeeded: true,
                    Operation: FileOperationType.Recycle,
                    Source: source,
                    DestinationPath: null,
                    Size: sourceSize,
                    LastWriteUtc: sourceLastWriteUtc,
                    Error: null,
                    PermanentlyDeleted: permanent);
            }
            else
            {
                throw new NotSupportedException(Tr.CoreFileActionUnsupportedOperation(request.Operation));
            }
        }
        catch (Exception ex)
        {
            // Failed before the Prepared line exists (journal cannot be written): nothing was moved or copied, so the empty folder this
            // call just created is removed. Never throws and never touches a pre-existing or non-empty folder.
            if (tx is not { IsPrepared: true }) RemoveCreatedEmptyFolders(createdDestinationFolders);

            // RV-C03: a Copy cut short (disk full, ...) must not leave its partial file: Recovery would call the entry a
            // Conflict and a retry would refuse "destination exists".
            if (copyProof.DestinationCreated && destinationPath is not null && copiedStat is not null)
                RemovePartialCopy(destinationPath, sourceSize, copiedStat);

            string? journalError = null;
            var mutationCompleted = tx?.MutationCompleted ?? false;
            // RV-C02: cancelled before the mutation touched anything (Task.Run cancelled before its delegate ran): nothing is
            // left to retry or recover, so the outcome is a terminal Dismissed line, not a Failed Recovery item (same rule
            // as a fully rolled back group, ExecuteGroupAsync).
            // FEAT-RENAME (Q7): a rename that provably changed nothing is not a Recovery item ("retry" means nothing for a typed
            // name). A rename is one atomic same-volume File.Move, so any failure with the source still exactly as it was and no
            // copy of it at the target left nothing to recover; every unclear state stays Failed.
            var dismissCancelled = ex is OperationCanceledException && tx is { IsPrepared: true } && !mutationCompleted
                && IsUntouched(request.Source, sourceSize, sourceLastWriteUtc, destinationPath);
            var dismissRename = renameFileName is not null && tx is { IsPrepared: true } && !mutationCompleted
                && IsRenameUntouched(request.Source, sourceSize, sourceLastWriteUtc, destinationPath);
            if (dismissCancelled || dismissRename)
                _ = tx!.DismissRolledBack(out journalError);
            else
                _ = tx?.Fail(ex, out journalError);
            // F3: only a Move that was journaled (Prepared) and then failed can have removed the source; ask the disk.
            var sourceRemoved = !mutationCompleted && request.Operation == FileOperationType.Move && tx is { IsPrepared: true }
                && IsSourceGone(request.Source, destinationPath);

            return new FileActionResult(
                Succeeded: mutationCompleted,
                Operation: request.Operation,
                Source: request.Source,
                DestinationPath: destinationPath,
                Size: sourceSize,
                LastWriteUtc: sourceLastWriteUtc,
                Error: mutationCompleted ? null : ex.Message,
                JournalPersisted: journalError is null,
                JournalError: journalError,
                PermanentlyDeleted: permanent && mutationCompleted,
                SourceRemoved: sourceRemoved);
        }
        finally
        {
            tx?.Dispose(); // Q-R27 safety net: the live marker normally ends with Commit/Fail
            gate.Dispose();
        }
    }

    /// <summary>
    /// RV-C03: deletes the destination of a failed single Copy that this call created, only while it is still the file observed right
    /// after the copy (R01a/b) and provably incomplete (strictly shorter than the source). A complete copy is left for Recovery to judge. Best effort: a file that cannot be
    /// inspected or deleted stays (Recovery then shows the conflict).
    /// </summary>
    private void RemovePartialCopy(string destination, long sourceSize, FileStat created) =>
        PartialDestinationCleanup.RemoveIfPartial(_fileSystem, destination, sourceSize, created);

    /// <summary>RV-C02: true when the source is still exactly the preflight file (same volume: exact compare) and nothing is at
    /// the destination. Any inspection error counts as "touched" (keeps the Failed Recovery line) and never escapes.</summary>
    private bool IsUntouched(string source, long size, DateTime lastWriteUtc, string? destination)
    {
        try
        {
            var stat = _fileSystem.GetFileStat(source);
            return stat is not null && stat.Length == size && stat.LastWriteUtc == lastWriteUtc
                && (destination is null || !_fileSystem.FileExists(destination));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return false;
        }
    }

    /// <summary>
    /// FEAT-RENAME: true when the source is still stored exactly as it was (size, write time; for a case-only rename, under its own
    /// spelling) and the target does not hold a file with the source's identity. Because a rename is one atomic same-volume
    /// rename, this proves it did not happen. Any inspection error counts as "touched".
    /// </summary>
    private bool IsRenameUntouched(string source, long size, DateTime lastWriteUtc, string? destination)
    {
        try
        {
            var stat = CaseOnlyRename.StatAs(_fileSystem, source, destination);
            if (stat is null || stat.Length != size || stat.LastWriteUtc != lastWriteUtc) return false;
            if (destination is null || CaseOnlyRename.IsCaseOnlyPair(source, destination)) return true;
            var atTarget = _fileSystem.GetFileStat(destination);
            return atTarget is null || atTarget.Length != size || atTarget.LastWriteUtc != lastWriteUtc;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return false;
        }
    }

    /// <summary>A complete rename target must be ONE valid path component (no folder part, no forbidden character, no device name).</summary>
    private static bool IsUsableRenameTarget(string? fileName) =>
        fileName is not null
        && RenameNamePolicy.CheckFileName(fileName) == RenameNameProblem.None
        && string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal);

    /// <summary>True only when the file system positively reports the source missing; an inspection error counts as "not gone" (keeps the catalog entry).</summary>
    private bool IsSourceGone(string source, string? destination)
    {
        try
        {
            return !CaseOnlyRename.ExistsAs(_fileSystem, source, destination);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    private static bool IsSamePath(string first, string second)
    {
        var normalizedFirst = Path.TrimEndingDirectorySeparator(Path.GetFullPath(first));
        var normalizedSecond = Path.TrimEndingDirectorySeparator(Path.GetFullPath(second));
        return string.Equals(normalizedFirst, normalizedSecond, StringComparison.OrdinalIgnoreCase);
    }
}
