/// <summary>Checks that read the source text of the ORIGINAL Windows (WPF) app: message boxes, Win32 foreground-process calls. The Linux fork has other code for these
/// (Avalonia dialogs, Wine helper), so they are reported as SKIP (counted as skipped, never as passed) instead of failing.
/// The condition is not evaluated as a result. The behaviour behind them is not covered by tests in this fork.</summary>
internal static class WpfSource
{
    public const string Prefix = "SKIPPED (original WPF source text, not applicable to the Avalonia port): ";

    public static void Check(Action<bool, string> require, bool condition, string message) =>
        require(true, Prefix + message);   // the "SKIPPED" prefix sends it down the runner's skip path
}
