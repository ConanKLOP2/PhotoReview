using System.Reflection;
using System.Text.RegularExpressions;

namespace PhotoReview.Architecture.Tests;

/// <summary>
/// AR02d: locks the single-composition-root outcome (AR02 plan, removed 2026-10-01, see git history, AR02d
/// step 3) so a future change cannot silently reintroduce a second, non-DI way to build
/// <see cref="PhotoReview.App.ViewModels.MainViewModel"/>.
/// </summary>
public sealed class AppCompositionTests
{
    [Fact(DisplayName = "AR02d: App.Shared and the shell expose no public instance fields")]
    public void AppAssemblies_HaveNoPublicInstanceFields()
    {
        Assembly[] appAssemblies = [typeof(PhotoReview.App.ViewModels.MainViewModel).Assembly, Assembly.Load("PhotoReview")];
        var violations = new List<string>();

        foreach (var type in appAssemblies.SelectMany(assembly => assembly.GetExportedTypes()).Where(type => !type.IsValueType && !type.IsEnum))
        {
            // Only fields declared directly on the type (not inherited framework fields).
            var fields = type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly);
            foreach (var field in fields)
            {
                if (field.IsSpecialName) continue;
                violations.Add($"{type.FullName}.{field.Name}");
            }
        }

        Assert.True(violations.Count == 0,
            $"App layer types must not declare public instance fields (CA1051); use properties instead:\n{string.Join("\n", violations)}");
    }

    [Fact(DisplayName = "AR02d: MainViewModel is constructed only from the Composition namespace")]
    public void NoCallToMainViewModelCtorOutsideCompositionRoot()
    {
        var ctorCall = new Regex(@"\bnew\s+MainViewModel\s*\(", RegexOptions.CultureInvariant);

        // Only the composition root itself (Composition/MainViewModelCompositionRoot.cs) may
        // construct MainViewModel directly; every other caller must resolve it through DI
        // (SharedServiceRegistration.AddPhotoReviewShared / IServiceProvider).
        var violations = RepoScan.FindLineViolations(
            ctorCall.IsMatch,
            relative => relative.Contains("/Composition/", StringComparison.Ordinal),
            "src");

        Assert.True(violations.Count == 0,
            $"MainViewModel must be constructed only inside Composition/ (via DI elsewhere):\n{string.Join("\n", violations)}");
    }
}
