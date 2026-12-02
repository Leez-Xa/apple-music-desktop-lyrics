using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using System.Runtime.InteropServices;

namespace AMLyrics {
 public sealed partial class LyricsWindow : Window {
  // Neutral OKLCH roles mapped to sRGB: ink L~0.96, muted L~0.75.
  internal static readonly Brush Ink = Brush("#F4F4F5");
  internal static readonly Brush Muted = Brush("#B0B0B8");
  const double AutoFadeDelaySeconds = 5.0;
  readonly LyricsTrackPresenter current = new LyricsTrackPresenter();
  readonly LyricsTrackPresenter next = new LyricsTrackPresenter();
  readonly LyricsTrackPresenter third = new LyricsTrackPresenter();
  readonly IMediaSource media;
  readonly LocalLyricsProvider local;
  readonly LyricSession lyrics;
  readonly MultiSourceLyricsProvider online;
  readonly AppleMusicNativeLyricsService nativeLyrics;
  readonly LyricTiming timing = new LyricTiming();
  readonly PlaybackClock playbackClock = new PlaybackClock();
  readonly SweepTimeSmoother sweepSmoother = new SweepTimeSmoother();
  readonly LyricsAutoCalibrator autoCalibrator = new LyricsAutoCalibrator();
  readonly LyricsDisplaySettings displaySettings = new LyricsDisplaySettings();
  readonly LyricsOverlayChrome overlayChrome;
  readonly LyricsSettingsPanel settingsPanel;
  readonly LyricsHitTestBridge hitTestBridge;
  readonly LyricsPreferencesStore preferencesStore;
  readonly bool smokeMode;
  readonly bool autoLaunchMode;
  bool userEnabled;
  bool startupInitialized;
  bool applyingPreferences;
  bool secondaryTrackVisible = true;
  bool threeTrackActive;
  bool lastTrackIsPlaying;
  bool renderingSubscribed;
  long lastRenderTimestamp;
  double currentActiveOffset;
  double currentPlaybackRate = 1.0;
  LyricDocument currentActiveDoc;
  bool nativeCacheWatching;
  LyricsOrientation? appliedOrientation;
  double userMaxWidth = LyricsLayoutMetrics.DefaultWidth;
  readonly TranslateTransform currentLineSlideTransform = new TranslateTransform();
  string lastAnimatedTrackKey = "";
  string lastAnimatedLineText = "";
  DateTime? pausedIdleSinceUtc;
  bool autoFadedOut;
  string configurationNotice = string.Empty;
  string hotkeyNotice = string.Empty;
  string currentTrackHeading = "Apple Music 桌面歌词";
  string currentStatusText = "等待播放";
  string currentSourceText = "自动歌词 · 多源优选";
  string currentDetailNotice = string.Empty;
  string currentTimingLabel = "默认";
  string currentLanguageStatus = string.Empty;
  string currentProviderId = string.Empty;
  System.Drawing.Icon customTrayIcon;
  readonly Grid contentRoot;
  readonly Grid tracks;
  readonly Border leftResizeHandle;
  readonly Border rightResizeHandle;
  readonly Border topResizeHandle;
  readonly Border bottomResizeHandle;
  int attempts;
  double selectedDuration;
  DateTime retryAt = DateTime.MaxValue;
  readonly DispatcherTimer timer;
  readonly Forms.NotifyIcon tray;
  readonly Forms.ToolStripMenuItem trayLockItem;
  string selectedKey = "";
  string notice = "";
  string noticeKey = "";
  string versionNotice = "";
  string versionNoticeKey = "";
  bool importing, switchingVersion, closing;
  double lyricSize = LyricsLayoutMetrics.DefaultFontSize;
  int displayedLineIndex = -1;
  IntPtr handle;
  string preferredScreenDeviceName = "";
  bool hotkeyRegistered;
  bool lockHotkeyRegistered;
  internal enum ResizeEdge { Left, Right, Top, Bottom }
  bool dragging;
  bool resizing;
  ResizeEdge resizingEdge;
  Point resizeStartScreen;
  double resizeStartWidth;
  double resizeStartLeft;
  double resizeStartRight;
  double resizeStartHeight;
  double resizeStartBottom;
  double resizeStartFontSize;
  double resizeStartVerticalHeight;
  Task pendingSelection = Task.FromResult(0);
  [StructLayout(LayoutKind.Sequential)] struct NativeRect { public int Left; public int Top; public int Right; public int Bottom; }
  [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);
  [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hwnd, int id);
  [DllImport("user32.dll", SetLastError = true)] static extern bool GetWindowRect(IntPtr hWnd, out NativeRect lpRect);
  static Brush Brush(string hex) { var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex); b.Freeze(); return b; }
  static System.Drawing.Icon LoadAppTrayIcon() {
   try {
    string exePath = System.Diagnostics.Process.GetCurrentProcess().MainModule.FileName;
    if (!string.IsNullOrWhiteSpace(exePath) && System.IO.File.Exists(exePath)) {
     return System.Drawing.Icon.ExtractAssociatedIcon(exePath);
    }
   } catch { }
   return null;
  }
  public LyricsWindow(IMediaSource media, LocalLyricsProvider local, bool smoke, bool autoLaunch = false, string settingsPath = null) {
   smokeMode = smoke;
   autoLaunchMode = autoLaunch;
   userEnabled = smoke || !autoLaunch;
   preferencesStore = new LyricsPreferencesStore(settingsPath);
   this.media = media; this.local = local;
   online = media is TestMediaSource ? null : new MultiSourceLyricsProvider();
   nativeLyrics = media is TestMediaSource ? null : new AppleMusicNativeLyricsService();
   lyrics = new LyricSession(online == null ? new LyricsProviders(local) : new LyricsProviders(local, online));
   displaySettings.Normalize();
   Title = "Apple Music 桌面歌词";
   Width = LyricsLayoutMetrics.DefaultWidth;
   SizeToContent = SizeToContent.Height;
   MinWidth = LyricsLayoutMetrics.MinimumWidth; MaxWidth = LyricsLayoutMetrics.MaximumWidth;
   MinHeight = LyricsLayoutMetrics.MinimumHeight; MaxHeight = LyricsLayoutMetrics.MaximumHeight;
   Topmost = true; AllowsTransparency = true; Background = Brushes.Transparent; Foreground = Ink;
   ShowInTaskbar = false;
   WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize;
   WindowStartupLocation = WindowStartupLocation.CenterScreen;
   FontFamily = new FontFamily("Segoe UI, Microsoft YaHei UI, Microsoft YaHei");
   FontSize = 12; UseLayoutRounding = true; SnapsToDevicePixels = true;
   AutomationProperties.SetName(this, "Apple Music 桌面歌词");

   overlayChrome = new LyricsOverlayChrome();
   settingsPanel = new LyricsSettingsPanel(RetryLyrics, () => { var ignored = ImportAsync(); }, (delta) => ChangeTiming(delta, false), () => ChangeTiming(0, true), () => { var ignored = SwitchLyricsVersionAsync(); });
   if (smokeMode) settingsPanel.AutoCloseOnDeactivate = false;
   hitTestBridge = new LyricsHitTestBridge(this);
   hitTestBridge.PassThroughScreenPoint = (screenX, screenY) => {
    if (!IsPureAdaptiveWidthActive || resizing || dragging || settingsPanel.IsOpen || overlayChrome.IsLocked || !IsVisible) return false;
    double visW = overlayChrome.ReadRenderedFrameWidth();
    if (double.IsNaN(visW) || double.IsInfinity(visW) || visW <= 0) return false;
    IntPtr hwnd = handle != IntPtr.Zero ? handle : new WindowInteropHelper(this).Handle;
    if (hwnd == IntPtr.Zero) return false;
    NativeRect rect;
    if (!GetWindowRect(hwnd, out rect)) return false;
    double scaleX, scaleY;
    if (!TryGetDpiScale(hwnd, out scaleX, out scaleY)) scaleX = 1.0;
    double centerPx = (rect.Left + rect.Right) / 2.0;
    int halfPx = (int)Math.Ceiling((visW + 10.0) * scaleX / 2.0);
    return screenX < centerPx - halfPx || screenX > centerPx + halfPx;
   };
   overlayChrome.PreviousRequested += (s,e) => { WakeFromAutoFade(); SendSmtcCommand("prev"); };
   overlayChrome.PlayPauseRequested += (s,e) => { WakeFromAutoFade(); SendSmtcCommand("toggle"); };
   overlayChrome.NextRequested += (s,e) => { WakeFromAutoFade(); SendSmtcCommand("next"); };
   overlayChrome.SettingsRequested += (s,e) => {
    WakeFromAutoFade();
    if (!settingsPanel.IsOpen && settingsPanel.WasJustDismissedByDeactivate()) return;
    if (settingsPanel.IsOpen) CloseSettings(); else OpenSettings();
   };
   overlayChrome.ToggleLockRequested += (s,e) => { WakeFromAutoFade(); SetLocked(!overlayChrome.IsLocked); };
   overlayChrome.CloseRequested += (s,e) => SetEnabled(false);
   settingsPanel.DismissRequested += (s,e) => CloseSettings();
   settingsPanel.SettingsLocationChanged += (s,e) => SavePreferences();
   settingsPanel.AppearanceChanged += (s,e) => {
    CopyDisplaySettings(settingsPanel.ReadAppearance(), displaySettings);
    ApplyDisplaySettings();
    Refresh();
    SavePreferences();
   };
   if (online != null) {
    online.NativeCacheArrived += OnNativeCacheArrived;
   }

   current.IsPrimaryTrack = true;
   current.RenderTransform = currentLineSlideTransform;
   next.IsPrimaryTrack = false;
   third.IsPrimaryTrack = false;
   current.ForegroundBrush = Ink; current.LyricsFontWeight = FontWeights.SemiBold;
   next.ForegroundBrush = Muted;
   third.ForegroundBrush = Muted;
   third.Visibility = Visibility.Collapsed;
   current.SetLyricLine("等待 Apple Music", null);
   next.SetLyricLine("播放歌曲后，在这里显示歌词", null);
   third.SetLyricLine("", null);
   AutomationProperties.SetName(current, "当前歌词或状态");
   AutomationProperties.SetName(next, "下一句歌词或说明");
   AutomationProperties.SetName(third, "第三轨翻译歌词");

   contentRoot = new Grid { Background = Brushes.Transparent };
   tracks = new Grid { Margin = new Thickness(LyricsLayoutMetrics.HorizontalPadding, 0, LyricsLayoutMetrics.HorizontalPadding, 4), VerticalAlignment = VerticalAlignment.Top };
   tracks.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
   tracks.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
   tracks.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
   Grid.SetRow(current, 0); Grid.SetRow(next, 1); Grid.SetRow(third, 2);
   next.Margin = new Thickness(0, LyricsLayoutMetrics.TrackGap, 0, 0);
   third.Margin = new Thickness(0, LyricsLayoutMetrics.CompactTrackGap, 0, 0);
   tracks.Children.Add(current); tracks.Children.Add(next); tracks.Children.Add(third);
   tracks.IsHitTestVisible = false;
   Grid.SetZIndex(overlayChrome, 10); contentRoot.Children.Add(overlayChrome);
   Grid.SetZIndex(tracks, 20); contentRoot.Children.Add(tracks);
   contentRoot.MouseLeftButtonDown += (s,e) => {
    if (overlayChrome.IsLocked || settingsPanel.IsOpen || resizing) return;
    WakeFromAutoFade();
    dragging = true;
    overlayChrome.SetHovered(false);
    try { DragMove(); KeepWindowVisible(); SavePreferences(); } catch (InvalidOperationException) { }
    finally { dragging = false; }
    e.Handled = true;
   };

   leftResizeHandle = MakeResizeHandle(ResizeEdge.Left);
   rightResizeHandle = MakeResizeHandle(ResizeEdge.Right);
   topResizeHandle = MakeResizeHandle(ResizeEdge.Top);
   bottomResizeHandle = MakeResizeHandle(ResizeEdge.Bottom);
   contentRoot.Children.Add(leftResizeHandle);
   contentRoot.Children.Add(rightResizeHandle);
   contentRoot.Children.Add(topResizeHandle);
   contentRoot.Children.Add(bottomResizeHandle);
   Grid.SetZIndex(leftResizeHandle, 30); Grid.SetZIndex(rightResizeHandle, 30);
   Grid.SetZIndex(topResizeHandle, 30); Grid.SetZIndex(bottomResizeHandle, 30);
   settingsPanel.Visibility = Visibility.Collapsed;
   settingsPanel.Margin = new Thickness(12);
   settingsPanel.AnchorTarget = contentRoot;
   settingsPanel.ToolbarSurface = overlayChrome.HoverToolbarSurface;
   var settingsLayer = new Canvas();
   Canvas.SetRight(settingsPanel, 0); Canvas.SetTop(settingsPanel, 0);
   settingsLayer.Children.Add(settingsPanel);
   Grid.SetZIndex(settingsLayer, 50); contentRoot.Children.Add(settingsLayer);
   Content = contentRoot;

   Bind(Key.O, ModifierKeys.Control, () => { var ignored = ImportAsync(); });
   Bind(Key.Q, ModifierKeys.Control, ShutdownPreservingEnabled); Bind(Key.Escape, ModifierKeys.None, CloseSettingsOrHide);
   Bind(Key.H, ModifierKeys.Control, () => SetEnabled(false)); Bind(Key.OemPlus, ModifierKeys.Control, () => ResizeLyrics(2));
   Bind(Key.Add, ModifierKeys.Control, () => ResizeLyrics(2)); Bind(Key.OemMinus, ModifierKeys.Control, () => ResizeLyrics(-2));
   Bind(Key.Subtract, ModifierKeys.Control, () => ResizeLyrics(-2));
   if (!smoke) {
    customTrayIcon = LoadAppTrayIcon();
    tray = new Forms.NotifyIcon { Text = "Apple Music 桌面歌词 · 双击显示", Icon = customTrayIcon ?? System.Drawing.SystemIcons.Application, Visible = true };
    var menu = new Forms.ContextMenuStrip();
    menu.Items.Add("显示歌词", null, (s,e) => Dispatcher.BeginInvoke(new Action(() => SetEnabled(true))));
    trayLockItem = new Forms.ToolStripMenuItem("锁定歌词（Ctrl+Alt+Shift+L）", null, (s,e) => Dispatcher.BeginInvoke(new Action(() => SetLocked(!overlayChrome.IsLocked))));
    menu.Items.Add(trayLockItem);
    menu.Items.Add("退出", null, (s,e) => Dispatcher.BeginInvoke(new Action(ShutdownPreservingEnabled)));
    tray.ContextMenuStrip = menu; tray.DoubleClick += (s,e) => Dispatcher.BeginInvoke(new Action(() => SetEnabled(true)));
   }
   SourceInitialized += (s,e) => {
    handle = new WindowInteropHelper(this).Handle;
    if (!smoke) {
     hotkeyRegistered = RegisterHotKey(handle, 1, 0x0001 | 0x0002 | 0x4000, 0x4C);
     lockHotkeyRegistered = RegisterHotKey(handle, 2, 0x0001 | 0x0002 | 0x0004 | 0x4000, 0x4C);
     UpdateHotkeyNotice();
     HwndSource.FromHwnd(handle).AddHook(WndProc);
    }
   };
   IsKeyboardFocusWithinChanged += (s,e) => {
    if (!(smokeMode && media is TestMediaSource)) UpdateHoverChrome();
   };
   overlayChrome.HoverToolbarSurface.IsKeyboardFocusWithinChanged += (s,e) => {
    if (!(smokeMode && media is TestMediaSource)) UpdateHoverChrome();
   };
   timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
   timer.Tick += (s,e) => {
    if (!(smokeMode && media is TestMediaSource)) UpdateHoverChrome();
    Refresh();
   };
   IsVisibleChanged += (s,e) => {
    if (!IsVisible) {
     overlayChrome.SetHovered(false);
     SetHighRefreshRendering(false);
    } else {
     UpdateTimerInterval(lastTrackIsPlaying, current.NeedsHighRefreshRender);
    }
   };
   SizeChanged += (s,e) => {
    if (!horizontalResizeGpuActive && (e.HeightChanged || e.WidthChanged)) KeepWindowVisible();
    overlayChrome.RepositionToolbar();
   };
   LocationChanged += (s,e) => {
    if (!dragging && !horizontalResizeGpuActive) overlayChrome.RepositionToolbar();
   };
   Loaded += (s,e) => {
    InitializeStartupState();
    ApplyDisplaySettings();
    KeepWindowVisible();
    if (ShouldStartVisible) {
     Refresh();
     if (!timer.IsEnabled) timer.Start();
    }
   };
   Closed += (s,e) => {
    SavePreferences();
    closing = true; CloseResizePreviewWindow(); SetHighRefreshRendering(false); timer.Stop(); StopMediaPolling(); SetNativeCacheWatching(false);
    if (online != null) online.NativeCacheArrived -= OnNativeCacheArrived;
    settingsPanel.DisposeWindow();
    hitTestBridge.Dispose(); lyrics.Dispose(); if (nativeLyrics != null) nativeLyrics.Dispose(); if (online != null) online.Dispose(); media.Dispose();
    if (hotkeyRegistered) UnregisterHotKey(handle, 1);
    if (lockHotkeyRegistered) UnregisterHotKey(handle, 2);
    if (tray != null) { tray.Visible = false; tray.ContextMenuStrip.Dispose(); tray.Dispose(); }
    if (customTrayIcon != null) { customTrayIcon.Dispose(); customTrayIcon = null; }
    try {
     if (Application.Current != null && (Application.Current.MainWindow == null || ReferenceEquals(Application.Current.MainWindow, this))) {
      Application.Current.Shutdown();
     }
    } catch { }
   };
  }
  Border MakeResizeHandle(ResizeEdge edge) {
   bool horizontal = edge == ResizeEdge.Left || edge == ResizeEdge.Right;
   var handle = new Border {
    Background = Brushes.Transparent,
    HorizontalAlignment = horizontal ? (edge == ResizeEdge.Left ? HorizontalAlignment.Left : HorizontalAlignment.Right) : HorizontalAlignment.Stretch,
    VerticalAlignment = horizontal ? VerticalAlignment.Stretch : (edge == ResizeEdge.Top ? VerticalAlignment.Top : VerticalAlignment.Bottom),
    Cursor = horizontal ? Cursors.SizeWE : Cursors.SizeNS,
    Focusable = false
   };
   if (horizontal) handle.Width = 8;
   else { handle.Height = 8; handle.Margin = new Thickness(8, 0, 8, 0); }
   handle.MouseLeftButtonDown += (s,e) => BeginResize(edge, e);
   handle.MouseMove += (s,e) => ContinueResize(e);
   handle.MouseLeftButtonUp += (s,e) => EndResize(e);
   handle.LostMouseCapture += (s,e) => FinishResize(false);
   return handle;
  }
  void BeginResize(ResizeEdge edge, MouseButtonEventArgs e) {
   if (overlayChrome.IsLocked || settingsPanel.IsOpen) return;
   WakeFromAutoFade();
   StartResizeSession(edge, PointToScreen(e.GetPosition(this)));
   ((UIElement)e.Source).CaptureMouse(); e.Handled = true;
  }
  sealed class HorizontalResizePreviewWindow : Window {
   readonly Border frame;
   readonly double originLeft;
   readonly double originTop;

