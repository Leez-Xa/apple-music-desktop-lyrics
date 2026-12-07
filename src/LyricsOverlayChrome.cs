using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace AMLyrics {
 public sealed class LyricsOverlayChrome : Grid {
  static readonly Color CapsuleCharcoalColor = Color.FromArgb(0xE6, 0x1F, 0x20, 0x25);
  static readonly Color CloudCardForegroundColor = Color.FromRgb(0xEB, 0xF0, 0xF8);
  static readonly Color MetricBlueFocusColor = Color.FromRgb(0x41, 0x5E, 0xEE);

  const string PreviousIconData = "M 2.5,3 H 4.2 V 13 H 2.5 Z M 13.5,3.2 L 5.6,8 L 13.5,12.8 Z";
  const string PlayIconData = "M 4.5,2.8 L 13.3,8 L 4.5,13.2 Z";
  const string PauseIconData = "M 3.6,2.8 H 6.3 V 13.2 H 3.6 Z M 9.7,2.8 H 12.4 V 13.2 H 9.7 Z";
  const string NextIconData = "M 2.5,3.2 L 10.4,8 L 2.5,12.8 Z M 11.8,3 H 13.5 V 13 H 11.8 Z";
  const string SettingsIconData = "M19.14,12.94 C19.18,12.64 19.2,12.33 19.2,12 C19.2,11.68 19.18,11.36 19.13,11.06 L21.16,9.48 C21.34,9.34 21.39,9.07 21.28,8.87 L19.36,5.55 C19.24,5.33 18.99,5.26 18.77,5.33 L16.38,6.29 C15.88,5.91 15.35,5.59 14.76,5.35 L14.4,2.81 C14.36,2.57 14.16,2.4 13.92,2.4 H10.08 C9.84,2.4 9.65,2.57 9.61,2.81 L9.25,5.35 C8.66,5.59 8.12,5.92 7.63,6.29 L5.24,5.33 C5.02,5.25 4.77,5.33 4.65,5.55 L2.74,8.87 C2.62,9.08 2.66,9.34 2.86,9.48 L4.89,11.06 C4.84,11.36 4.8,11.69 4.8,12 C4.8,12.31 4.82,12.64 4.87,12.94 L2.84,14.52 C2.66,14.66 2.61,14.93 2.72,15.13 L4.64,18.45 C4.76,18.67 5.01,18.74 5.23,18.67 L7.62,17.71 C8.12,18.09 8.65,18.41 9.24,18.65 L9.6,21.19 C9.65,21.43 9.84,21.6 10.08,21.6 H13.92 C14.16,21.6 14.36,21.43 14.39,21.19 L14.75,18.65 C15.34,18.41 15.88,18.09 16.37,17.71 L18.76,18.67 C18.98,18.75 19.23,18.67 19.35,18.45 L21.27,15.13 C21.39,14.91 21.34,14.66 21.15,14.52 L19.14,12.94 Z M12,15.6 C10.02,15.6 8.4,13.98 8.4,12 C8.4,10.02 10.02,8.4 12,8.4 C13.98,8.4 15.6,10.02 15.6,12 C15.6,13.98 13.98,15.6 12,15.6 Z";
  const string LockIconData = "M18,8 H17 V6 C17,3.24 14.76,1 12,1 C9.24,1 7,3.24 7,6 V8 H6 C4.9,8 4,8.9 4,10 V20 C4,21.1 4.9,22 6,22 H18 C19.1,22 20,21.1 20,20 V10 C20,8.9 19.1,8 18,8 Z M12,17 C10.9,17 10,16.1 10,15 C10,13.9 10.9,13 12,13 C13.1,13 14,13.9 14,15 C14,16.1 13.1,17 12,17 Z M15.1,8 H8.9 V6 C8.9,4.29 10.29,2.9 12,2.9 C13.71,2.9 15.1,4.29 15.1,6 V8 Z";
  const string UnlockIconData = "M18,8 H17 V6 C17,3.24 14.76,1 12,1 C9.24,1 7,3.24 7,6 H8.9 C8.9,4.29 10.29,2.9 12,2.9 C13.71,2.9 15.1,4.29 15.1,6 V8 H6 C4.9,8 4,8.9 4,10 V20 C4,21.1 4.9,22 6,22 H18 C19.1,22 20,21.1 20,20 V10 C20,8.9 19.1,8 18,8 Z M12,17 C10.9,17 10,16.1 10,15 C10,13.9 10.9,13 12,13 C13.1,13 14,13.9 14,15 C14,16.1 13.1,17 12,17 Z";
  const string CloseIconData = "M18.3,5.71 C17.91,5.32 17.28,5.32 16.89,5.71 L12,10.59 L7.11,5.7 C6.72,5.31 6.09,5.31 5.7,5.7 C5.31,6.09 5.31,6.72 5.7,7.11 L10.59,12 L5.7,16.89 C5.31,17.28 5.31,17.91 5.7,18.3 C6.09,18.69 6.72,18.69 7.11,18.3 L12,13.41 L16.89,18.3 C17.28,18.69 17.91,18.69 18.3,18.3 C18.69,17.91 18.69,17.28 18.3,16.89 L13.41,12 L18.3,7.11 C18.68,6.73 18.68,6.09 18.3,5.71 Z";

  readonly Border frame;
  readonly Popup toolbarPopup;
  readonly Grid toolbarSurface;
  readonly Border toolbarCapsule;
  readonly Border unlockCapsule;
  readonly StackPanel buttonPanel;
  readonly Button previousButton;
  readonly Button playPauseButton;
  readonly Path playPauseIconPath;
  readonly Button nextButton;
  readonly Border controlsDivider;
  readonly Button settingsButton;
  readonly Button lockButton;
  readonly Button closeButton;
  readonly Button unlockButton;
  readonly List<Button> utilityButtons = new List<Button>();
  LyricsOrientation orientation = LyricsOrientation.Horizontal;
  bool playbackControlsVisible;
  bool isPlayingState;
  bool canPreviousState;
  bool canPlayPauseState;
  bool canNextState;
  bool locked;
  bool hovered;
  bool resizing;
  bool settingsOpen;
  double adaptiveVisualWidth = double.NaN;
  double adaptiveTargetWidth = double.NaN;

  public LyricsOverlayChrome() {
   Background = Brushes.Transparent;
   HorizontalAlignment = HorizontalAlignment.Stretch;
   VerticalAlignment = VerticalAlignment.Stretch;
   frame = new Border {
    Background = new SolidColorBrush(Color.FromArgb(158, 10, 11, 15)),
    BorderBrush = new SolidColorBrush(Color.FromArgb(115, 255, 255, 255)),
    BorderThickness = new Thickness(1),
    CornerRadius = new CornerRadius(10),
    Margin = new Thickness(2, 0, 2, 2),
    IsHitTestVisible = false
   };
   Children.Add(frame);

   buttonPanel = new StackPanel {
    Orientation = System.Windows.Controls.Orientation.Horizontal,
    HorizontalAlignment = HorizontalAlignment.Center,
    VerticalAlignment = VerticalAlignment.Center
   };

   Style buttonStyle = CreateCapsuleButtonStyle();
   previousButton = MakeIconButton(PreviousIconData, 13, 13, "上一曲", buttonStyle, delegate { RaiseEvent(PreviousRequested); });
   Path playPath;
   playPauseButton = MakeIconButton(PlayIconData, 13, 13, "播放", buttonStyle, delegate { RaiseEvent(PlayPauseRequested); }, out playPath);
   playPauseIconPath = playPath;
   nextButton = MakeIconButton(NextIconData, 13, 13, "下一曲", buttonStyle, delegate { RaiseEvent(NextRequested); });
   controlsDivider = new Border {
    Background = new SolidColorBrush(Color.FromArgb(46, CloudCardForegroundColor.R, CloudCardForegroundColor.G, CloudCardForegroundColor.B)),
    Width = 1,
    Height = 16,
    Margin = new Thickness(4, 0, 4, 0),
    VerticalAlignment = VerticalAlignment.Center,
    HorizontalAlignment = HorizontalAlignment.Center,
    SnapsToDevicePixels = true
   };

   settingsButton = MakeIconButton(SettingsIconData, 15, 15, "打开歌词设置", buttonStyle, delegate { RaiseEvent(SettingsRequested); });
   lockButton = MakeIconButton(LockIconData, 14, 14, "锁定歌词位置和尺寸", buttonStyle, delegate {
    RaiseEvent(LockRequested);
    RaiseEvent(ToggleLockRequested);
   });
   closeButton = MakeIconButton(CloseIconData, 13, 13, "关闭歌词显示", buttonStyle, delegate { RaiseEvent(CloseRequested); });

   buttonPanel.Children.Add(previousButton);
   buttonPanel.Children.Add(playPauseButton);
   buttonPanel.Children.Add(nextButton);
   buttonPanel.Children.Add(controlsDivider);
   buttonPanel.Children.Add(settingsButton);
   buttonPanel.Children.Add(lockButton);
   buttonPanel.Children.Add(closeButton);

   utilityButtons.Add(settingsButton);
   utilityButtons.Add(lockButton);
   utilityButtons.Add(closeButton);

   toolbarCapsule = CreateCapsuleBorder(buttonPanel, new Thickness(6, 4, 6, 4));

   unlockButton = MakeIconButton(UnlockIconData, 14, 14, "解锁歌词位置和尺寸", buttonStyle, delegate { RaiseEvent(ToggleLockRequested); });
   unlockButton.IsEnabled = false;
   unlockCapsule = CreateCapsuleBorder(unlockButton, new Thickness(4));

   toolbarSurface = new Grid { Background = Brushes.Transparent };
   toolbarSurface.Children.Add(toolbarCapsule);
   toolbarSurface.Children.Add(unlockCapsule);
   toolbarPopup = new Popup {
    Child = toolbarSurface,
    PlacementTarget = this,
    Placement = PlacementMode.Custom,
    CustomPopupPlacementCallback = PlaceToolbar,
    StaysOpen = true,
    AllowsTransparency = true,
    Focusable = false
   };
   Children.Add(toolbarPopup);

   ApplyPlaybackControlState();
   UpdateButtonStates();
   UpdateVisibility();
   AutomationProperties.SetName(this, "歌词悬停控件");
  }

  public event EventHandler PreviousRequested;
  public event EventHandler PlayPauseRequested;
  public event EventHandler NextRequested;
  public event EventHandler SettingsRequested;
  public event EventHandler LockRequested;
  public event EventHandler ToggleLockRequested;
  public event EventHandler CloseRequested;

  public bool IsLocked { get { return locked; } }
  public LyricsOrientation Orientation { get { return orientation; } }
  public StackPanel Toolbar { get { return buttonPanel; } }
  public Border ToolbarCapsule { get { return toolbarCapsule; } }
  public Border UnlockCapsule { get { return unlockCapsule; } }
  public Border Frame { get { return frame; } }
  public Button PreviousButton { get { return previousButton; } }
  public Button PlayPauseButton { get { return playPauseButton; } }
  public Button NextButton { get { return nextButton; } }
  public Button SettingsButton { get { return settingsButton; } }
  public Button LockButton { get { return lockButton; } }
  public Button CloseButton { get { return closeButton; } }
  public Button UnlockButton { get { return unlockButton; } }
  internal FrameworkElement HoverToolbarSurface { get { return toolbarSurface; } }
  internal double CurrentAdaptiveVisualWidth { get { return adaptiveVisualWidth; } }

  internal double ReadRenderedFrameWidth() {
   if (!double.IsNaN(adaptiveVisualWidth)) {
    if (frame.ActualWidth > 0) return frame.ActualWidth;
    return adaptiveVisualWidth;
   }
   return ActualWidth;
  }

  internal void SetAdaptiveFrameWidth(double targetWidth, bool animate, int desiredFps = 120) {
   if (double.IsNaN(targetWidth) || double.IsInfinity(targetWidth) || targetWidth <= 0) {
    frame.BeginAnimation(FrameworkElement.WidthProperty, null);
    frame.HorizontalAlignment = HorizontalAlignment.Stretch;
    frame.Width = double.NaN;
    adaptiveVisualWidth = double.NaN;
    adaptiveTargetWidth = double.NaN;
    return;
   }

   if (!double.IsNaN(adaptiveTargetWidth) &&
       Math.Abs(targetWidth - adaptiveTargetWidth) < 0.5 &&
       frame.HorizontalAlignment == HorizontalAlignment.Center) {
    return;
   }

   double fromW;
   if (frame.ActualWidth > 0) {
    fromW = frame.ActualWidth;
   } else if (!double.IsNaN(adaptiveVisualWidth)) {
    fromW = adaptiveVisualWidth;
   } else {
    fromW = ActualWidth > 0 ? ActualWidth : targetWidth;
   }

   frame.HorizontalAlignment = HorizontalAlignment.Center;
   adaptiveTargetWidth = targetWidth;
   adaptiveVisualWidth = targetWidth;

   if (animate && SystemParameters.ClientAreaAnimation && IsVisible && Math.Abs(targetWidth - fromW) >= 0.5) {
    var anim = new DoubleAnimation(fromW, targetWidth, TimeSpan.FromMilliseconds(260)) {
     EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
    };
    Timeline.SetDesiredFrameRate(anim, desiredFps <= 60 ? 60 : 120);
    frame.BeginAnimation(FrameworkElement.WidthProperty, anim, HandoffBehavior.SnapshotAndReplace);
   } else {
    frame.BeginAnimation(FrameworkElement.WidthProperty, null);
    frame.Width = targetWidth;
   }
  }

  internal void SetManualResizeFrame(double offsetX, double visualWidth) {
   frame.BeginAnimation(FrameworkElement.WidthProperty, null);
   frame.BeginAnimation(FrameworkElement.MarginProperty, null);
   adaptiveVisualWidth = double.NaN;
   adaptiveTargetWidth = double.NaN;
   frame.HorizontalAlignment = HorizontalAlignment.Left;
   frame.Width = Math.Max(0, visualWidth - 4);
   frame.Margin = new Thickness(Math.Max(0, offsetX) + 2, 0, 2, 2);
  }

  internal void SetStripAdaptiveFrame(double targetLeftDip, double targetWidthDip, bool animate, int desiredFps = 120) {
   double targetW = Math.Max(0, targetWidthDip - 4);
   Thickness targetMargin = new Thickness(Math.Max(0, targetLeftDip) + 2, 0, 2, 2);
   if (frame.HorizontalAlignment == HorizontalAlignment.Left &&
       !double.IsNaN(adaptiveTargetWidth) &&
       Math.Abs(targetWidthDip - adaptiveTargetWidth) < 0.5 &&
       Math.Abs(frame.Margin.Left - targetMargin.Left) < 0.5) {
    return;
   }

   double fromW = frame.ActualWidth > 0 ? frame.ActualWidth : (!double.IsNaN(frame.Width) ? frame.Width : targetW);
   Thickness fromMargin = frame.Margin;
   frame.HorizontalAlignment = HorizontalAlignment.Left;
   adaptiveTargetWidth = targetWidthDip;
   adaptiveVisualWidth = targetWidthDip;

   if (animate && SystemParameters.ClientAreaAnimation && IsVisible &&
       (Math.Abs(targetW - fromW) >= 0.5 || Math.Abs(targetMargin.Left - fromMargin.Left) >= 0.5)) {
    var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
    var wAnim = new DoubleAnimation(fromW, targetW, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease };
    var mAnim = new ThicknessAnimation(fromMargin, targetMargin, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease };
    int fps = desiredFps <= 60 ? 60 : 120;
    Timeline.SetDesiredFrameRate(wAnim, fps);
    Timeline.SetDesiredFrameRate(mAnim, fps);
    frame.BeginAnimation(FrameworkElement.WidthProperty, wAnim, HandoffBehavior.SnapshotAndReplace);
    frame.BeginAnimation(FrameworkElement.MarginProperty, mAnim, HandoffBehavior.SnapshotAndReplace);
   } else {
    frame.BeginAnimation(FrameworkElement.WidthProperty, null);
    frame.BeginAnimation(FrameworkElement.MarginProperty, null);
    frame.Width = targetW;
    frame.Margin = targetMargin;
   }
  }

  internal void ClearManualResizeFrame() {
   frame.BeginAnimation(FrameworkElement.WidthProperty, null);
   frame.BeginAnimation(FrameworkElement.MarginProperty, null);
   frame.HorizontalAlignment = HorizontalAlignment.Stretch;
   frame.Width = double.NaN;
   frame.Margin = new Thickness(2, 0, 2, 2);
  }

  internal double CustomToolbarCenterXDip { get; set; }

  CustomPopupPlacement[] PlaceToolbar(Size popupSize, Size targetSize, Point offset) {
   if (orientation == LyricsOrientation.Vertical) {
    double top = (targetSize.Height - popupSize.Height) / 2;
    return new[] {
     new CustomPopupPlacement(new Point(-popupSize.Width, top), PopupPrimaryAxis.Vertical),
     new CustomPopupPlacement(new Point(targetSize.Width, top), PopupPrimaryAxis.Vertical)
    };
   }
   double left = (targetSize.Width - popupSize.Width) / 2;
   if (!double.IsNaN(CustomToolbarCenterXDip) && CustomToolbarCenterXDip > 0) {
    DpiScale dpi = VisualTreeHelper.GetDpi(this);
    double sx = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
    left = CustomToolbarCenterXDip * sx - popupSize.Width / 2.0;
   }
   return new[] {
    new CustomPopupPlacement(new Point(left, targetSize.Height), PopupPrimaryAxis.Horizontal),
    new CustomPopupPlacement(new Point(left, -popupSize.Height), PopupPrimaryAxis.Horizontal)
   };
  }

  public void SetOrientation(LyricsOrientation value) {
   LyricsOrientation normalized = value == LyricsOrientation.Vertical ? LyricsOrientation.Vertical : LyricsOrientation.Horizontal;
   if (orientation == normalized) return;
   orientation = normalized;
   bool vertical = orientation == LyricsOrientation.Vertical;
   buttonPanel.Orientation = vertical ? System.Windows.Controls.Orientation.Vertical : System.Windows.Controls.Orientation.Horizontal;
   toolbarCapsule.Padding = vertical ? new Thickness(4, 6, 4, 6) : new Thickness(6, 4, 6, 4);
   controlsDivider.Width = vertical ? 16 : 1;
   controlsDivider.Height = vertical ? 1 : 16;
   controlsDivider.Margin = vertical ? new Thickness(0, 4, 0, 4) : new Thickness(4, 0, 4, 0);
   RepositionToolbar();
  }

  public void SetPlaybackControlState(bool showControls, bool isPlaying, bool canPrev, bool canPlayPause, bool canNext) {
   bool changed = playbackControlsVisible != showControls ||
    isPlayingState != isPlaying ||
    canPreviousState != canPrev ||
    canPlayPauseState != canPlayPause ||
    canNextState != canNext;
   if (!changed) return;
   playbackControlsVisible = showControls;
   isPlayingState = isPlaying;
   canPreviousState = canPrev;
   canPlayPauseState = canPlayPause;
   canNextState = canNext;
   ApplyPlaybackControlState();
   UpdateButtonStates();
   RepositionToolbar();
  }

  void ApplyPlaybackControlState() {
   Visibility controlsVis = playbackControlsVisible ? Visibility.Visible : Visibility.Collapsed;
   previousButton.Visibility = controlsVis;
   playPauseButton.Visibility = controlsVis;
   nextButton.Visibility = controlsVis;
   controlsDivider.Visibility = controlsVis;
   playPauseIconPath.Data = Geometry.Parse(isPlayingState ? PauseIconData : PlayIconData);
   string playLabel = isPlayingState ? "暂停" : "播放";
   playPauseButton.ToolTip = playLabel;
   AutomationProperties.SetName(playPauseButton, playLabel);
  }

  internal void SetHovered(bool value) {
   if (hovered == value) return;
   hovered = value;
   UpdateVisibility();
  }
  internal void SetResizing(bool value) {
   if (resizing == value) return;
   resizing = value;
   UpdateVisibility();
  }
  internal void SetSettingsOpen(bool value) {
   if (settingsOpen == value) return;
   settingsOpen = value;
   UpdateVisibility();
  }
  internal void RepositionToolbar() {
   if (toolbarPopup == null || !toolbarPopup.IsOpen) return;
   double offset = toolbarPopup.HorizontalOffset;
   toolbarPopup.HorizontalOffset = offset + 0.1;
   toolbarPopup.HorizontalOffset = offset;
  }
  internal void SetBackdropOpacity(double opacity) {
   byte alpha = (byte)Math.Round(158 + (255 - 158) * opacity);
   frame.Background = new SolidColorBrush(Color.FromArgb(alpha, 10, 11, 15));
  }
  public void SetLocked(bool value) {
   locked = value;
   if (locked) { resizing = false; settingsOpen = false; }
   UpdateButtonStates();
   UpdateVisibility();
  }
  void UpdateVisibility() {
   bool showUnlockedControls = (hovered || settingsOpen) && !resizing && !locked;
   bool showUnlock = hovered && locked && !resizing;
   frame.Visibility = (hovered || resizing || settingsOpen) && !locked ? Visibility.Visible : Visibility.Collapsed;
   toolbarCapsule.Visibility = showUnlockedControls ? Visibility.Visible : Visibility.Collapsed;
   buttonPanel.Visibility = showUnlockedControls ? Visibility.Visible : Visibility.Collapsed;
   unlockCapsule.Visibility = showUnlock ? Visibility.Visible : Visibility.Collapsed;
   unlockButton.Visibility = showUnlock ? Visibility.Visible : Visibility.Collapsed;
   toolbarPopup.IsOpen = showUnlockedControls || showUnlock;
  }

  static Border CreateCapsuleBorder(UIElement child, Thickness padding) {
   return new Border {
    Background = new SolidColorBrush(CapsuleCharcoalColor),
    CornerRadius = new CornerRadius(20),
    Padding = padding,
    Margin = new Thickness(10, 8, 10, 12),
    HorizontalAlignment = HorizontalAlignment.Center,
    VerticalAlignment = VerticalAlignment.Center,
    SnapsToDevicePixels = true,
    Effect = new DropShadowEffect {
     Color = Colors.Black,
     BlurRadius = 14,
     ShadowDepth = 3,
     Opacity = 0.28,
     Direction = 270
    },
    Child = child
   };
  }

  Button MakeIconButton(string pathData, double iconWidth, double iconHeight, string name, Style style, Action action) {
   Path unused;
   return MakeIconButton(pathData, iconWidth, iconHeight, name, style, action, out unused);
  }

  Button MakeIconButton(string pathData, double iconWidth, double iconHeight, string name, Style style, Action action, out Path iconPath) {
   Path path = new Path {
    Data = Geometry.Parse(pathData),
    Stretch = Stretch.Uniform,
    Width = iconWidth,
    Height = iconHeight,
    HorizontalAlignment = HorizontalAlignment.Center,
    VerticalAlignment = VerticalAlignment.Center,
    SnapsToDevicePixels = false
   };
   path.SetBinding(Shape.FillProperty, new Binding("Foreground") {
    RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(Button), 1)
   });
   iconPath = path;

   Button button = new Button {
    Content = path,
    Width = 32,
    Height = 32,
    Margin = new Thickness(1),
    Padding = new Thickness(0),
    Focusable = true,
    ToolTip = name,
    Style = style
   };
   AutomationProperties.SetName(button, name);
   button.Click += (s, e) => {
    bool unlock = button == unlockButton;
    if ((unlock ? hovered : (hovered || settingsOpen)) && (unlock || !locked) && button.IsEnabled && action != null) action();
   };
   return button;
  }

  static Style CreateCapsuleButtonStyle() {
   Style style = new Style(typeof(Button));
   style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
   style.Setters.Add(new Setter(Control.ForegroundProperty, new SolidColorBrush(CloudCardForegroundColor)));
   style.Setters.Add(new Setter(Control.BorderBrushProperty, Brushes.Transparent));
   style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1.5)));
   style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Center));
   style.Setters.Add(new Setter(Control.VerticalContentAlignmentProperty, VerticalAlignment.Center));

   ControlTemplate template = new ControlTemplate(typeof(Button));
   FrameworkElementFactory border = new FrameworkElementFactory(typeof(Border));
   border.SetValue(Border.CornerRadiusProperty, new CornerRadius(16));
   border.SetBinding(Border.BackgroundProperty, new Binding("Background") { RelativeSource = RelativeSource.TemplatedParent });
   border.SetBinding(Border.BorderBrushProperty, new Binding("BorderBrush") { RelativeSource = RelativeSource.TemplatedParent });
   border.SetBinding(Border.BorderThicknessProperty, new Binding("BorderThickness") { RelativeSource = RelativeSource.TemplatedParent });
   FrameworkElementFactory content = new FrameworkElementFactory(typeof(ContentPresenter));
   content.SetBinding(ContentPresenter.ContentProperty, new Binding("Content") { RelativeSource = RelativeSource.TemplatedParent });
   content.SetBinding(ContentPresenter.ContentTemplateProperty, new Binding("ContentTemplate") { RelativeSource = RelativeSource.TemplatedParent });
   content.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
   content.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
   border.AppendChild(content);
   template.VisualTree = border;
   style.Setters.Add(new Setter(Control.TemplateProperty, template));

   Trigger hover = new Trigger { Property = Button.IsMouseOverProperty, Value = true };
   hover.SetValue(Control.BackgroundProperty, new SolidColorBrush(Color.FromArgb(38, CloudCardForegroundColor.R, CloudCardForegroundColor.G, CloudCardForegroundColor.B)));
   hover.SetValue(Control.ForegroundProperty, Brushes.White);
   style.Triggers.Add(hover);

   Trigger pressed = new Trigger { Property = Button.IsPressedProperty, Value = true };
   pressed.SetValue(Control.BackgroundProperty, new SolidColorBrush(Color.FromArgb(62, CloudCardForegroundColor.R, CloudCardForegroundColor.G, CloudCardForegroundColor.B)));
   pressed.SetValue(Control.ForegroundProperty, Brushes.White);
   style.Triggers.Add(pressed);

   Trigger focus = new Trigger { Property = Button.IsKeyboardFocusedProperty, Value = true };
   focus.SetValue(Control.BorderBrushProperty, new SolidColorBrush(MetricBlueFocusColor));
   focus.SetValue(Control.BackgroundProperty, new SolidColorBrush(Color.FromArgb(42, CloudCardForegroundColor.R, CloudCardForegroundColor.G, CloudCardForegroundColor.B)));
   focus.SetValue(Control.ForegroundProperty, Brushes.White);
   style.Triggers.Add(focus);

   Trigger disabled = new Trigger { Property = Button.IsEnabledProperty, Value = false };
   disabled.SetValue(Control.BackgroundProperty, Brushes.Transparent);
   disabled.SetValue(Control.ForegroundProperty, new SolidColorBrush(Color.FromArgb(96, CloudCardForegroundColor.R, CloudCardForegroundColor.G, CloudCardForegroundColor.B)));
   disabled.SetValue(Control.BorderBrushProperty, Brushes.Transparent);
   style.Triggers.Add(disabled);

   return style;
  }

  void UpdateButtonStates() {
   for (int i = 0; i < utilityButtons.Count; i++) utilityButtons[i].IsEnabled = !locked;
   previousButton.IsEnabled = !locked && playbackControlsVisible && canPreviousState;
   playPauseButton.IsEnabled = !locked && playbackControlsVisible && canPlayPauseState;
   nextButton.IsEnabled = !locked && playbackControlsVisible && canNextState;
   if (unlockButton != null) unlockButton.IsEnabled = locked;
  }
  void RaiseEvent(EventHandler handler) { if (handler != null) handler(this, EventArgs.Empty); }
 }
}
