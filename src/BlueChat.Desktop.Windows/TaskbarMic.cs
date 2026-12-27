using System.Runtime.InteropServices;
using BlueChat.Desktop.Core;
using Microsoft.Web.WebView2.Core;
using Windows.ApplicationModel.Calls;

namespace BlueChat.Desktop.Windows;

/// <summary>
/// The microphone on Windows' taskbar during a call (T-1026; Microsoft Support "Mute and unmute your mic in Microsoft Teams", read 2026-12-28:
/// "If you join a Teams meeting on a Windows device, you can mute or unmute your mic from your Windows taskbar", by its icon or Windows+Alt+K).
/// Windows shows it for a call it is told of, and says when the person used it; the page with the call decides and tells the outcome. A Windows
/// without it changes nothing in the call.
/// </summary>
internal static class TaskbarMic
{
    private static VoipCallCoordinator? _coordinator;
    private static VoipPhoneCall? _call;

    /// <summary>The page whose call is on the taskbar.</summary>
    public static CoreWebView2? Page { get; private set; }

    /// <summary>The page has a call in which the person may speak, with the microphone on or off.</summary>
    public static void Show(CoreWebView2 page, bool on)
    {
        Page = page;
        try
        {
            if (_coordinator is null)
            {
                var ui = SynchronizationContext.Current;
                _coordinator = VoipCallCoordinator.GetDefault();
                // Said on a thread of Windows' own.
                _coordinator.MuteStateChanged += (_, e) =>
                {
                    var wanted = new BridgeMessage("mic", On: !e.Muted).ToJson();
                    ui?.Post(_ => Page?.PostWebMessageAsJson(wanted), null);
                };
            }

            if (_call is null)
            {
                _call = _coordinator.RequestNewOutgoingCall("call", "BlueChat", "BlueChat", VoipPhoneCallMedia.Audio);
                // Another app's call: Windows puts this one aside, only on the taskbar; what is said here is the person's to decide.
                _call.HoldRequested += (call, _) => call.NotifyCallHeld();
                _call.ResumeRequested += (call, _) => call.NotifyCallActive();
                _call.EndRequested += (call, _) => call.NotifyCallEnded();
                _call.NotifyCallActive();
            }

            if (on)
            {
                _coordinator.NotifyUnmuted();
            }
            else
            {
                _coordinator.NotifyMuted();
            }
        }
        catch (Exception e) when (IsMissing(e))
        {
            _call = null;
        }
    }

    /// <summary>The page has no call any more: left, or another document in its place.</summary>
    public static void End(CoreWebView2? page)
    {
        if (page is null || page != Page)
        {
            return;
        }

        Page = null;
        var call = _call;
        _call = null;
        try
        {
            call?.NotifyCallEnded();
        }
        catch (Exception e) when (IsMissing(e))
        {
            // Windows ended it already.
        }
    }

    private static bool IsMissing(Exception e) =>
        e is COMException or TypeLoadException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException;
}
