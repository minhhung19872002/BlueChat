using System.Runtime.InteropServices;

namespace BlueChat.Desktop.Windows;

/// <summary>
/// Whether Windows' own "Do not disturb" is on (T-909): <c>ToastNotificationManagerForUser.NotificationMode</c> (Microsoft Learn, read
/// 2026-12-22), other than <c>Unrestricted</c>. Asked through COM, so the app does not carry the Windows SDK's projection for one value.
/// A Windows without it (before Windows 11 build 23504) counts as not quiet.
/// </summary>
internal static class WindowsQuiet
{
    private static bool _missing;

    public static bool On
    {
        get
        {
            if (_missing)
            {
                return false;
            }

            var (name, factory, user) = (IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            try
            {
                const string type = "Windows.UI.Notifications.ToastNotificationManager";
                if (WindowsCreateString(type, type.Length, out name) != 0 || RoGetActivationFactory(name, typeof(IManagerStatics5).GUID, out factory) != 0
                    || ((IManagerStatics5)Marshal.GetObjectForIUnknown(factory)).GetDefault(out user) != 0)
                {
                    _missing = true;
                    return false;
                }

                return ((IManagerForUser3)Marshal.GetObjectForIUnknown(user)).GetNotificationMode(out var mode) == 0 && mode != 0;
            }
            catch (Exception e) when (e is InvalidCastException or COMException or DllNotFoundException or EntryPointNotFoundException)
            {
                _missing = true;
                return false;
            }
            finally
            {
                if (user != IntPtr.Zero)
                {
                    Marshal.Release(user);
                }

                if (factory != IntPtr.Zero)
                {
                    Marshal.Release(factory);
                }

                _ = WindowsDeleteString(name);
            }
        }
    }

    // Windows Runtime interfaces: after IUnknown come IInspectable's three slots, then their own.
    [ComImport, Guid("d6f5f569-d40d-407c-8989-88cab42cfd14"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IManagerStatics5
    {
        void GetIids();
        void GetRuntimeClassName();
        void GetTrustLevel();
        [PreserveSig] int GetDefault(out IntPtr manager);
    }

    [ComImport, Guid("3efcb176-6cc1-56dc-973b-251f7aacb1c5"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IManagerForUser3
    {
        void GetIids();
        void GetRuntimeClassName();
        void GetTrustLevel();
        [PreserveSig] int GetNotificationMode(out int mode);
    }

    [DllImport("combase.dll", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int WindowsCreateString(string text, int length, out IntPtr handle);

    [DllImport("combase.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int WindowsDeleteString(IntPtr handle);

    [DllImport("combase.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int RoGetActivationFactory(IntPtr type, in Guid iid, out IntPtr factory);
}
