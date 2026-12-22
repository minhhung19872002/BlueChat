using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace BlueChat.Desktop.Windows;

/// <summary>The unread count on the app's taskbar button (T-902), as an overlay icon: 1 to 9, then "9+".</summary>
internal static class TaskbarBadge
{
    /// <summary>Windows sends this once the window has its taskbar button; an overlay set earlier is lost.</summary>
    public static readonly int ButtonCreated = RegisterWindowMessage("TaskbarButtonCreated");

    public static void Set(IntPtr window, int count)
    {
        ITaskbarList3 taskbar;
        try
        {
            taskbar = (ITaskbarList3)new TaskbarList();
        }
        catch (COMException)
        {
            return; // no taskbar (another shell)
        }

        taskbar.HrInit();
        if (count <= 0)
        {
            taskbar.SetOverlayIcon(window, IntPtr.Zero, null);
            return;
        }

        var icon = Draw(count > 9 ? "9+" : count.ToString(System.Globalization.CultureInfo.InvariantCulture));
        taskbar.SetOverlayIcon(window, icon, Texts.Unread(count));
        DestroyIcon(icon); // the taskbar keeps its own copy
    }

    private static IntPtr Draw(string text)
    {
        using var picture = new Bitmap(32, 32);
        using var canvas = Graphics.FromImage(picture);
        canvas.SmoothingMode = SmoothingMode.AntiAlias;
        canvas.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        using var fill = new SolidBrush(Color.FromArgb(200, 30, 45));
        canvas.FillEllipse(fill, 0, 0, 31, 31);
        using var font = new Font("Segoe UI", text.Length > 1 ? 16 : 21, FontStyle.Bold, GraphicsUnit.Pixel);
        using var middle = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        canvas.DrawString(text, font, Brushes.White, new RectangleF(0, 0, 32, 32), middle);
        return picture.GetHicon();
    }

    [ComImport, Guid("56FDF344-FD6D-11d0-958A-006097C9A090")]
    private class TaskbarList;

    // Only the slots up to SetOverlayIcon, in the interface's order.
    [ComImport, Guid("ea1afb91-9e28-4b86-90e9-9e9f8a5eefaf"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITaskbarList3
    {
        [PreserveSig] int HrInit();
        [PreserveSig] int AddTab(IntPtr window);
        [PreserveSig] int DeleteTab(IntPtr window);
        [PreserveSig] int ActivateTab(IntPtr window);
        [PreserveSig] int SetActiveAlt(IntPtr window);
        [PreserveSig] int MarkFullscreenWindow(IntPtr window, [MarshalAs(UnmanagedType.Bool)] bool on);
        [PreserveSig] int SetProgressValue(IntPtr window, ulong completed, ulong total);
        [PreserveSig] int SetProgressState(IntPtr window, int flags);
        [PreserveSig] int RegisterTab(IntPtr tab, IntPtr window);
        [PreserveSig] int UnregisterTab(IntPtr tab);
        [PreserveSig] int SetTabOrder(IntPtr tab, IntPtr before);
        [PreserveSig] int SetTabActive(IntPtr tab, IntPtr window, uint reserved);
        [PreserveSig] int ThumbBarAddButtons(IntPtr window, uint count, IntPtr buttons);
        [PreserveSig] int ThumbBarUpdateButtons(IntPtr window, uint count, IntPtr buttons);
        [PreserveSig] int ThumbBarSetImageList(IntPtr window, IntPtr images);
        [PreserveSig] int SetOverlayIcon(IntPtr window, IntPtr icon, [MarshalAs(UnmanagedType.LPWStr)] string? description);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int RegisterWindowMessage(string name);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr icon);
}
