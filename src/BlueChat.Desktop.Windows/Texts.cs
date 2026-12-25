namespace BlueChat.Desktop.Windows;

/// <summary>The few words the app itself shows (the web app has its own): English, or Vietnamese once the person chose it in the
/// web app's Settings (kept in desktop.json). English is every Blue app's default (owner's decision 2026-12-14), not Windows' language.</summary>
internal static class Texts
{
    /// <summary>The chosen language, set at start from desktop.json.</summary>
    public static string? Language { get; set; }

    private static bool Vietnamese => Language == "vi";

    public static string Open => Vietnamese ? "Mở BlueChat" : "Open BlueChat";

    public static string StartWithWindows => Vietnamese ? "Khởi động cùng Windows" : "Start with Windows";
    public static string KeepOnTop => Vietnamese ? "Ghim cửa sổ lên trên cùng" : "Keep window on top";

    public static string CheckUpdates => Vietnamese ? "Kiểm tra bản cập nhật" : "Check for updates";

    public static string Restart => Vietnamese ? "Khởi động lại để cập nhật" : "Restart to update";

    public static string Quit => Vietnamese ? "Thoát" : "Quit";

    public static string QuitQuestion => Vietnamese
        ? "Bạn đang trong cuộc gọi hoặc còn tin nhắn đang gửi. Vẫn thoát?"
        : "You're in a call, or messages are still being sent. Quit anyway?";

    public static string Unreachable => Vietnamese ? "Không kết nối được tới BlueChat. Đang thử lại…" : "BlueChat can't be reached. Trying again…";

    public static string ServerTitle => Vietnamese ? "Máy chủ BlueChat" : "BlueChat server";

    public static string ServerPrompt => Vietnamese ? "Địa chỉ BlueChat của tổ chức bạn (ví dụ https://chat.congty.vn):" : "Your organization's BlueChat address (for example https://chat.example.com):";

    public static string ServerInvalid => Vietnamese ? "Nhập địa chỉ https đầy đủ." : "Enter a full https address.";

    public static string Ok => "OK";

    public static string UninstallQuestion => Vietnamese
        ? "Gỡ BlueChat khỏi máy tính này? Bạn sẽ bị đăng xuất ở đây; các cuộc trò chuyện vẫn còn trên máy chủ."
        : "Remove BlueChat from this computer? You will be signed out here; your chats stay on the server.";

    public static string Close => Vietnamese ? "Đóng" : "Close";

    public static string Reply => Vietnamese ? "Trả lời" : "Reply";

    public static string Send => Vietnamese ? "Gửi" : "Send";

    public static string Unread(int count) => Vietnamese ? $"{count} mục chưa đọc" : $"{count} unread";

    public static string Cancel => Vietnamese ? "Huỷ" : "Cancel";

    public static string UpToDate => Vietnamese ? "Bạn đang dùng bản mới nhất." : "You have the latest version.";

    public static string UpdateReady(string version) => Vietnamese ? $"Bản {version} đã sẵn sàng; khởi động lại để dùng." : $"Version {version} is ready; restart to use it.";

    public static string StillRunning => Vietnamese ? "BlueChat vẫn chạy ở khay hệ thống." : "BlueChat keeps running in the notification area.";

    public static string ShortcutTaken(string shortcut) => Vietnamese
        ? $"Không đặt được phím tắt tắt mic {shortcut} (ứng dụng khác đang dùng)."
        : $"The mute shortcut {shortcut} could not be set (another app uses it).";

    public static string RuntimeMissing => Vietnamese
        ? "Cần WebView2 Runtime của Microsoft (có sẵn trên Windows 10/11 cập nhật). Cài từ trang Microsoft rồi mở lại BlueChat."
        : "Microsoft WebView2 Runtime is needed (included in up-to-date Windows 10/11). Install it from Microsoft and open BlueChat again.";
}
