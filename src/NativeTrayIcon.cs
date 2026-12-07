using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace AMLyrics {
 [StructLayout(LayoutKind.Sequential)]
 public struct NativePoint {
  public int X;
  public int Y;

  public NativePoint(int x, int y) {
   X = x;
   Y = y;
  }
 }

 public sealed class NativeDisplayMonitor {
  public IntPtr Handle;
  public string DeviceName;
  public int WorkLeft;
  public int WorkTop;
  public int WorkRight;
  public int WorkBottom;
  public int MonitorLeft;
  public int MonitorTop;
  public int MonitorRight;
  public int MonitorBottom;
  public bool IsPrimary;
 }

 public static class NativeDisplayHelper {
  const uint MONITOR_DEFAULTTOPRIMARY = 1;
  const uint MONITOR_DEFAULTTONEAREST = 2;
  const uint MONITORINFOF_PRIMARY = 1;

  [StructLayout(LayoutKind.Sequential)]
  struct NativeRect {
   public int Left;
   public int Top;
   public int Right;
   public int Bottom;
  }

  [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
  struct MONITORINFOEXW {
   public int cbSize;
   public NativeRect rcMonitor;
   public NativeRect rcWork;
   public uint dwFlags;
   [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
   public string szDevice;
  }

  delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref NativeRect lprcMonitor, IntPtr dwData);

  [DllImport("user32.dll", ExactSpelling = true)]
  [return: MarshalAs(UnmanagedType.Bool)]
  static extern bool GetCursorPos(out NativePoint lpPoint);

  [DllImport("user32.dll", ExactSpelling = true)]
  static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

  [DllImport("user32.dll", ExactSpelling = true)]
  static extern IntPtr MonitorFromPoint(NativePoint pt, uint dwFlags);

  [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
  [return: MarshalAs(UnmanagedType.Bool)]
  static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFOEXW lpmi);

  [DllImport("user32.dll", ExactSpelling = true)]
  [return: MarshalAs(UnmanagedType.Bool)]
  static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

  public static bool TryGetCursorPos(out NativePoint pt) {
   return GetCursorPos(out pt);
  }

  public static List<NativeDisplayMonitor> EnumerateMonitors() {
   var monitors = new List<NativeDisplayMonitor>();
   MonitorEnumProc proc = (IntPtr hMonitor, IntPtr hdcMonitor, ref NativeRect lprcMonitor, IntPtr dwData) => {
    NativeDisplayMonitor info = TryReadMonitorInfo(hMonitor);
    if (info != null) {
     monitors.Add(info);
    }
    return true;
   };
   EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, proc, IntPtr.Zero);
   GC.KeepAlive(proc);
   return monitors;
  }

  public static NativeDisplayMonitor FindMonitorByDeviceName(string deviceName) {
   if (string.IsNullOrWhiteSpace(deviceName)) return null;
   List<NativeDisplayMonitor> monitors = EnumerateMonitors();
   for (int i = 0; i < monitors.Count; i++) {
    NativeDisplayMonitor mon = monitors[i];
    if (mon != null && string.Equals(mon.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase)) {
     return mon;
    }
   }
   return null;
  }

  public static NativeDisplayMonitor GetMonitorFromHandle(IntPtr hwnd) {
   if (hwnd == IntPtr.Zero) return GetPrimaryMonitor();
   IntPtr hMonitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
   return TryReadMonitorInfo(hMonitor);
  }

  public static NativeDisplayMonitor GetMonitorFromPoint(int x, int y) {
   IntPtr hMonitor = MonitorFromPoint(new NativePoint(x, y), MONITOR_DEFAULTTONEAREST);
   return TryReadMonitorInfo(hMonitor);
  }

  public static NativeDisplayMonitor GetPrimaryMonitor() {
   IntPtr hMonitor = MonitorFromPoint(new NativePoint(0, 0), MONITOR_DEFAULTTOPRIMARY);
   NativeDisplayMonitor primary = TryReadMonitorInfo(hMonitor);
   if (primary != null) return primary;
   List<NativeDisplayMonitor> monitors = EnumerateMonitors();
   for (int i = 0; i < monitors.Count; i++) {
    if (monitors[i] != null && monitors[i].IsPrimary) return monitors[i];
   }
   return monitors.Count > 0 ? monitors[0] : null;
  }

  static NativeDisplayMonitor TryReadMonitorInfo(IntPtr hMonitor) {
   if (hMonitor == IntPtr.Zero) return null;
   var mi = new MONITORINFOEXW();
   mi.cbSize = Marshal.SizeOf(typeof(MONITORINFOEXW));
   if (!GetMonitorInfoW(hMonitor, ref mi)) return null;
   return new NativeDisplayMonitor {
    Handle = hMonitor,
    DeviceName = mi.szDevice ?? string.Empty,
    WorkLeft = mi.rcWork.Left,
    WorkTop = mi.rcWork.Top,
    WorkRight = mi.rcWork.Right,
    WorkBottom = mi.rcWork.Bottom,
    MonitorLeft = mi.rcMonitor.Left,
    MonitorTop = mi.rcMonitor.Top,
    MonitorRight = mi.rcMonitor.Right,
    MonitorBottom = mi.rcMonitor.Bottom,
    IsPrimary = (mi.dwFlags & MONITORINFOF_PRIMARY) != 0
   };
  }
 }

 public sealed class NativeTrayIcon : IDisposable {
  public const int WM_TRAYICON = 0x8001;

  const uint TrayIconId = 1;
  const uint NIM_ADD = 0x00000000;
  const uint NIM_MODIFY = 0x00000001;
  const uint NIM_DELETE = 0x00000002;

  const uint NIF_MESSAGE = 0x00000001;
  const uint NIF_ICON = 0x00000002;
  const uint NIF_TIP = 0x00000004;

  const int WM_NULL = 0x0000;
  const int WM_CONTEXTMENU = 0x007B;
  const int WM_LBUTTONDBLCLK = 0x0203;
  const int WM_RBUTTONUP = 0x0205;

  const uint MF_STRING = 0x00000000;
  const uint TPM_RIGHTBUTTON = 0x0002;
  const uint TPM_NONOTIFY = 0x0080;
  const uint TPM_RETURNCMD = 0x0100;

  const int IDI_APPLICATION = 32512;

  const uint CmdShowLyrics = 1001;
  const uint CmdToggleLock = 1002;
  const uint CmdExit = 1003;

  [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
  struct NOTIFYICONDATAW {
   public int cbSize;
   public IntPtr hWnd;
   public uint uID;
   public uint uFlags;
   public uint uCallbackMessage;
   public IntPtr hIcon;
   [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
   public string szTip;
   public uint dwState;
   public uint dwStateMask;
   [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
   public string szInfo;
   public uint uTimeoutOrVersion;
   [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
   public string szInfoTitle;
   public uint dwInfoFlags;
   public Guid guidItem;
   public IntPtr hBalloonIcon;
  }

  [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
  [return: MarshalAs(UnmanagedType.Bool)]
  static extern bool Shell_NotifyIconW(uint dwMessage, ref NOTIFYICONDATAW lpData);

  [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
  static extern uint ExtractIconExW(string lpszFile, int nIconIndex, IntPtr[] phiconLarge, IntPtr[] phiconSmall, uint nIcons);

  [DllImport("user32.dll", CharSet = CharSet.Unicode)]
  static extern IntPtr LoadIconW(IntPtr hInstance, IntPtr lpIconName);

  [DllImport("user32.dll", SetLastError = true)]
  [return: MarshalAs(UnmanagedType.Bool)]
  static extern bool DestroyIcon(IntPtr hIcon);

  [DllImport("user32.dll", CharSet = CharSet.Unicode)]
  static extern uint RegisterWindowMessageW(string lpString);

  [DllImport("user32.dll", SetLastError = true)]
  static extern IntPtr CreatePopupMenu();

  [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
  [return: MarshalAs(UnmanagedType.Bool)]
  static extern bool AppendMenuW(IntPtr hMenu, uint uFlags, UIntPtr uIDNewItem, string lpNewItem);

  [DllImport("user32.dll", SetLastError = true)]
  static extern uint TrackPopupMenuEx(IntPtr hmenu, uint fuFlags, int x, int y, IntPtr hwnd, IntPtr lptpm);

  [DllImport("user32.dll", SetLastError = true)]
  [return: MarshalAs(UnmanagedType.Bool)]
  static extern bool DestroyMenu(IntPtr hMenu);

  [DllImport("user32.dll")]
  [return: MarshalAs(UnmanagedType.Bool)]
  static extern bool SetForegroundWindow(IntPtr hWnd);

  [DllImport("user32.dll", CharSet = CharSet.Unicode)]
  [return: MarshalAs(UnmanagedType.Bool)]
  static extern bool PostMessageW(IntPtr hWnd, int Msg, IntPtr wParam, IntPtr lParam);

  [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
  static extern uint GetModuleFileNameW(IntPtr hModule, StringBuilder lpFilename, int nSize);

  readonly IntPtr ownerHwnd;
  readonly int taskbarCreatedMessage;
  IntPtr iconHandle;
  bool ownsIconHandle;
  bool iconAdded;
  bool menuOpen;
  bool disposed;
  string tooltip;
  string lockMenuText = "锁定歌词（Ctrl+Alt+Shift+L）";

  public event EventHandler DoubleClick;
  public event EventHandler ShowLyricsRequested;
  public event EventHandler ToggleLockRequested;
  public event EventHandler ExitRequested;

  public string LockMenuText {
   get { return lockMenuText; }
   set {
    lockMenuText = string.IsNullOrWhiteSpace(value) ? "锁定歌词（Ctrl+Alt+Shift+L）" : value;
   }
  }

  public string Tooltip {
   get { return tooltip; }
   set {
    tooltip = TruncateTip(value);
    if (!disposed && iconAdded) {
     NOTIFYICONDATAW data = CreateNotifyData(NIF_MESSAGE | NIF_ICON | NIF_TIP);
     Shell_NotifyIconW(NIM_MODIFY, ref data);
    }
   }
  }

  public NativeTrayIcon(IntPtr ownerHwnd, string tooltip = "Apple Music 桌面歌词 · 双击显示") {
   if (ownerHwnd == IntPtr.Zero) throw new ArgumentException("Owner window handle must be non-zero.", "ownerHwnd");
   this.ownerHwnd = ownerHwnd;
   this.tooltip = TruncateTip(tooltip);
   uint regMsg = RegisterWindowMessageW("TaskbarCreated");
   taskbarCreatedMessage = regMsg != 0 ? unchecked((int)regMsg) : 0;
   iconHandle = LoadTrayIconHandle(out ownsIconHandle);
   RegisterIcon();
  }

  public bool ProcessWindowMessage(int msg, IntPtr wParam, IntPtr lParam, ref bool handled) {
   if (disposed) return false;

   if (taskbarCreatedMessage != 0 && msg == taskbarCreatedMessage) {
    RegisterIcon();
    return false;
   }

   if (msg != WM_TRAYICON) return false;

   int notifyMsg = unchecked((int)(lParam.ToInt64() & 0xFFFF));
   if (notifyMsg == WM_LBUTTONDBLCLK) {
    EventHandler handler = DoubleClick;
    if (handler != null) handler(this, EventArgs.Empty);
    handled = true;
    return true;
   }

   if (notifyMsg == WM_RBUTTONUP || notifyMsg == WM_CONTEXTMENU) {
    ShowContextMenu();
    handled = true;
    return true;
   }

   return false;
  }

  void RegisterIcon() {
   if (disposed || ownerHwnd == IntPtr.Zero) return;
   NOTIFYICONDATAW data = CreateNotifyData(NIF_MESSAGE | NIF_ICON | NIF_TIP);
   if (Shell_NotifyIconW(NIM_ADD, ref data)) {
    iconAdded = true;
    return;
   }
   if (Shell_NotifyIconW(NIM_MODIFY, ref data)) {
    iconAdded = true;
   }
  }

  void ShowContextMenu() {
   if (disposed || menuOpen || ownerHwnd == IntPtr.Zero) return;
   menuOpen = true;
   try {
    IntPtr menu = CreatePopupMenu();
    if (menu == IntPtr.Zero) return;
    try {
     AppendMenuW(menu, MF_STRING, new UIntPtr(CmdShowLyrics), "显示歌词");
     AppendMenuW(menu, MF_STRING, new UIntPtr(CmdToggleLock), lockMenuText);
     AppendMenuW(menu, MF_STRING, new UIntPtr(CmdExit), "退出");

     NativePoint cursor;
     if (!NativeDisplayHelper.TryGetCursorPos(out cursor)) {
      cursor = new NativePoint(0, 0);
     }
     SetForegroundWindow(ownerHwnd);
     uint cmd = TrackPopupMenuEx(menu, TPM_RIGHTBUTTON | TPM_RETURNCMD | TPM_NONOTIFY, cursor.X, cursor.Y, ownerHwnd, IntPtr.Zero);
     PostMessageW(ownerHwnd, WM_NULL, IntPtr.Zero, IntPtr.Zero);

     if (cmd == CmdShowLyrics) {
      EventHandler handler = ShowLyricsRequested;
      if (handler != null) handler(this, EventArgs.Empty);
     } else if (cmd == CmdToggleLock) {
      EventHandler handler = ToggleLockRequested;
      if (handler != null) handler(this, EventArgs.Empty);
     } else if (cmd == CmdExit) {
      EventHandler handler = ExitRequested;
      if (handler != null) handler(this, EventArgs.Empty);
     }
    } finally {
     DestroyMenu(menu);
    }
   } finally {
    menuOpen = false;
   }
  }

  NOTIFYICONDATAW CreateNotifyData(uint flags) {
   var data = new NOTIFYICONDATAW();
   data.cbSize = Marshal.SizeOf(typeof(NOTIFYICONDATAW));
   data.hWnd = ownerHwnd;
   data.uID = TrayIconId;
   data.uFlags = flags;
   data.uCallbackMessage = (uint)WM_TRAYICON;
   data.hIcon = iconHandle;
   data.szTip = tooltip ?? string.Empty;
   return data;
  }

  static string TruncateTip(string value) {
   if (string.IsNullOrEmpty(value)) return string.Empty;
   return value.Length <= 127 ? value : value.Substring(0, 127);
  }

  static string ResolveExecutablePath() {
   try {
    var buffer = new StringBuilder(1024);
    uint len = GetModuleFileNameW(IntPtr.Zero, buffer, buffer.Capacity);
    if (len > 0 && len < (uint)buffer.Capacity) {
     return buffer.ToString();
    }
   } catch { }
   try {
    using (Process current = Process.GetCurrentProcess()) {
     if (current.MainModule != null) return current.MainModule.FileName;
    }
   } catch { }
   return null;
  }

  static IntPtr LoadTrayIconHandle(out bool ownsHandle) {
   ownsHandle = false;
   try {
    string exePath = ResolveExecutablePath();
    if (!string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath)) {
     var largeIcons = new IntPtr[1];
     var smallIcons = new IntPtr[1];
     uint extracted = ExtractIconExW(exePath, 0, largeIcons, smallIcons, 1);
     if (extracted > 0 && extracted != uint.MaxValue) {
      if (smallIcons[0] != IntPtr.Zero) {
       if (largeIcons[0] != IntPtr.Zero) DestroyIcon(largeIcons[0]);
       ownsHandle = true;
       return smallIcons[0];
      }
      if (largeIcons[0] != IntPtr.Zero) {
       ownsHandle = true;
       return largeIcons[0];
      }
     }
     if (smallIcons[0] != IntPtr.Zero) DestroyIcon(smallIcons[0]);
     if (largeIcons[0] != IntPtr.Zero) DestroyIcon(largeIcons[0]);
    }
   } catch { }
   return LoadIconW(IntPtr.Zero, new IntPtr(IDI_APPLICATION));
  }

  public void Dispose() {
   if (disposed) return;
   disposed = true;
   if (iconAdded && ownerHwnd != IntPtr.Zero) {
    NOTIFYICONDATAW data = CreateNotifyData(0);
    Shell_NotifyIconW(NIM_DELETE, ref data);
    iconAdded = false;
   }
   if (ownsIconHandle && iconHandle != IntPtr.Zero) {
    DestroyIcon(iconHandle);
   }
   iconHandle = IntPtr.Zero;
   ownsIconHandle = false;
  }
 }
}
