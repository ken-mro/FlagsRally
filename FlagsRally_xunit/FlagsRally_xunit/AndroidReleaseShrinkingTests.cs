using System.Xml.Linq;

namespace FlagsRallyTests.Build;

/// <summary>
/// Release 1.1.20 crashed on launch: R8 (AndroidLinkTool=r8) removed
/// kotlinx.coroutines.android.AndroidDispatcherFactory, and RevenueCat's Purchases.configure
/// then failed with "Module with the Main dispatcher is missing". The class is only reached
/// through META-INF/services, and the .NET Android build passes neither those files nor the
/// keep rules inside the libraries' jars (META-INF/proguard) to R8; only .aar proguard.txt files.
/// So R8 may only be turned on together with our own rules that keep such classes.
/// </summary>
public class AndroidReleaseShrinkingTests
{
    // Classes the bound jars load through META-INF/services and keep with their own (ignored) rules.
    static readonly string[] ServiceLoaderClasses =
    [
        "kotlinx.coroutines.android.AndroidDispatcherFactory",
        "kotlinx.coroutines.android.AndroidExceptionPreHandler",
    ];

    [Fact]
    public void R8_IsOnlyUsedWithRulesKeepingServiceLoaderClasses()
    {
        var root = RepositoryRoot();
        var project = XDocument.Load(Path.Combine(root, "FlagsRally.csproj"));

        var usesR8 = project.Descendants()
            .Any(e => e.Name.LocalName == "AndroidLinkTool" && e.Value.Trim() == "r8");
        if (!usesR8) return;

        var rules = string.Join("\n", project.Descendants()
            .Where(e => e.Name.LocalName == "ProguardConfiguration")
            .Select(e => e.Attribute("Include")?.Value)
            .OfType<string>()
            .Select(path => File.ReadAllText(Path.Combine(root, path.Replace('\\', Path.DirectorySeparatorChar)))));

        foreach (var className in ServiceLoaderClasses)
        {
            Assert.True(rules.Contains($"-keep class {className}"),
                $"R8 is on but no ProguardConfiguration keeps {className}; the app crashes on launch without it.");
        }
    }

    /// <summary>
    /// 1.4.6 still rated "low" on Google Play: the SDK always passes -dontoptimize and -dontobfuscate to R8.
    /// FlagsRally.csproj swaps in copies of those SDK files without the two lines. Turning them on broke
    /// launch twice on the first try: Mono.Android looks up net.dot.android.ApplicationRegistration by name,
    /// and bindings read Java fields by name (Lifecycle.State.DESTROYED), which the SDK's generated rules
    /// do not keep. These are the pieces that make the swap safe.
    /// </summary>
    [Fact]
    public void R8_OptimizesAndObfuscatesOnlyWithTheRulesThatKeepNamesManagedCodeUses()
    {
        var root = RepositoryRoot();
        var projectText = File.ReadAllText(Path.Combine(root, "FlagsRally.csproj"));
        var project = XDocument.Parse(projectText);
        var usesR8 = project.Descendants()
            .Any(e => e.Name.LocalName == "AndroidLinkTool" && e.Value.Trim() == "r8");
        if (!usesR8 || !projectText.Contains("_FlagsRallyUseOptimizingR8Config")) return;

        var android = Path.Combine(root, "Platforms", "Android");
        foreach (var (file, flag) in new[] { ("proguard-android-optimize.txt", "-dontoptimize"), ("proguard_xamarin.cfg", "-dontobfuscate") })
        {
            var lines = File.ReadAllLines(Path.Combine(android, file)).Select(l => l.Trim()).ToList();
            Assert.DoesNotContain(flag, lines);
            Assert.Contains(lines, l => l.StartsWith("-keep"));
        }

        Assert.True(projectText.Contains("FlagsRallyWriteFieldKeepRules"),
            "R8 renames fields, but nothing keeps the fields that bindings read by name; the app crashes on launch.");
        var rules = File.ReadAllText(Path.Combine(android, "proguard.cfg"));
        Assert.True(rules.Contains("-keep class net.dot.** "),
            "R8 renames net.dot.android.ApplicationRegistration, which Mono.Android looks up by name at startup.");
    }

    static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "FlagsRally.csproj")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new DirectoryNotFoundException("FlagsRally.csproj not found");
    }
}