   public HorizontalResizePreviewWindow(Rect workAreaDip) {
    originLeft = workAreaDip.Left;
    originTop = workAreaDip.Top;
    WindowStyle = WindowStyle.None;
    AllowsTransparency = true;
    Background = Brushes.Transparent;
    Topmost = true;
    ShowInTaskbar = false;
    ShowActivated = false;
    IsHitTestVisible = false;
    Focusable = false;
    ResizeMode = ResizeMode.NoResize;
    Left = workAreaDip.Left;
    Top = workAreaDip.Top;
    Width = Math.Max(1, workAreaDip.Width);
    Height = Math.Max(1, workAreaDip.Height);

    frame = new Border {
     Background = new SolidColorBrush(Color.FromArgb(158, 10, 11, 15)),
     BorderBrush = new SolidColorBrush(Color.FromArgb(115, 255, 255, 255)),
     BorderThickness = new Thickness(1),
     CornerRadius = new CornerRadius(10),
     IsHitTestVisible = false
    };
    var canvas = new Canvas { Background = Brushes.Transparent, IsHitTestVisible = false };
    canvas.Children.Add(frame);
    Content = canvas;
    SourceInitialized += (s, e) => {
     IntPtr h = new WindowInteropHelper(this).Handle;
     if (h != IntPtr.Zero) {
      int exStyle = GetWindowLong(h, GWL_EXSTYLE);
      SetWindowLong(h, GWL_EXSTYLE, (exStyle | WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT) & ~WS_EX_APPWINDOW);
     }
    };
   }

