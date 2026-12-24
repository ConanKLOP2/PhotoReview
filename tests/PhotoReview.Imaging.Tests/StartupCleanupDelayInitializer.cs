using System.Runtime.CompilerServices;
using PhotoReview.Imaging.Caching;

namespace PhotoReview.Imaging.Tests;

/// <summary>
/// Production waits <see cref="DiskCacheStore.StartupCleanupDelay"/> before the start-up cache housekeeping so it does not compete
/// with the first photo for the disk; the tests await <c>StartupCleanup</c> and need it to start at once.
/// </summary>
internal static class StartupCleanupDelayInitializer
{
    [ModuleInitializer]
    internal static void Init() => DiskCacheStore.StartupCleanupDelay = TimeSpan.Zero;
}
