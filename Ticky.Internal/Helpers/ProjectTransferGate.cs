namespace Ticky.Internal.Helpers;

/// <summary>
/// Lets one export or import hold a whole project in memory at a time; others wait. Each can take several times
/// <see cref="Constants.ProjectExport.MAX_MANIFEST_SIZE"/>, so many at once could use up the server's memory. Uploading,
/// downloading and packing attachments happen outside, so a slow connection keeps nobody waiting.
/// </summary>
public static class ProjectTransferGate
{
    private static readonly SemaphoreSlim Slot = new(1, 1);

    /// <summary>How long one waits for the others before giving up.</summary>
    public static readonly TimeSpan MaxWait = TimeSpan.FromMinutes(2);

    /// <summary>The answer when the wait was too long.</summary>
    public static OperationResult Busy { get; } =
        OperationResult.Conflict("Another project is still being exported or imported. Try again in a few minutes.");

    /// <summary>Whether an export or import is running.</summary>
    public static bool IsBusy => Slot.CurrentCount == 0;

    /// <summary>Waits for the slot. Null if it took too long; otherwise dispose it when done.</summary>
    /// <param name="maxWait"><see cref="MaxWait"/> if left out.</param>
    public static async Task<IDisposable?> EnterAsync(CancellationToken cancellationToken = default, TimeSpan? maxWait = null) =>
        await Slot.WaitAsync(maxWait ?? MaxWait, cancellationToken) ? new Pass() : null;

    private sealed class Pass : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
                Slot.Release();
        }
    }
}
