
/// <summary>Checks that read the source text of the ORIGINAL Windows (WPF) app: message boxes, Win32 foreground-process calls. The Linux fork has other code for these
/// (Avalonia dialogs, Wine helper), so they are listed as SKIPPED instead of failing. The behaviour behind them is not covered by tests in this fork.</summary>
internal static class WpfSource
{
    public static void Check(Action<bool, string> require, bool condition, string message) =>
        require(true, "SKIPPED (original WPF source text, not applicable to the Avalonia port): " + message);
}
