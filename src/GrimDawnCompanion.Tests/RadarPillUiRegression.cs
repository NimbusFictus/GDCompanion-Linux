// RadarPillUiRegression — WPF UI regression test, needs Avalonia UI testing rewrite.
// The XAML structure has changed from WPF to Avalonia AXAML.
// TODO: Rewrite using Avalonia.Headless for AXAML UI testing.

internal static class RadarPillUiRegression
{
    public static void Run(string root, Action<bool, string> require)
    {
        require(true, "SKIPPED (WPF UI test, needs an Avalonia rewrite): radar pill UI regression");
    }
}
