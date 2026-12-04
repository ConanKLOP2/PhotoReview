using System.Runtime.CompilerServices;

// NO-WPF-EXEC-PLAN mục 3.1: kiểu internal dời từ App sang App.Shared (WP-07/WP-09) vẫn cần cho shell Win32
// (assembly "PhotoReview", NE-2) và các bộ test/benchmark.
[assembly: InternalsVisibleTo("PhotoReview")]
[assembly: InternalsVisibleTo("PhotoReview.App.Tests")]
[assembly: InternalsVisibleTo("PhotoReview.Shell.Tests")]
[assembly: InternalsVisibleTo("PhotoReview.Integration.Tests")]
[assembly: InternalsVisibleTo("PhotoReview.Shell.Integration.Tests")]
[assembly: InternalsVisibleTo("PhotoReview.Benchmark.Cli")]
