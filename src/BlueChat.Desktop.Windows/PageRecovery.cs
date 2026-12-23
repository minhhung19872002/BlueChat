using BlueChat.Desktop.Core;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace BlueChat.Desktop.Windows;

/// <summary>
/// Keeps a window's page alive (BUG-181): a page that could not be reached is tried again until it opens, with a note in its place, and one
/// whose process ended is loaded again.
/// </summary>
internal sealed class PageRecovery : IDisposable
{
    private readonly WebView2 _web;
    private readonly Uri _server;
    private readonly Func<Task>? _beforeRetry;
    private readonly System.Windows.Forms.Timer _timer = new();
    private readonly Label _note;
    private Uri? _going;
    private int _tries;

    /// <param name="beforeRetry">What else failed for want of a network and is asked for again first.</param>
    /// <param name="browserEnded">The whole browser process ended: the window's web view cannot be used any more.</param>
    public PageRecovery(WebView2 web, Uri server, Action browserEnded, Func<Task>? beforeRetry = null)
    {
        _web = web;
        _server = server;
        _beforeRetry = beforeRetry;
        _note = new Label { Dock = DockStyle.Fill, Text = Texts.Unreachable, TextAlign = ContentAlignment.MiddleCenter, Visible = false };
        web.Parent!.Controls.Add(_note);
        _timer.Tick += async (_, _) => await RetryAsync();
        var core = web.CoreWebView2;
        core.NavigationStarting += (_, e) =>
        {
            if (!e.Cancel && Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri))
            {
                _timer.Stop(); // someone opened another page meanwhile
                _going = uri;
            }
        };
        core.NavigationCompleted += (_, e) =>
        {
            // A navigation given up for another one, or sent to the default browser, is not a failure.
            var canceled = e.WebErrorStatus is CoreWebView2WebErrorStatus.OperationCanceled or CoreWebView2WebErrorStatus.ConnectionAborted;
            if (PageRetry.Wanted(e.IsSuccess, canceled, e.HttpStatusCode))
            {
                Later();
            }
            else if (!canceled)
            {
                _tries = 0;
                Show(note: false);
            }
        };
        core.ProcessFailed += (_, e) =>
        {
            if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited)
            {
                browserEnded();
            }
            else if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited)
            {
                _going = Uri.TryCreate(core.Source, UriKind.Absolute, out var now) ? now : _going;
                Later();
            }
        };
    }

    public void Dispose()
    {
        _timer.Dispose();
        _note.Dispose();
    }

    private void Later()
    {
        _timer.Stop();
        _timer.Interval = (int)PageRetry.Wait(_tries++).TotalMilliseconds;
        _timer.Start();
        Show(note: true);
    }

    private async Task RetryAsync()
    {
        _timer.Stop();
        var target = PageRetry.Target(_going, _server);
        if (_beforeRetry is not null)
        {
            await _beforeRetry();
        }

        if (!_web.IsDisposed)
        {
            _web.CoreWebView2?.Navigate(target.ToString());
        }
    }

    private void Show(bool note)
    {
        _note.Visible = note;
        _web.Visible = !note;
    }
}
