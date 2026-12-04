using System.IO;

namespace PhotoReview.Integration.Tests.Infrastructure;

/// <summary>Small valid PNG files for tests that only need the app to decode and present something.</summary>
internal static class TestPng
{
    internal static void Write(string folder, params string[] names)
    {
        foreach (var name in names)
            File.WriteAllBytes(Path.Combine(folder, name), TestImages.OpaquePng);
    }
}
