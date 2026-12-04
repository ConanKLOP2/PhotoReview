using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace PhotoReview.Architecture.Tests;

/// <summary>
/// NO-WPF-EXEC-PLAN mục 3.3 (WP-01): luật kiến trúc của các project mới, kiểm trên assembly đã build (reflection):
/// L-SHELL (Shell.* không WPF/WinForms), L-SHARED (App.Shared không WPF, không Shell), L-WPF (từ WP-37: không project sản phẩm
/// nào bật WPF), L-AOT (IsAotCompatible, không [ComImport], P/Invoke chỉ qua LibraryImport, không dynamic).
/// </summary>
public sealed class ShellRulesTests
{
    private static readonly Assembly AppShared = typeof(PhotoReview.App.Input.PointD).Assembly;
    private static readonly Assembly ShellInterop = Assembly.Load("PhotoReview.Shell.Interop"); // interop là internal
    private static readonly Assembly ShellRendering = typeof(PhotoReview.Shell.Rendering.IRenderSurface).Assembly;
    private static readonly Assembly ShellWin32 = typeof(PhotoReview.Shell.Win32.Hosting.IShellWindow).Assembly;

    /// <summary>Assembly WPF/WinForms (mục 3.1).</summary>
    private static readonly string[] WpfSideAssemblies =
        ["PresentationCore", "PresentationFramework", "WindowsBase", "System.Xaml", "System.Windows.Forms"];

    public static TheoryData<string> ShellAssemblyNames => new() { "PhotoReview.Shell.Interop", "PhotoReview.Shell.Rendering", "PhotoReview" };

    public static TheoryData<string> AotAssemblyNames => new() { "PhotoReview.App.Shared", "PhotoReview.Shell.Interop", "PhotoReview.Shell.Rendering", "PhotoReview" };

    private static Assembly ByName(string name) =>
        new[] { AppShared, ShellInterop, ShellRendering, ShellWin32 }.Single(a => a.GetName().Name == name);

    private static string[] ReferencedNames(Assembly assembly) =>
        assembly.GetReferencedAssemblies().Select(r => r.Name ?? string.Empty).ToArray();

    [Theory(DisplayName = "L-SHELL: Shell.Interop/Rendering/Win32 reference no WPF or WinForms assembly")]
    [MemberData(nameof(ShellAssemblyNames))]
    [Trait("Category", "Architecture")]
    public void ShellAssembly_DoesNotReferenceWpfSide(string assemblyName)
    {
        var assembly = ByName(assemblyName);

        Assert.Empty(ReferencedNames(assembly).Intersect(WpfSideAssemblies, StringComparer.Ordinal));
    }

    private static readonly string[] ProductDirectories = ["src", "tools"];

    [Fact(DisplayName = "L-WPF (WP-37): no project under src/ or tools/ enables UseWPF or UseWindowsForms")]
    [Trait("Category", "Architecture")]
    public void NoProductOrToolProjectUsesWpf()
    {
        var projects = ProductDirectories
            .SelectMany(dir => Directory.GetFiles(Path.Combine(RepoScan.Root, dir), "*.csproj", SearchOption.AllDirectories))
            .ToList();
        Assert.NotEmpty(projects);

        var offenders = projects
            .Where(f => Regex.IsMatch(File.ReadAllText(f), @"<Use(WPF|WindowsForms)>\s*true\s*</Use(WPF|WindowsForms)>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            .Select(RepoScan.Relative)
            .ToList();

        Assert.True(offenders.Count == 0, "The WPF app was removed (ADR 0011); these projects bring WPF/WinForms back:\n" + string.Join("\n", offenders));
    }

    [Fact(DisplayName = "L-SHARED: the App.Shared project file enables no WPF/WinForms and references no Shell.* project")]
    [Trait("Category", "Architecture")]
    public void AppShared_ProjectFile_HasNoWpfOrAppReference()
    {
        var text = File.ReadAllText(Path.Combine(RepoScan.Root, "src/PhotoReview.App.Shared/PhotoReview.App.Shared.csproj"));

        foreach (var forbidden in new[] { "UseWPF", "UseWindowsForms", "PhotoReview.Shell." })
            Assert.DoesNotContain(forbidden, text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact(DisplayName = "L-SHARED: PhotoReview.App.Shared references no WPF assembly or PhotoReview.Shell.*")]
    [Trait("Category", "Architecture")]
    public void AppShared_DoesNotReferenceWpfAppOrShell()
    {
        var references = ReferencedNames(AppShared);

        Assert.Empty(references.Intersect(WpfSideAssemblies, StringComparer.Ordinal));
        Assert.DoesNotContain(references, r => r.StartsWith("PhotoReview.Shell", StringComparison.Ordinal) || r == "PhotoReview");
    }

    [Theory(DisplayName = "L-AOT: new shared/shell assemblies are built with IsAotCompatible (IsTrimmable metadata)")]
    [MemberData(nameof(AotAssemblyNames))]
    [Trait("Category", "Architecture")]
    public void AotAssembly_IsMarkedTrimmable(string assemblyName)
    {
        var metadata = ByName(assemblyName).GetCustomAttributes<AssemblyMetadataAttribute>();

        Assert.Contains(metadata, m => m.Key == "IsTrimmable" && string.Equals(m.Value, "True", StringComparison.OrdinalIgnoreCase));
    }

    [Theory(DisplayName = "L-AOT: no [ComImport] interface/class, no DllImport outside LibraryImport, no dynamic")]
    [MemberData(nameof(AotAssemblyNames))]
    [Trait("Category", "Architecture")]
    public void AotAssembly_UsesOnlySourceGeneratedInterop(string assemblyName)
    {
        var assembly = ByName(assemblyName);
        var types = assembly.GetTypes();

        Assert.Empty(types.Where(t => t.IsImport).Select(t => t.FullName));
        Assert.Empty(RuntimeMarshallingPInvokes(types));
        Assert.DoesNotContain("Microsoft.CSharp", ReferencedNames(assembly));
    }

    /// <summary>
    /// P/Invoke không đi qua LibraryImport: một phương thức pinvokeimpl phải hoặc chính là khai báo [LibraryImport] (generator
    /// chuyển thẳng khi chữ ký blittable), hoặc là hàm cục bộ "__PInvoke" mà generator sinh bên trong khai báo [LibraryImport].
    /// </summary>
    internal static IEnumerable<string> RuntimeMarshallingPInvokes(IEnumerable<Type> types) =>
        types.SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .Where(m => m.Attributes.HasFlag(MethodAttributes.PinvokeImpl))
            .Where(m => !m.IsDefined(typeof(LibraryImportAttribute)) && !m.Name.Contains("__PInvoke", StringComparison.Ordinal))
            .Select(m => $"{m.DeclaringType?.FullName}.{m.Name}");

    private static class LegacyInteropSample
    {
        [DllImport("user32.dll")]
        internal static extern int GetDoubleClickTime();
    }

    [Fact(DisplayName = "L-AOT: the P/Invoke check flags a classic [DllImport] declaration")]
    [Trait("Category", "Architecture")]
    public void PInvokeCheck_FlagsDllImport()
    {
        Assert.Single(RuntimeMarshallingPInvokes([typeof(LegacyInteropSample)]));
        Assert.Empty(RuntimeMarshallingPInvokes([ShellInterop.GetType("PhotoReview.Shell.Interop.User32", throwOnError: true)!]));
    }
}
