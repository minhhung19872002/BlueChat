using Microsoft.Web.WebView2.Core;

namespace BlueChat.Desktop.Windows;

/// <summary>
/// Before a window goes away its page says whether something is under way (a call, messages being sent), as it tells a browser that
/// closes it, and the person is asked; then the page hangs up, so the other person is not left waiting (BUG-235).
/// </summary>
internal static class PageLeave
{
    public static async Task<bool> IsBusyAsync(CoreWebView2 page) =>
        await RunAsync(page, "window.dispatchEvent(new Event('beforeunload', { cancelable: true }))") == "false";

    public static bool Confirm(IWin32Window owner) =>
        MessageBox.Show(owner, Texts.QuitQuestion, "BlueChat", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;

    /// <summary>The pages hang up; waits the time their last request needs to leave.</summary>
    public static async Task SayGoodbyeAsync(IEnumerable<CoreWebView2> pages)
    {
        var answers = await Task.WhenAll(pages.Select(page => RunAsync(page, "window.dispatchEvent(new Event('pagehide'))")));
        if (answers.Any(answer => answer is not null))
        {
            await Task.Delay(700);
        }
    }

    /// <summary>The script's result as JSON, or null when the page does not answer within two seconds.</summary>
    private static async Task<string?> RunAsync(CoreWebView2 page, string script)
    {
        try
        {
            return await page.ExecuteScriptAsync(script).WaitAsync(TimeSpan.FromSeconds(2));
        }
        catch (Exception e) when (e is TimeoutException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }
}
