using System.Runtime.InteropServices;
using Icon = System.Drawing.Icon;
using Point = System.Drawing.Point;

namespace CoTab.Helpers;

internal sealed class TrayIcon(IntPtr window, Icon icon, string tooltip)
{
    internal const int CallbackMessage = 0x8002;
    internal const int Selected = 0x0400;
    internal const int KeyboardSelected = 0x0401;
    internal const int ContextMenu = 0x007B;
    internal const int LeftButtonUp = 0x0202;
    internal const int RightButtonUp = 0x0205;

    private const uint Add = 0;
    private const uint Modify = 1;
    private const uint Delete = 2;
    private const uint SetVersion = 4;
    private const uint MessageFlag = 0x01;
    private const uint IconFlag = 0x02;
    private const uint TooltipFlag = 0x04;
    private const uint BalloonFlag = 0x10;
    private const uint ShowTooltipFlag = 0x80;
    private const uint NotificationVersion = 4;

    internal bool IsRegistered { get; private set; }

    internal bool Register(bool verify)
    {
        if (IsRegistered && !verify) return true;

        var data = CreateData();
        // NIM_MODIFY confirms that Explorer still owns our entry without removing it.
        data.Flags = MessageFlag | IconFlag | TooltipFlag | ShowTooltipFlag;
        data.CallbackMessage = CallbackMessage;
        data.Icon = icon.Handle;
        data.Tooltip = tooltip;
        if (IsRegistered && Shell_NotifyIcon(Modify, ref data)) return true;

        IsRegistered = Shell_NotifyIcon(Add, ref data);
        if (IsRegistered)
        {
            data.Version = NotificationVersion;
            Shell_NotifyIcon(SetVersion, ref data);
        }

        return IsRegistered;
    }

    internal void ShowHint()
    {
        var data = CreateData();
        data.Flags = BalloonFlag;
        data.InfoTitle = tooltip;
        data.Info = "已启动。图标在右下角系统托盘的 ^ 溢出区，可拖出来固定。";
        data.InfoFlags = 1; // Information icon.
        Shell_NotifyIcon(Modify, ref data);
    }

    internal void Remove()
    {
        var data = CreateData();
        Shell_NotifyIcon(Delete, ref data);
        IsRegistered = false;
    }

    internal static Point ReadAnchor(IntPtr value)
    {
        var packed = value.ToInt64();
        return new Point(unchecked((short)packed), unchecked((short)(packed >> 16)));
    }

    private NotificationData CreateData() => new()
    {
        Size = Marshal.SizeOf<NotificationData>(),
        Window = window,
        Id = 1,
        Tooltip = string.Empty,
        Info = string.Empty,
        InfoTitle = string.Empty
    };

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotificationData
    {
        internal int Size;
        internal IntPtr Window;
        internal uint Id;
        internal uint Flags;
        internal uint CallbackMessage;
        internal IntPtr Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] internal string Tooltip;
        internal uint State;
        internal uint StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] internal string Info;
        internal uint Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] internal string InfoTitle;
        internal uint InfoFlags;
        internal Guid Guid;
        internal IntPtr BalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Shell_NotifyIcon(uint message, ref NotificationData data);
}
