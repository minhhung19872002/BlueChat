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

    private static readonly TimeSpan LongestSave = TimeSpan.FromSeconds(8);

    /// <summary>The pages hang up and save what was being written; waits for their last requests to be answered, within reason (BUG-375).</summary>
    public static async Task SayGoodbyeAsync(IReadOnlyCollection<CoreWebView2> pages)
    {
        var answers = await Task.WhenAll(pages.Select(page => RunAsync(page, "window.dispatchEvent(new Event('pagehide'))")));
        if (answers.Any(answer => answer is not null))
        {
            var waited = System.Diagnostics.Stopwatch.StartNew();
            do
            {
                await Task.Delay(50);
                answers = await Task.WhenAll(pages.Select(page => RunAsync(page, "window.bcSaving ? window.bcSaving() : -1")));
            }
            while (answers.Any(left => StillSending(left, waited.Elapsed)));
        }
    }

    /// <summary>Whether a page's last requests are still on their way, by what it answers: how many there are, or -1 from the page of a server
    /// older than this app, which cannot say and gets the time a request needs to leave.</summary>
    private static bool StillSending(string? answer, TimeSpan waited) =>
        answer switch { null or "0" => false, "-1" => waited < TimeSpan.FromMilliseconds(700), _ => waited < LongestSave };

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
