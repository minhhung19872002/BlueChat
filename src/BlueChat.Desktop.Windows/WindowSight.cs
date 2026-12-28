using BlueChat.Desktop.Core;
using Microsoft.Web.WebView2.Core;

namespace BlueChat.Desktop.Windows;

/// <summary>Tells a page when its window goes out of sight (minimised, or hidden in the tray) and when it is back, so that a call in it can go
/// on in a small window on top (T-1034).</summary>
internal static class WindowSight
{
    /// <param name="leaving">The window is hidden because it closes, or the app quits: the call ends with it.</param>
    public static void Tell(Form window, CoreWebView2 page, Func<bool> leaving)
    {
        var hidden = IsHidden(window);
        void Check(object? sender, EventArgs e)
        {
            if (IsHidden(window) == hidden || leaving() || window.Disposing || window.IsDisposed)
            {
                return;
            }

            hidden = !hidden;
            try
            {
                page.PostWebMessageAsJson(new BridgeMessage("windowHidden", On: hidden).ToJson());
            }
            catch (Exception error) when (error is System.Runtime.InteropServices.COMException or InvalidOperationException)
            {
                // The page is going away with its window.
            }
        }

        window.Resize += Check;
        window.VisibleChanged += Check;
    }

    private static bool IsHidden(Form window) => !window.Visible || window.WindowState == FormWindowState.Minimized;
}
