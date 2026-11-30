namespace PhotoReview.Core.FileActions;

/// <summary>
/// INV-4: at most one file action (Move/Copy/Delete/Undo/Retry) runs at a time. <see cref="TryBegin"/> hands out a
/// <see cref="Lease"/>; only the holder of the current lease can release the gate, so a stray or repeated release can never
/// open the gate under another action (RP-GATE-END-01, same design as the Rust port, P-71 option C).
/// </summary>
public sealed class InProgressGate
{
    private Lease? _current;

    /// <summary>True while a lease is held.</summary>
    public bool IsBusy => Volatile.Read(ref _current) is not null;

    /// <summary>Takes the gate. Returns the lease to dispose when the action ends, or null when another action holds the gate.</summary>
    public Lease? TryBegin()
    {
        var lease = new Lease(this);
        return Interlocked.CompareExchange(ref _current, lease, null) is null ? lease : null;
    }

    private void Release(Lease lease) => Interlocked.CompareExchange(ref _current, null, lease);

    /// <summary>
    /// Proof of holding the gate. Disposing releases the gate only while this lease is still the current one, so a second Dispose
    /// (or a late one after another action took the gate) does nothing.
    /// </summary>
    public sealed class Lease : IDisposable
    {
        private readonly InProgressGate _owner;

        internal Lease(InProgressGate owner) => _owner = owner;

        public void Dispose() => _owner.Release(this);
    }
}