   const int GWL_EXSTYLE = -20;
   const int WS_EX_TRANSPARENT = 0x00000020;
   const int WS_EX_TOOLWINDOW = 0x00000080;
   const int WS_EX_APPWINDOW = 0x00040000;
   [System.Runtime.InteropServices.DllImport("user32.dll")]
   static extern int GetWindowLong(IntPtr hWnd, int nIndex);
   [System.Runtime.InteropServices.DllImport("user32.dll")]
   static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

   public void UpdateFrame(double screenLeftDip, double screenTopDip, double widthDip, double heightDip) {
    Canvas.SetLeft(frame, screenLeftDip - originLeft + 2);
    Canvas.SetTop(frame, screenTopDip - originTop);
    frame.Width = Math.Max(0, widthDip - 4);
    frame.Height = Math.Max(0, heightDip - 2);
   }
  }

  bool horizontalResizeGpuActive;
  Rect horizontalResizeWorkArea;
  double horizontalResizePendingLeft;
  double horizontalResizePendingWidth;
  HorizontalResizePreviewWindow resizePreviewWindow;

  Rect ResolveResizeWorkAreaDip() {
   IntPtr hwnd = new WindowInteropHelper(this).Handle;
   Forms.Screen screen = CurrentScreen(hwnd);
   if (screen != null) {
    Rect wa = ScreenWorkAreaDip(screen, hwnd);
    if (wa.Width > 0 && wa.Height > 0) return wa;
   }
   return SystemParameters.WorkArea;
  }

  void CloseResizePreviewWindow() {
   if (resizePreviewWindow != null) {
    try { resizePreviewWindow.Close(); } catch { }
    resizePreviewWindow = null;
   }
   overlayChrome.Frame.Opacity = 1.0;
  }

