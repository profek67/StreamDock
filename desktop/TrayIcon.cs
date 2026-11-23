using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Interop;

internal sealed class TrayIcon : IDisposable
{
    private const uint AddIcon = 0;
    private const uint DeleteIcon = 2;
    private const int Callback = 0x8000 + 7;
    private const int LeftButtonUp = 0x0202;
    private const int RightButtonUp = 0x0205;

    private readonly Window window;
    private readonly Action open, exit;
    private readonly uint activationMessage, taskbarCreated;
    private HwndSource source;
    private NotifyData data;
    private bool visible;

    public TrayIcon(Window window, string dataDirectory, Action open, Action exit)
    {
        this.window = window;
        this.open = open;
        this.exit = exit;
        activationMessage = ActivationMessage(dataDirectory);
        taskbarCreated = RegisterWindowMessage("TaskbarCreated");
        window.SourceInitialized += Attach;
    }

    public static bool ActivateExisting(string dataDirectory)
    {
        uint message = ActivationMessage(dataDirectory);
        return message != 0 && PostMessage(new IntPtr(0xffff), message, IntPtr.Zero, IntPtr.Zero);
    }

    private static uint ActivationMessage(string dataDirectory)
    {
        string path = dataDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StreamDock");
        string canonical = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).ToUpperInvariant();
        using (SHA256 sha = SHA256.Create())
            return RegisterWindowMessage("StreamDock.Activate." + Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(canonical))));
    }

    private void Attach(object sender, EventArgs args)
    {
        source = (HwndSource)PresentationSource.FromVisual(window);
        if (source == null) return;
        source.AddHook(WindowMessage);
        data = new NotifyData
        {
            Size = (uint)Marshal.SizeOf(typeof(NotifyData)), Window = source.Handle, Id = 1, Flags = 7,
            Callback = Callback, Tip = "StreamDock", Info = "", InfoTitle = ""
        };
    }

    public bool Show()
    {
        if (source == null) return false;
        if (visible) return true;
        if (data.Icon == IntPtr.Zero)
        {
            IntPtr large, small;
            ExtractIconEx(typeof(TrayIcon).Assembly.Location, 0, out large, out small, 1);
            if (small == IntPtr.Zero) small = large;
            else if (large != IntPtr.Zero) DestroyIcon(large);
            data.Icon = small;
        }
        visible = data.Icon != IntPtr.Zero && Shell_NotifyIcon(AddIcon, ref data);
        return visible;
    }

    public void Hide()
    {
        if (!visible) return;
        Shell_NotifyIcon(DeleteIcon, ref data);
        visible = false;
    }

    private IntPtr WindowMessage(IntPtr hwnd, int message, IntPtr wparam, IntPtr lparam, ref bool handled)
    {
        if (activationMessage != 0 && message == activationMessage)
        {
            window.Dispatcher.BeginInvoke(open);
            handled = true;
        }
        else if (visible && taskbarCreated != 0 && message == taskbarCreated)
        {
            visible = Shell_NotifyIcon(AddIcon, ref data);
            if (!visible) window.Dispatcher.BeginInvoke(open);
        }
        else if (message == Callback && wparam.ToInt64() == data.Id)
        {
            if (lparam.ToInt64() == LeftButtonUp) window.Dispatcher.BeginInvoke(open);
            if (lparam.ToInt64() == RightButtonUp) window.Dispatcher.BeginInvoke(new Action(ShowMenu));
            handled = true;
        }
        return IntPtr.Zero;
    }

    private void ShowMenu()
    {
        if (!visible) return;
        IntPtr menu = CreatePopupMenu();
        if (menu == IntPtr.Zero) { open(); return; }
        try
        {
            if (!AppendMenu(menu, 0, new UIntPtr(1), "Open StreamDock")
                || !AppendMenu(menu, 0, new UIntPtr(2), "Exit StreamDock")) { open(); return; }
            ScreenPoint point;
            if (!GetCursorPos(out point)) { open(); return; }
            SetForegroundWindow(data.Window);
            uint command = TrackPopupMenu(menu, 0x182, point.X, point.Y, 0, data.Window, IntPtr.Zero);
            PostMessage(data.Window, 0, IntPtr.Zero, IntPtr.Zero);
            if (command == 1) open();
            if (command == 2) exit();
        }
        finally { DestroyMenu(menu); }
    }

    public void Dispose()
    {
        Hide();
        window.SourceInitialized -= Attach;
        if (source != null && !source.IsDisposed) source.RemoveHook(WindowMessage);
        if (data.Icon != IntPtr.Zero)
        {
            DestroyIcon(data.Icon);
            data.Icon = IntPtr.Zero;
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyData
    {
        public uint Size;
        public IntPtr Window;
        public uint Id, Flags;
        public int Callback;
        public IntPtr Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State, StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public uint Timeout;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
        public uint InfoFlags;
        public Guid ItemGuid;
        public IntPtr BalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ScreenPoint { public int X, Y; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(uint command, ref NotifyData item);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconEx(string filename, int index, out IntPtr large, out IntPtr small, uint count);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr handle);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool PostMessage(IntPtr window, uint message, IntPtr wparam, IntPtr lparam);
    [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out ScreenPoint point);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenu(IntPtr menu, uint flags, UIntPtr command, string caption);
    [DllImport("user32.dll")]
    private static extern uint TrackPopupMenu(IntPtr menu, uint flags, int x, int y, int reserved, IntPtr window, IntPtr rect);
}
