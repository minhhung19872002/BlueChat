namespace BlueChat.Desktop.Core;

/// <summary>
/// The window's zoom level (T-694; Microsoft Support "Keyboard shortcuts for Microsoft Teams", read 2026-12-15: desktop app
/// "Zoom in." Ctrl+Equals sign, "Zoom out." Ctrl+Minus sign, "Reset zoom level." Ctrl+0). The keys are the browser engine's own;
/// the level chosen is kept in desktop.json and comes back on the next start.
/// </summary>
public static class DesktopZoom
{
    public const double Min = 0.25;
    public const double Max = 5.0;

    /// <summary>A stored level as one the window can show: 100% when missing or not a number, otherwise within 25%–500%.</summary>
    public static double Restore(double? stored) =>
        stored is not { } level || double.IsNaN(level) || double.IsInfinity(level) ? 1.0 : Math.Clamp(Math.Round(level, 2), Min, Max);

    /// <summary>What to store for a level the window now shows: nothing at 100%, so the file keeps only a choice.</summary>
    public static double? Store(double level) => Math.Abs(Restore(level) - 1.0) < 0.005 ? null : Restore(level);
}