  internal void StartResizeSession(ResizeEdge edge, Point startScreen) {
   resizing = true; resizingEdge = edge;
   horizontalResizeGpuActive = false;
   CloseResizePreviewWindow();

   double fullW = ActualWidth > 0 ? ActualWidth : (double.IsNaN(Width) ? userMaxWidth : Width);
   double activeVisualW = IsPureAdaptiveWidthActive ? overlayChrome.ReadRenderedFrameWidth() : double.NaN;
   bool fromAdaptiveFrame = !double.IsNaN(activeVisualW) && activeVisualW > 0 && activeVisualW < fullW - 0.5;
   double visualStartWidth = fromAdaptiveFrame ? activeVisualW : fullW;
   double visualStartLeft = fromAdaptiveFrame ? (Left + (fullW - activeVisualW) / 2.0) : Left;

   resizeStartWidth = visualStartWidth;
   resizeStartLeft = visualStartLeft;
   resizeStartRight = visualStartLeft + visualStartWidth;
   resizeStartHeight = ActualHeight > 0 ? ActualHeight : MinHeight;
   resizeStartBottom = Top + resizeStartHeight;
   resizeStartFontSize = lyricSize;
   resizeStartVerticalHeight = displaySettings.VerticalHeight;
   resizeStartScreen = startScreen;
   overlayChrome.SetResizing(true);

   if (displaySettings.Orientation == LyricsOrientation.Horizontal &&
       (edge == ResizeEdge.Left || edge == ResizeEdge.Right)) {
    horizontalResizeWorkArea = ResolveResizeWorkAreaDip();
    horizontalResizePendingLeft = visualStartLeft;
    horizontalResizePendingWidth = visualStartWidth;
    horizontalResizeGpuActive = true;

    // Keep LyricsWindow completely stationary during drag (0 Left/Width mutations -> 0 flash, 0 re-measure).
    if (!smokeMode) {
     resizePreviewWindow = new HorizontalResizePreviewWindow(horizontalResizeWorkArea);
     resizePreviewWindow.UpdateFrame(visualStartLeft, Top, visualStartWidth, resizeStartHeight);
     resizePreviewWindow.Show();
     overlayChrome.Frame.Opacity = 0.0;
    } else {
     overlayChrome.SetManualResizeFrame(0, visualStartWidth);
    }
    return;
   }

   overlayChrome.SetAdaptiveFrameWidth(double.NaN, false, displaySettings.AnimationFps);
   ResetResizeHandleMargins();
  }
  internal void ApplyResizeDelta(double deltaX, double deltaY) {
   if (!resizing) return;
   if (displaySettings.Orientation == LyricsOrientation.Vertical) {
    if (resizingEdge == ResizeEdge.Top || resizingEdge == ResizeEdge.Bottom) {
     double updatedHeight = LyricsLayoutMetrics.ComputeVerticalModeHeightResize(resizeStartVerticalHeight, deltaY, resizingEdge == ResizeEdge.Top);
     displaySettings.VerticalHeight = updatedHeight;
     Height = updatedHeight;
     if (resizingEdge == ResizeEdge.Top) {
      Top = resizeStartBottom - updatedHeight;
     }
    } else {
     double updatedFontSize = LyricsLayoutMetrics.ComputeVerticalModeHorizontalFontResize(resizeStartFontSize, resizeStartWidth, deltaX, resizingEdge == ResizeEdge.Left);
     if (Math.Abs(updatedFontSize - lyricSize) > 0.01 || Math.Abs(displaySettings.FontSize - updatedFontSize) > 0.01) {
      displaySettings.FontSize = updatedFontSize;
      ApplyDisplaySettings();
      UpdateLayout();
     }
     if (resizingEdge == ResizeEdge.Left) {
      double currentWidth = ActualWidth > 0 ? ActualWidth : resizeStartWidth;
      Left = resizeStartRight - currentWidth;
     }
    }
    KeepWindowVisible();
    return;
   }

   if (resizingEdge == ResizeEdge.Left || resizingEdge == ResizeEdge.Right) {
    if (horizontalResizeGpuActive) {
     double minAllowed = Math.Min(LyricsLayoutMetrics.MinimumWidth, resizeStartWidth);
     double maxByScreen = resizingEdge == ResizeEdge.Left
      ? Math.Max(minAllowed, resizeStartRight - horizontalResizeWorkArea.Left)
      : Math.Max(minAllowed, horizontalResizeWorkArea.Right - resizeStartLeft);
     double maxAllowed = Math.Min(LyricsLayoutMetrics.MaximumWidth, maxByScreen);
     double rawWidth = resizingEdge == ResizeEdge.Left ? resizeStartWidth - deltaX : resizeStartWidth + deltaX;
     double visualWidth = Math.Max(minAllowed, Math.Min(maxAllowed, rawWidth));
     double visualLeft = resizingEdge == ResizeEdge.Left ? (resizeStartRight - visualWidth) : resizeStartLeft;
     horizontalResizePendingLeft = visualLeft;
     horizontalResizePendingWidth = visualWidth;
     if (resizePreviewWindow != null) {
      resizePreviewWindow.UpdateFrame(visualLeft, Top, visualWidth, resizeStartHeight);
     } else {
      overlayChrome.SetManualResizeFrame(0, visualWidth);
     }
     return;
    }
    double width = LyricsLayoutMetrics.ClampWidth(resizingEdge == ResizeEdge.Left ? resizeStartWidth - deltaX : resizeStartWidth + deltaX);
    if (resizingEdge == ResizeEdge.Left) Left = resizeStartLeft + (resizeStartWidth - width);
    userMaxWidth = width;
    Width = width;
   } else {
    double updatedFontSize = LyricsLayoutMetrics.ComputeVerticalResizeFontSize(resizeStartFontSize, resizeStartHeight, deltaY, resizingEdge == ResizeEdge.Top);
    if (Math.Abs(updatedFontSize - lyricSize) > 0.01 || Math.Abs(displaySettings.FontSize - updatedFontSize) > 0.01) {
     displaySettings.FontSize = updatedFontSize;
     ApplyDisplaySettings();
     UpdateLayout();
    }
    if (resizingEdge == ResizeEdge.Top) {
     double currentHeight = ActualHeight > 0 ? ActualHeight : resizeStartHeight;
     Top = resizeStartBottom - currentHeight;
    }
   }
   KeepWindowVisible();
  }
  void ContinueResize(MouseEventArgs e) {
   if (!resizing) return;
   Point currentScreen = PointToScreen(e.GetPosition(this));
   DpiScale dpi = VisualTreeHelper.GetDpi(this);
   double scaleX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1;
   double scaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1;
   ApplyResizeDelta((currentScreen.X - resizeStartScreen.X) / scaleX, (currentScreen.Y - resizeStartScreen.Y) / scaleY);
   e.Handled = true;
  }
  void EndResize(MouseButtonEventArgs e) {
   if (!resizing) return;
   FinishResize(true);
   e.Handled = true;
  }
  internal void FinishResize(bool releaseCapture) {
   if (!resizing) return;
   bool wasGpuHorizontal = horizontalResizeGpuActive;
   ResizeEdge finishedEdge = resizingEdge;
   double finalLeft = horizontalResizePendingLeft;
   double finalWidth = horizontalResizePendingWidth;
   double anchorRight = resizeStartRight;
   horizontalResizeGpuActive = false;
   resizing = false;
   overlayChrome.SetResizing(false);
   if (releaseCapture) Mouse.Capture(null);
   if (wasGpuHorizontal) {
    double committedWidth = LyricsLayoutMetrics.ClampWidth(finalWidth);
    double committedLeft = finishedEdge == ResizeEdge.Left ? (anchorRight - committedWidth) : finalLeft;
    overlayChrome.ClearManualResizeFrame();
    Left = committedLeft;
    userMaxWidth = committedWidth;
    Width = committedWidth;
    CloseResizePreviewWindow();
   }
   KeepWindowVisible(); SavePreferences(); UpdateHoverChrome();
   if (IsPureAdaptiveWidthActive) ApplyAdaptiveWidthStep(0);
  }
  internal bool ShouldStartVisible { get { return smokeMode || userEnabled; } }
  internal void InitializeStartupState() {
   if (startupInitialized) return;
   startupInitialized = true;
   if (!(smokeMode && media is TestMediaSource)) {
    LoadStartupPreferences(preferencesStore, !autoLaunchMode, false);
   } else {
    userEnabled = true;
   }
   ApplyDisplaySettings();
   KeepWindowVisible();
   if (ShouldStartVisible) {
    StartMediaPolling(false);
    Refresh();
    timer.Start();
   } else {
    timer.Stop();
    StopMediaPolling();
   }
  }
  void StartMediaPolling(bool resetSample) {
   if (nativeLyrics != null) nativeLyrics.SetActive(true);
   var lifecycle = media as IMediaSourceLifecycle;
   if (lifecycle == null) return;
   if (resetSample) lifecycle.ResetSample();
   lifecycle.StartPolling();
  }
  void StopMediaPolling() {
   SetNativeCacheWatching(false);
   if (nativeLyrics != null) nativeLyrics.SetActive(false);
   var lifecycle = media as IMediaSourceLifecycle;
   if (lifecycle != null) lifecycle.StopPolling();
  }
  internal void SetNativeCacheWatching(bool active) {
   if (online == null) return;
   if (nativeCacheWatching == active) return;
   nativeCacheWatching = active;
   if (active) online.StartNativeCacheWatching();
   else online.StopNativeCacheWatching();
  }
  void OnNativeCacheArrived(TrackSnapshot track, LyricDocument doc) {
   if (closing || track == null || doc == null) return;
   Dispatcher.BeginInvoke(new Action(() => {
    if (closing || selectedKey != track.Key) return;
    var state = lyrics.Read();
    bool hasLocalOverride = state.Document != null && !string.IsNullOrEmpty(state.Document.Source) && state.Document.Source.StartsWith("本地", StringComparison.Ordinal);
    if (hasLocalOverride) return;
    if (nativeLyrics != null) nativeLyrics.InvalidateEnrichedCache(track.Key);
    lyrics.ReplaceDocument(track.Key, doc);
    Refresh();
   }));
  }
  void SendSmtcCommand(string command) {
   var winMedia = media as WindowsMediaSource;
   if (winMedia != null) winMedia.SendMediaCommand(command);
  }
  internal bool IsAutoFadedOut { get { return autoFadedOut; } }
  internal void WakeFromAutoFade() {
   pausedIdleSinceUtc = null;
   if (!autoFadedOut) return;
   autoFadedOut = false;
   if (smokeMode) {
    BeginAnimation(UIElement.OpacityProperty, null);
    Opacity = 1.0;
    return;
   }
   var fadeIn = new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(180)) {
    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
   };
   BeginAnimation(UIElement.OpacityProperty, fadeIn, HandoffBehavior.SnapshotAndReplace);
  }
  internal void UpdateAutoFadeState(DateTime utcNow, bool isPaused, bool pointerInside) {
   bool shouldStayVisible = !displaySettings.AutoFadeOnPauseEnabled ||
    !isPaused ||
    pointerInside ||
    settingsPanel.IsOpen ||
    dragging ||
    resizing ||
    HasOverlayKeyboardFocus() ||
    !IsVisible;
   if (shouldStayVisible) {
    WakeFromAutoFade();
    return;
   }
   if (pausedIdleSinceUtc == null) {
    pausedIdleSinceUtc = utcNow;
    return;
   }
   if (!autoFadedOut && (utcNow - pausedIdleSinceUtc.Value).TotalSeconds >= AutoFadeDelaySeconds) {
    autoFadedOut = true;
    if (smokeMode) {
     BeginAnimation(UIElement.OpacityProperty, null);
     Opacity = 0.0;
     return;
    }
    var fadeOut = new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(350)) {
     EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
    };
    BeginAnimation(UIElement.OpacityProperty, fadeOut, HandoffBehavior.SnapshotAndReplace);
   }
  }
  bool currentHasDuetAgents;
  internal bool IsPureAdaptiveWidthActive {
   get {
    return displaySettings.Orientation == LyricsOrientation.Horizontal &&
     displaySettings.AdaptiveWidthEnabled &&
     displaySettings.BackgroundOpacity <= 0.001 &&
     !(displaySettings.DuetAlignmentEnabled && currentHasDuetAgents);
   }
  }
  void ResetResizeHandleMargins() {
   leftResizeHandle.Margin = new Thickness(0);
   rightResizeHandle.Margin = new Thickness(0);
   topResizeHandle.Margin = new Thickness(8, 0, 8, 0);
   bottomResizeHandle.Margin = new Thickness(8, 0, 8, 0);
  }
  internal void ResetLineSwitchAnimation() {
   current.BeginAnimation(UIElement.OpacityProperty, null);
   current.Opacity = 1.0;
   currentLineSlideTransform.BeginAnimation(TranslateTransform.XProperty, null);
   currentLineSlideTransform.BeginAnimation(TranslateTransform.YProperty, null);
   currentLineSlideTransform.X = 0;
   currentLineSlideTransform.Y = 0;
  }
  internal void TriggerLineSwitchAnimation() {
   if (smokeMode || !SystemParameters.ClientAreaAnimation || !IsVisible) {
    ResetLineSwitchAnimation();
    return;
   }
   int fps = displaySettings.AnimationFps <= 60 ? 60 : 120;
   var opAnim = new DoubleAnimation(0.38, 1.0, TimeSpan.FromMilliseconds(180)) {
    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
   };
   Timeline.SetDesiredFrameRate(opAnim, fps);
   current.BeginAnimation(UIElement.OpacityProperty, opAnim, HandoffBehavior.SnapshotAndReplace);
   bool vertical = displaySettings.Orientation == LyricsOrientation.Vertical;
   if (vertical) {
    currentLineSlideTransform.BeginAnimation(TranslateTransform.YProperty, null);
    currentLineSlideTransform.Y = 0;
    var slideX = new DoubleAnimation(-6.0, 0.0, TimeSpan.FromMilliseconds(200)) {
     EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
    };
    Timeline.SetDesiredFrameRate(slideX, fps);
    currentLineSlideTransform.BeginAnimation(TranslateTransform.XProperty, slideX, HandoffBehavior.SnapshotAndReplace);
   } else {
    currentLineSlideTransform.BeginAnimation(TranslateTransform.XProperty, null);
    currentLineSlideTransform.X = 0;
    var slideY = new DoubleAnimation(6.0, 0.0, TimeSpan.FromMilliseconds(200)) {
     EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
    };
    Timeline.SetDesiredFrameRate(slideY, fps);
    currentLineSlideTransform.BeginAnimation(TranslateTransform.YProperty, slideY, HandoffBehavior.SnapshotAndReplace);
   }
  }
  internal void ApplyAdaptiveWidthStep(double dtSeconds) {
   if (displaySettings.Orientation != LyricsOrientation.Horizontal || resizing || dragging) return;
   if (!IsPureAdaptiveWidthActive) {
    overlayChrome.SetAdaptiveFrameWidth(double.NaN, false, displaySettings.AnimationFps);
    ResetResizeHandleMargins();
    return;
   }
   double desired = current.DesiredContentWidth;
   if (next.Visibility == Visibility.Visible) desired = Math.Max(desired, next.DesiredContentWidth);
   if (third.Visibility == Visibility.Visible) desired = Math.Max(desired, third.DesiredContentWidth);
   double windowW = ActualWidth > 0 ? ActualWidth : (double.IsNaN(Width) ? LyricsLayoutMetrics.ClampWidth(userMaxWidth) : Width);
   double maxVisualW = Math.Min(windowW, LyricsLayoutMetrics.ClampWidth(userMaxWidth));
   double targetWidth = Math.Min(maxVisualW, LyricsLayoutMetrics.ComputeAdaptiveWidth(desired, userMaxWidth, LyricsLayoutMetrics.HorizontalPadding));
   overlayChrome.SetAdaptiveFrameWidth(targetWidth, !smokeMode, displaySettings.AnimationFps);
   double inset = Math.Max(0, (windowW - targetWidth) / 2.0);
   leftResizeHandle.Margin = new Thickness(inset, 0, 0, 0);
   rightResizeHandle.Margin = new Thickness(0, 0, inset, 0);
   topResizeHandle.Margin = new Thickness(inset + 8, 0, inset + 8, 0);
   bottomResizeHandle.Margin = new Thickness(inset + 8, 0, inset + 8, 0);
  }
  internal void SetEnabled(bool enabled) {
   userEnabled = enabled;
   if (enabled) {
    selectedKey = "";
    selectedDuration = 0;
    lyrics.Clear();
    StartMediaPolling(true);
    RestoreWindow();
    timer.Start();
   } else {
    HideWindow();
    timer.Stop();
    selectedKey = "";
    selectedDuration = 0;
    lyrics.Clear();
    StopMediaPolling();
   }
   SavePreferences();
  }
  internal void SetLockedFromHost(bool value) { SetLocked(value); }
  internal void OpenSettingsFromHost() {
   if (!userEnabled) SetEnabled(true);
   if (overlayChrome.IsLocked) SetLocked(false);
   OpenSettings();
  }
  internal HostStateSnapshot ReadHostState() {
   var lifecycle = media as IMediaSourceLifecycle;
   var sample = media.Read();
   return new HostStateSnapshot {
    Enabled = userEnabled,
    Locked = overlayChrome.IsLocked,
    Visible = IsVisible,
    Polling = lifecycle != null ? lifecycle.IsPolling : timer.IsEnabled,
    ClientAvailable = sample != null && sample.Status == "Connected"
   };
  }
  internal void ShutdownForClientExit() { ShutdownPreservingEnabled(); }
  internal void ShutdownPreservingEnabled() {
   if (closing) return;
   timer.Stop();
   selectedKey = "";
   selectedDuration = 0;
   lyrics.Clear();
   StopMediaPolling();
   SavePreferences();
   Close();
  }
  void OpenSettings() {
   if (overlayChrome.IsLocked) return;
   WakeFromAutoFade();
   FinishResize(true);
   overlayChrome.SetSettingsOpen(true);
   settingsPanel.ShowSettings(this);
   hitTestBridge.SetClickThrough(false);
   UpdateLayout();
   overlayChrome.RepositionToolbar();
   settingsPanel.FocusFirstControl();
  }
  void CloseSettings() {
   settingsPanel.HideSettings();
   overlayChrome.SetSettingsOpen(false);
   hitTestBridge.SetClickThrough(overlayChrome.IsLocked);
   if (!(smokeMode && media is TestMediaSource)) UpdateHoverChrome();
  }
  void CloseSettingsOrHide() { if (settingsPanel.IsOpen) CloseSettings(); else SetEnabled(false); }
  void SetLocked(bool value) {
   if (value) { FinishResize(true); CloseSettings(); }
   overlayChrome.SetLocked(value);
   hitTestBridge.SetClickThrough(value);
   leftResizeHandle.IsHitTestVisible = !value; rightResizeHandle.IsHitTestVisible = !value;
   topResizeHandle.IsHitTestVisible = !value; bottomResizeHandle.IsHitTestVisible = !value;
   UpdateTrayLockMenuItem();
   SavePreferences();
  }
  void UpdateTrayLockMenuItem() {
   if (trayLockItem != null) trayLockItem.Text = overlayChrome.IsLocked ? "解锁歌词（Ctrl+Alt+Shift+L）" : "锁定歌词（Ctrl+Alt+Shift+L）";
  }
  internal void UpdateHotkeyNotice() {
   if (!hotkeyRegistered && !lockHotkeyRegistered) hotkeyNotice = "快捷键 Ctrl+Alt+L 和 Ctrl+Alt+Shift+L 已被占用，请通过系统托盘菜单恢复或解锁";
   else if (!hotkeyRegistered) hotkeyNotice = "快捷键 Ctrl+Alt+L 已被占用，请通过系统托盘菜单或再次启动恢复";
   else if (!lockHotkeyRegistered) hotkeyNotice = "快捷键 Ctrl+Alt+Shift+L 已被占用，锁定时请通过系统托盘菜单解锁";
   else hotkeyNotice = string.Empty;
  }
  internal bool ShouldShowChrome(bool pointerInside, bool keyboardFocused) {
   if (dragging || resizing) return false;
   if (settingsPanel.IsOpen) return !overlayChrome.IsLocked;
   if (overlayChrome.IsLocked) return pointerInside;
   return pointerInside || keyboardFocused;
  }
  bool HasOverlayKeyboardFocus() {
   return IsKeyboardFocusWithin || overlayChrome.HoverToolbarSurface.IsKeyboardFocusWithin;
  }
  void UpdateHoverChrome() {
   if (LyricsOverlayHover.IsWindowCloaked(this)) {
    overlayChrome.SetHovered(false);
    return;
   }
   double activeW = IsPureAdaptiveWidthActive ? overlayChrome.ReadRenderedFrameWidth() : double.NaN;
   bool pointerInside = LyricsOverlayHover.IsPointerInside(this, overlayChrome.HoverToolbarSurface, activeW);
   if (pointerInside) WakeFromAutoFade();
   overlayChrome.SetHovered(ShouldShowChrome(pointerInside, HasOverlayKeyboardFocus()));
  }
  internal void ApplyTrackLayoutMode(bool threeTrack) {
   ApplyTrackLayoutMode(true, threeTrack);
  }
  internal void ApplyTrackLayoutMode(bool showSecondary, bool showTertiary) {
   secondaryTrackVisible = showSecondary;
   threeTrackActive = showTertiary;
   next.Visibility = showSecondary ? Visibility.Visible : Visibility.Collapsed;
   third.Visibility = showTertiary ? Visibility.Visible : Visibility.Collapsed;
   bool vertical = displaySettings.Orientation == LyricsOrientation.Vertical;
   if (!vertical) {
    MaxHeight = showTertiary ? LyricsLayoutMetrics.MaximumThreeTrackHeight : LyricsLayoutMetrics.MaximumHeight;
   }
   double secondarySize = showTertiary ? LyricsLayoutMetrics.SecondaryThreeTrackFontSize(lyricSize) : LyricsLayoutMetrics.NextLineFontSize(lyricSize);
   double gap = showTertiary ? LyricsLayoutMetrics.CompactTrackGap : LyricsLayoutMetrics.TrackGap;
   next.RequestedFontSize = secondarySize;
   third.RequestedFontSize = secondarySize;
   if (vertical) {
    next.Margin = showSecondary ? new Thickness(0, 0, LyricsLayoutMetrics.VerticalColumnGap, 0) : new Thickness(0);
    third.Margin = showTertiary ? new Thickness(0, 0, LyricsLayoutMetrics.VerticalColumnGap, 0) : new Thickness(0);
   } else {
    next.Margin = showSecondary ? new Thickness(0, gap, 0, 0) : new Thickness(0);
    third.Margin = showTertiary ? new Thickness(0, gap, 0, 0) : new Thickness(0);
   }
  }
  void ApplyOrientationLayout() {
   bool vertical = displaySettings.Orientation == LyricsOrientation.Vertical;
   current.Orientation = displaySettings.Orientation;
   next.Orientation = displaySettings.Orientation;
   third.Orientation = displaySettings.Orientation;
   overlayChrome.SetOrientation(displaySettings.Orientation);

   bool orientationChanged = !appliedOrientation.HasValue || appliedOrientation.Value != displaySettings.Orientation;
   appliedOrientation = displaySettings.Orientation;
   if (orientationChanged) {
    tracks.RowDefinitions.Clear();
    tracks.ColumnDefinitions.Clear();
    if (vertical) {
     tracks.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
     tracks.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
     tracks.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
     Grid.SetRow(third, 0); Grid.SetColumn(third, 0);
     Grid.SetRow(next, 0); Grid.SetColumn(next, 1);
     Grid.SetRow(current, 0); Grid.SetColumn(current, 2);
     tracks.Margin = new Thickness(LyricsLayoutMetrics.VerticalPadding);
     tracks.HorizontalAlignment = HorizontalAlignment.Center;
     tracks.VerticalAlignment = VerticalAlignment.Stretch;
     SizeToContent = SizeToContent.Width;
     MinWidth = 48;
     MaxWidth = 420;
     Width = double.NaN;
     MinHeight = LyricsLayoutMetrics.MinimumVerticalHeight;
     MaxHeight = LyricsLayoutMetrics.MaximumVerticalHeight;
    } else {
     tracks.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
     tracks.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
     tracks.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
     Grid.SetRow(current, 0); Grid.SetColumn(current, 0);
     Grid.SetRow(next, 1); Grid.SetColumn(next, 0);
     Grid.SetRow(third, 2); Grid.SetColumn(third, 0);
     tracks.Margin = new Thickness(LyricsLayoutMetrics.HorizontalPadding, 0, LyricsLayoutMetrics.HorizontalPadding, 4);
     tracks.HorizontalAlignment = HorizontalAlignment.Stretch;
     tracks.VerticalAlignment = VerticalAlignment.Top;
     SizeToContent = SizeToContent.Height;
     MinHeight = LyricsLayoutMetrics.MinimumHeight;
     Height = double.NaN;
     MaxWidth = LyricsLayoutMetrics.MaximumWidth;
    }
   }

   if (vertical) {
    Height = LyricsLayoutMetrics.ClampVerticalHeight(displaySettings.VerticalHeight);
    overlayChrome.SetAdaptiveFrameWidth(double.NaN, false, displaySettings.AnimationFps);
    ResetResizeHandleMargins();
   } else {
    MaxHeight = threeTrackActive ? LyricsLayoutMetrics.MaximumThreeTrackHeight : LyricsLayoutMetrics.MaximumHeight;
    MinWidth = LyricsLayoutMetrics.MinimumWidth;
    if (double.IsNaN(Width)) {
     userMaxWidth = LyricsLayoutMetrics.ClampWidth(userMaxWidth);
     Width = userMaxWidth;
    } else {
     userMaxWidth = LyricsLayoutMetrics.ClampWidth(Width);
     Width = userMaxWidth;
    }
    if (!IsPureAdaptiveWidthActive) {
     overlayChrome.SetAdaptiveFrameWidth(double.NaN, false, displaySettings.AnimationFps);
     ResetResizeHandleMargins();
    }
   }
  }
  static Color ReadColorOrDefault(string hex, Color fallback) {
   try {
    object converted = ColorConverter.ConvertFromString(hex);
    if (converted is Color) return (Color)converted;
   } catch (Exception) { }
   return fallback;
  }
  void ApplyDisplaySettings() {
   displaySettings.Normalize(); lyricSize = LyricsLayoutMetrics.ClampFontSize(displaySettings.FontSize);
   current.RequestedFontSize = lyricSize;
   current.AnimateLongLines = displaySettings.AnimateLongLines;
   next.AnimateLongLines = displaySettings.AnimateLongLines;
   third.AnimateLongLines = displaySettings.AnimateLongLines;
   ApplyOrientationLayout();
   ApplyTrackLayoutMode(secondaryTrackVisible, threeTrackActive);
   Brush foreground;
   try { foreground = Brush(displaySettings.ForegroundHex); } catch (Exception) { foreground = Ink; }
   Brush stroke;
   try { stroke = Brush(displaySettings.StrokeHex); } catch (Exception) { stroke = Brush("#140B24"); }
   Color highlightStart = ReadColorOrDefault(displaySettings.HighlightStartHex, Color.FromRgb(0xFF, 0x2A, 0x85));
   Color highlightEnd = ReadColorOrDefault(displaySettings.HighlightEndHex, Color.FromRgb(0x00, 0xF0, 0xFF));
   FontFamily family;
   try { family = new FontFamily(displaySettings.FontFamilyName); } catch (Exception) { family = new FontFamily("Segoe UI"); }
   FontWeight weight = FontWeights.Normal;
   if (displaySettings.FontWeightName == "细体") weight = FontWeights.Light;
   else if (displaySettings.FontWeightName == "粗体" || displaySettings.FontWeightName == "半粗") weight = FontWeights.Bold;
   var secondaryBrush = new SolidColorBrush(Color.FromArgb(195, foreground is SolidColorBrush ? ((SolidColorBrush)foreground).Color.R : (byte)244, foreground is SolidColorBrush ? ((SolidColorBrush)foreground).Color.G : (byte)248, foreground is SolidColorBrush ? ((SolidColorBrush)foreground).Color.B : (byte)255));
   current.HighlightStartColor = highlightStart;
   current.HighlightEndColor = highlightEnd;
   current.WordFloatEnabled = displaySettings.WordFloatEnabled;
   current.WordGlowEnabled = displaySettings.WordGlowEnabled;
   next.WordFloatEnabled = false; next.WordGlowEnabled = false;
   third.WordFloatEnabled = false; third.WordGlowEnabled = false;
   current.ForegroundBrush = foreground; next.ForegroundBrush = secondaryBrush; third.ForegroundBrush = secondaryBrush;
   current.StrokeBrush = stroke; next.StrokeBrush = stroke; third.StrokeBrush = stroke;
   current.StrokeEnabled = displaySettings.StrokeEnabled; next.StrokeEnabled = displaySettings.StrokeEnabled; third.StrokeEnabled = displaySettings.StrokeEnabled;
   current.ShadowEnabled = displaySettings.ShadowEnabled; next.ShadowEnabled = displaySettings.ShadowEnabled; third.ShadowEnabled = displaySettings.ShadowEnabled;
   current.LyricsFontFamily = family; next.LyricsFontFamily = family; third.LyricsFontFamily = family;
   current.LyricsFontWeight = weight; next.LyricsFontWeight = weight; third.LyricsFontWeight = weight;
   overlayChrome.SetBackdropOpacity(displaySettings.BackgroundOpacity);
   if (!displaySettings.AutoFadeOnPauseEnabled) WakeFromAutoFade();
   UpdateTimerInterval(lastTrackIsPlaying, current.NeedsHighRefreshRender);
  }
  void KeepWindowVisible() {
   double effectiveW = ActualWidth > 0 ? ActualWidth : Width;
   double effectiveH = ActualHeight > 0 ? ActualHeight : Height;
   if (double.IsNaN(Left) || double.IsNaN(Top) || double.IsNaN(effectiveW) || effectiveW <= 0 || double.IsNaN(effectiveH) || effectiveH <= 0) return;
   IntPtr hwnd = new WindowInteropHelper(this).Handle;
   if (hwnd == IntPtr.Zero) return;
   Forms.Screen screen = FindScreen(preferredScreenDeviceName);
   preferredScreenDeviceName = "";
   if (screen == null) screen = CurrentScreen(hwnd);
   Rect workArea = ScreenWorkAreaDip(screen, hwnd);
   Rect visible = LyricsWindowGeometry.KeepVisible(new Rect(Left, Top, effectiveW, effectiveH), workArea, 0);
   Left = visible.Left; Top = visible.Top;
   current.AlignInkToTop = displaySettings.Orientation == LyricsOrientation.Horizontal && visible.Top <= workArea.Top + 0.5;
  }
  static Forms.Screen FindScreen(string deviceName) {
   if (string.IsNullOrWhiteSpace(deviceName)) return null;
   foreach (Forms.Screen screen in Forms.Screen.AllScreens) {
    if (string.Equals(screen.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase)) return screen;
   }
   return null;
  }
  Forms.Screen CurrentScreen(IntPtr hwnd) {
   try {
    if (hwnd != IntPtr.Zero) return Forms.Screen.FromHandle(hwnd);
    if (!double.IsNaN(Left) && !double.IsNaN(Top) && !double.IsNaN(Width)) {
     double scaleX, scaleY;
     if (!TryGetDpiScale(hwnd, out scaleX, out scaleY)) { scaleX = 1.0; scaleY = 1.0; }
     var point = new System.Drawing.Point(
      (int)Math.Round((Left + Width / 2) * scaleX),
      (int)Math.Round((Top + Math.Max(1, ActualHeight) / 2) * scaleY));
     return Forms.Screen.FromPoint(point);
    }
   } catch { }
   return Forms.Screen.PrimaryScreen;
  }
  Rect ScreenWorkAreaDip(Forms.Screen screen, IntPtr hwnd) {
   System.Drawing.Rectangle area = screen.WorkingArea;
   double scaleX, scaleY;
   if (!TryGetDpiScale(hwnd, out scaleX, out scaleY)) { scaleX = 1.0; scaleY = 1.0; }
   return new Rect(area.Left / scaleX, area.Top / scaleY, area.Width / scaleX, area.Height / scaleY);
  }
  bool TryGetDpiScale(IntPtr hwnd, out double scaleX, out double scaleY) {
   PresentationSource source = null;
   try { if (hwnd != IntPtr.Zero) source = HwndSource.FromHwnd(hwnd); } catch { }
   if (source == null) source = PresentationSource.FromVisual(this);
   if (source != null && source.CompositionTarget != null) {
    Matrix toDevice = source.CompositionTarget.TransformToDevice;
    if (toDevice.M11 > 0 && toDevice.M22 > 0) {
     scaleX = toDevice.M11; scaleY = toDevice.M22;
     return true;
    }
   }
   scaleX = 1.0; scaleY = 1.0;
   return false;
  }
  internal void LoadStartupPreferences(LyricsPreferencesStore store, bool forceEnable = true, bool applyVisibility = true) {
   var result = store.Load();
   configurationNotice = result.Status == LyricsPreferencesLoadStatus.Loaded || result.Status == LyricsPreferencesLoadStatus.DefaultsUsed ? string.Empty : "设置未加载：" + result.Error;
   var preferences = result.Preferences;
   if (forceEnable) preferences.Enabled = true;
   userEnabled = preferences.Enabled;
   applyingPreferences = true;
   try { ApplyPreferencesFromPersistence(preferences, applyVisibility); }
   finally { applyingPreferences = false; }
  }
  void SavePreferences() {
   if (smokeMode || applyingPreferences) return;
   var result = preferencesStore.Save(ReadPreferencesForPersistence());
   configurationNotice = result.Succeeded ? string.Empty : "设置未保存：" + result.Error;
  }
  string CurrentScreenDeviceName() {
   try { return CurrentScreen(new WindowInteropHelper(this).Handle).DeviceName; }
   catch { return string.Empty; }
  }
  internal LyricsWindowPreferences ReadPreferencesForPersistence() {
   double persistedWidth = displaySettings.Orientation == LyricsOrientation.Horizontal && !double.IsNaN(Width)
    ? LyricsLayoutMetrics.ClampWidth(Width)
    : LyricsLayoutMetrics.ClampWidth(userMaxWidth);
   return new LyricsWindowPreferences {
    Enabled = userEnabled, Locked = overlayChrome.IsLocked, Width = persistedWidth, Left = Left, Top = Top,
    SettingsWindowLeft = settingsPanel.SettingsWindowLeft, SettingsWindowTop = settingsPanel.SettingsWindowTop,
    ScreenDeviceName = CurrentScreenDeviceName(), Display = displaySettings.Clone(), TimingOffsets = timing.ReadOffsets(),
    AutoTimingOffsets = timing.ReadAutoOffsets(),
    PreferredLrclibIds = (online != null && online.LrclibProvider != null) ? online.LrclibProvider.ReadPreferredIds() : new System.Collections.Generic.Dictionary<string,int>(),
    PreferredSources = online != null ? online.ReadPreferredSources() : new System.Collections.Generic.Dictionary<string,string>()
   };
  }
  internal void ApplyPreferencesFromPersistence(LyricsWindowPreferences preferences, bool applyVisibility = true) {
   if (preferences == null) return;
   var copy = preferences.Clone(); copy.Normalize();
   preferredScreenDeviceName = copy.ScreenDeviceName ?? "";
   userEnabled = copy.Enabled;
   timing.LoadOffsets(copy.TimingOffsets);
   timing.LoadAutoOffsets(copy.AutoTimingOffsets);
   if (online != null) {
    if (online.LrclibProvider != null) online.LrclibProvider.LoadPreferredIds(copy.PreferredLrclibIds);
    online.LoadPreferredSources(copy.PreferredSources);
   }
   userMaxWidth = LyricsLayoutMetrics.ClampWidth(copy.Width);
   Width = userMaxWidth;
   settingsPanel.SetWindowPosition(copy.SettingsWindowLeft, copy.SettingsWindowTop);
   bool hasLeft = !double.IsNaN(copy.Left);
   bool hasTop = !double.IsNaN(copy.Top);
   if (hasLeft || hasTop) {
    WindowStartupLocation = WindowStartupLocation.Manual;
    if (hasLeft) Left = copy.Left;
    if (hasTop) Top = copy.Top;
   } else {
    WindowStartupLocation = WindowStartupLocation.CenterScreen;
   }
   CopyDisplaySettings(copy.Display, displaySettings);
   ApplyDisplaySettings(); SetLocked(copy.Locked); KeepWindowVisible();
   if (applyVisibility) {
    if (copy.Enabled) RestoreWindow(); else HideWindow();
   }
  }
  static void CopyDisplaySettings(LyricsDisplaySettings source, LyricsDisplaySettings target) {
   target.FontSize = source.FontSize;
   target.ColorPresetName = source.ColorPresetName;
   target.HighlightStartHex = source.HighlightStartHex;
   target.HighlightEndHex = source.HighlightEndHex;
   target.ForegroundHex = source.ForegroundHex;
   target.FontFamilyName = source.FontFamilyName;
   target.FontWeightName = source.FontWeightName;
   target.StrokeHex = source.StrokeHex;
   target.BackgroundOpacity = source.BackgroundOpacity;
   target.StrokeEnabled = source.StrokeEnabled;
   target.ShadowEnabled = source.ShadowEnabled;
   target.AnimateLongLines = source.AnimateLongLines;
   target.WordFloatEnabled = source.WordFloatEnabled;
   target.WordGlowEnabled = source.WordGlowEnabled;
   target.AnimationFps = source.AnimationFps;
   target.ShowTranslation = source.ShowTranslation;
   target.ShowRomanization = source.ShowRomanization;
   target.LineCountMode = source.LineCountMode;
   target.Orientation = source.Orientation;
   target.AdaptiveWidthEnabled = source.AdaptiveWidthEnabled;
   target.AutoFadeOnPauseEnabled = source.AutoFadeOnPauseEnabled;
   target.DuetAlignmentEnabled = source.DuetAlignmentEnabled;
   target.BackgroundVocalsEnabled = source.BackgroundVocalsEnabled;
   target.VerticalHeight = source.VerticalHeight;
   target.CustomColors = LyricsDisplaySettings.NormalizeCustomColors(source.CustomColors);
  }
  void Bind(Key key, ModifierKeys mods, Action action) {
   var command = new RoutedCommand(); CommandBindings.Add(new CommandBinding(command, (s,e) => action()));
   InputBindings.Add(new KeyBinding(command, new KeyGesture(key, mods)));
  }
  IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wparam, IntPtr lparam, ref bool handled) {
   if (msg == 0x0312 && wparam.ToInt32() == 1) { WakeFromAutoFade(); SetEnabled(true); handled = true; }
   else if (msg == 0x0312 && wparam.ToInt32() == 2) { WakeFromAutoFade(); SetLocked(!overlayChrome.IsLocked); handled = true; }
   return IntPtr.Zero;
  }
  public void RestoreWindow() { WakeFromAutoFade(); Refresh(); Show(); WindowState = WindowState.Normal; KeepWindowVisible(); if (ShowActivated) Activate(); }
  void HideWindow() { FinishResize(true); CloseSettings(); SetHighRefreshRendering(false); SetNativeCacheWatching(false); Hide(); }
  void ResizeLyrics(double delta) { lyricSize = LyricsLayoutMetrics.ClampFontSize(lyricSize + delta); displaySettings.FontSize = lyricSize; ApplyDisplaySettings(); SavePreferences(); }
 }
}
