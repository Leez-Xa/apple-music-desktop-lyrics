using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using DrawingColor = System.Drawing.Color;
using Forms = System.Windows.Forms;

namespace AMLyrics {
 public static class LyricsSettingsPopupPlacement {
  public const double PopupGapDip = 8;
  public static bool ShouldPlaceAbove(double targetTopDip, double targetBottomDip, double popupHeightDip, double gapDip, double workAreaTopDip, double workAreaBottomDip) {
   return ShouldPlaceAbove(targetTopDip, targetBottomDip, popupHeightDip, gapDip, workAreaTopDip, workAreaBottomDip, 0, 0);
  }
  public static bool ShouldPlaceAbove(double targetTopDip, double targetBottomDip, double popupHeightDip, double gapDip, double workAreaTopDip, double workAreaBottomDip, double belowClearanceDip, double aboveClearanceDip) {
   double neededBelow = popupHeightDip + belowClearanceDip + gapDip;
   double spaceBelow = workAreaBottomDip - targetBottomDip;
   double spaceAbove = targetTopDip - workAreaTopDip;
   return spaceBelow < neededBelow && (spaceAbove - aboveClearanceDip) >= (spaceBelow - belowClearanceDip);
  }
  public static CustomPopupPlacement[] ComputePlacements(Size popupSize, Size targetSize, double gapPixels, bool preferAbove) {
   return ComputePlacements(popupSize, targetSize, gapPixels, preferAbove, 0, 0);
  }
  public static CustomPopupPlacement[] ComputePlacements(Size popupSize, Size targetSize, double gapPixels, bool preferAbove, double belowClearancePixels, double aboveClearancePixels) {
   double left = Math.Round((targetSize.Width - popupSize.Width) / 2);
   var below = new CustomPopupPlacement(new Point(left, targetSize.Height + belowClearancePixels + gapPixels), PopupPrimaryAxis.Horizontal);
   var above = new CustomPopupPlacement(new Point(left, -popupSize.Height - aboveClearancePixels - gapPixels), PopupPrimaryAxis.Horizontal);
   return preferAbove ? new[] { above, below } : new[] { below, above };
  }
 }

 public sealed class LyricsSettingsPanel : Border {
  public const int PageCount = 5;
  const double CardWidth = 620;
  const double ContentHostWidth = 466;
  const double ShadowMargin = 20;
  const double SidebarStepDip = 44.0;
  static readonly Duration PillSlideDuration = new Duration(TimeSpan.FromMilliseconds(280));
  const double PillSlideBackAmplitude = 0.22;
  static readonly Color SwitchOffTrackColor = Color.FromRgb(0xCF, 0xD7, 0xE4);
  static readonly Color SwitchOnTrackColor = Color.FromRgb(0x1F, 0x20, 0x25);
  static readonly Duration SwitchThumbSlideDuration = new Duration(TimeSpan.FromMilliseconds(270));
  static readonly Duration SwitchTrackColorDuration = new Duration(TimeSpan.FromMilliseconds(220));
  const double SwitchThumbBackAmplitude = 0.28;
  const double SwitchThumbOnX = 18.0;
  const string AdaptiveWidthDefaultSubtitle = "按当前歌词收缩宽度";
  const string AdaptiveWidthVerticalSubtitle = "仅横排模式可用";
  const string AdaptiveWidthDuetSubtitle = "对唱分轨时暂停";
  const string Fps120Label = "120 帧 (丝滑)";
  const string Fps60Label = "60 帧 (省电)";

  // Bevel visual tokens (DESIGN.md)
  static readonly Brush PaperWhiteBrush = FreezeBrush(0xFF, 0xFF, 0xFF);
  static readonly Brush CloudCardBrush = FreezeBrush(0xEB, 0xF0, 0xF8);
  static readonly Brush CharcoalBrush = FreezeBrush(0x1F, 0x20, 0x25);
  static readonly Brush CharcoalHoverBrush = FreezeBrush(0x2E, 0x30, 0x38);
  static readonly Brush InkBrush = FreezeBrush(0x22, 0x23, 0x26);
  static readonly Brush BodyGrayBrush = FreezeBrush(0x74, 0x76, 0x79);
  static readonly Brush RecoveryGreenBrush = FreezeBrush(0x31, 0xCE, 0x01);
  static readonly Brush MetricBlueBrush = FreezeBrush(0x41, 0x5E, 0xEE);
  static readonly Brush SwitchOffTrackBrush = FreezeBrush(0xCF, 0xD7, 0xE4);
  static readonly Brush SubtleBorderBrush = FreezeBrush(0xD8, 0xDF, 0xEC);
  static readonly Brush SoftHoverBrush = FreezeBrush(0xE0, 0xE7, 0xF3);
  static readonly Brush InactiveDotBrush = FreezeBrush(0xB4, 0xBC, 0xCA);
  static readonly Brush PrimaryDisabledBgBrush = FreezeBrush(0xDC, 0xE2, 0xEE);
  static readonly Brush PrimaryDisabledFgBrush = FreezeBrush(0x8C, 0x93, 0xA0);
  static readonly Brush SwatchSubtleStrokeBrush = FreezeBrushArgb(0x18, 0x00, 0x00, 0x00);

  static readonly string[] NavTitles = new[] {
   "布局与显示",
   "主题与配色",
   "动效与性能",
   "歌词与语言",
   "校时与状态"
  };

  sealed class ColorField {
   internal string Label;
   internal TextBox Box;
   internal Border Swatch;
   internal Button PickerButton;
   internal string DefaultHex;
   internal string Hex;
   internal Color Color;
  }

  sealed class PresetCardRef {
   internal LyricsColorPreset Preset;
   internal Border Card;
   internal TextBlock Title;
   internal Border ActiveDot;
  }

  sealed class ColorDialogOwner : Forms.IWin32Window {
   public IntPtr Handle { get; private set; }
   internal ColorDialogOwner(IntPtr handle) { Handle = handle; }
  }

  sealed class SlidingSegmentedGroup {
   readonly Border container;
   readonly Grid innerGrid;
   readonly Border thumb;
   readonly TranslateTransform thumbTranslate;
   readonly Button[] buttons;
   readonly Func<bool> canAnimate;
   int activeIndex;

   internal Border Container { get { return container; } }
   internal TranslateTransform ThumbTranslate { get { return thumbTranslate; } }
   internal Border Thumb { get { return thumb; } }

   internal SlidingSegmentedGroup(Button[] buttons, Func<bool> canAnimate) {
    this.buttons = buttons;
    this.canAnimate = canAnimate;
    thumbTranslate = new TranslateTransform();
    thumb = new Border {
     Background = CharcoalBrush,
     CornerRadius = new CornerRadius(14),
     HorizontalAlignment = HorizontalAlignment.Left,
     VerticalAlignment = VerticalAlignment.Stretch,
     IsHitTestVisible = false,
     RenderTransform = thumbTranslate
    };

    UniformGrid buttonGrid = new UniformGrid { Columns = buttons.Length, Rows = 1 };
    for (int i = 0; i < buttons.Length; i++) {
     buttons[i].Background = Brushes.Transparent;
     buttonGrid.Children.Add(buttons[i]);
    }

    innerGrid = new Grid();
    innerGrid.Children.Add(thumb);
    innerGrid.Children.Add(buttonGrid);
    innerGrid.SizeChanged += (s, e) => SyncThumbImmediate();

    container = new Border {
     Background = PaperWhiteBrush,
     CornerRadius = new CornerRadius(17),
     Padding = new Thickness(3),
     Child = innerGrid
    };
   }

   internal void SetActiveIndex(int index, bool animate) {
    if (index < 0 || index >= buttons.Length) return;
    bool changed = activeIndex != index;
    activeIndex = index;
    for (int i = 0; i < buttons.Length; i++) {
     bool active = i == activeIndex;
     buttons[i].Background = Brushes.Transparent;
     buttons[i].Foreground = active ? CloudCardBrush : BodyGrayBrush;
     buttons[i].FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
    }

    double width = innerGrid.ActualWidth;
    if (!IsFinite(width) || width <= 0) return;
    double slotWidth = width / buttons.Length;
    thumb.Width = slotWidth;
    double targetX = activeIndex * slotWidth;

    if (animate && changed && SystemParameters.ClientAreaAnimation && canAnimate != null && canAnimate()) {
     var anim = new DoubleAnimation {
      To = targetX,
      Duration = PillSlideDuration,
      EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = PillSlideBackAmplitude }
     };
     Timeline.SetDesiredFrameRate(anim, 120);
     thumbTranslate.BeginAnimation(TranslateTransform.XProperty, anim, HandoffBehavior.SnapshotAndReplace);
    } else {
     thumbTranslate.BeginAnimation(TranslateTransform.XProperty, null);
     thumbTranslate.X = targetX;
    }
   }

   internal void SyncThumbImmediate() {
    double width = innerGrid.ActualWidth;
    if (!IsFinite(width) || width <= 0) return;
    double slotWidth = width / buttons.Length;
    thumb.Width = slotWidth;
    thumbTranslate.BeginAnimation(TranslateTransform.XProperty, null);
    thumbTranslate.X = activeIndex * slotWidth;
   }
  }

  readonly Window settingsWindow;
  readonly Border surface;
  readonly Button[] navButtons = new Button[PageCount];
  readonly TranslateTransform sidebarThumbTranslate;
  readonly FrameworkElement[] pages = new FrameworkElement[PageCount];
  readonly List<CheckBox> pillSwitches = new List<CheckBox>();
  readonly TabControl compatSectionTabs;
  readonly ComboBox compatColorPresetCombo;
  readonly ComboBox compatAnimationFpsCombo;

  // Page 0: 布局与显示
  readonly SlidingSegmentedGroup lineModeGroup;
  readonly SlidingSegmentedGroup orientationGroup;
  readonly SlidingSegmentedGroup fontWeightGroup;
  readonly Button lineDoubleButton;
  readonly Button lineSingleButton;
  readonly Button orientHorizontalButton;
  readonly Button orientVerticalButton;
  readonly Slider fontSizeSlider;
  readonly TextBlock fontSizeValueText;
  readonly ComboBox fontFamilyCombo;
  readonly Button fontWeightLightButton;
  readonly Button fontWeightNormalButton;
  readonly Button fontWeightBoldButton;
  readonly Slider opacitySlider;
  readonly TextBlock opacityValueText;
  readonly CheckBox adaptiveWidthSwitch;
  readonly DockPanel adaptiveWidthCell;
  readonly StackPanel adaptiveWidthLabels;
  readonly TextBlock adaptiveWidthSubtitleText;
  readonly CheckBox autoFadeSwitch;
  readonly CheckBox duetAlignmentSwitch;
  readonly CheckBox backgroundVocalsSwitch;

  // Page 1: 主题与配色
  readonly List<PresetCardRef> presetCards = new List<PresetCardRef>();
  readonly TextBlock activePresetBadgeText;
  readonly ColorField highlightStartColor;
  readonly ColorField highlightEndColor;
  readonly ColorField foregroundColor;
  readonly ColorField strokeColor;
  readonly CheckBox strokeCheckBox;

  // Page 2: 动效与性能
  readonly SlidingSegmentedGroup fpsGroup;
  readonly Button fps120Button;
  readonly Button fps60Button;
  readonly CheckBox wordFloatCheckBox;
  readonly CheckBox wordGlowCheckBox;
  readonly CheckBox shadowCheckBox;
  readonly CheckBox animateCheckBox;

  // Page 3: 歌词与语言
  readonly Ellipse nativeCacheDot;
  readonly TextBlock nativeCacheBadgeText;
  readonly TextBlock sourceText;
  readonly TextBlock detailText;
  readonly Button switchVersionButton;
  readonly Button retryButton;
  readonly Button importButton;
  readonly CheckBox translationCheckBox;
  readonly CheckBox romanizationCheckBox;
  readonly TextBlock languageAvailabilityText;

  // Page 4: 校时与状态
  readonly TextBlock timingStatusText;
  readonly Button earlierLargeButton;
  readonly Button earlierSmallButton;
  readonly Button laterSmallButton;
  readonly Button laterLargeButton;
  readonly Button resetTimingButton;
  readonly TextBlock statusSummaryText;

  readonly Action retry;
  readonly Action import;
  readonly Action<double> adjustTiming;
  readonly Action resetTiming;
  readonly Action switchVersion;

  LyricsLineCountMode currentLineCountMode = LyricsLineCountMode.Double;
  LyricsOrientation currentOrientation = LyricsOrientation.Horizontal;
  double currentVerticalHeight = LyricsDisplaySettings.DefaultVerticalHeight;
  int currentAnimationFps = 120;
  string currentFontWeightName = "常规";
  int activePageIndex;
  bool applyingAppearance;
  bool suppressingSwitchAppearanceNotify;
  bool rememberedHorizontalAdaptiveWidth = true;
  bool currentTrackHasDuetAgents;
  bool syncingColorPreset;
  bool colorDialogOpen;
  bool disposingWindow;
  bool syncingVisibility;
  bool syncingCompatTabs;
  bool autoCloseOnDeactivate = true;
  bool suppressDeactivateDismiss;
  DateTime lastDeactivatedDismissUtc = DateTime.MinValue;
  double savedWindowLeft = double.NaN;
  double savedWindowTop = double.NaN;
  int[] customColors = new int[0];
  bool hasLyricState;
  string lastSourceArg;
  string lastDetailArg;
  string lastLanguageArg;
  bool lastCanRetry;
  bool lastCanImport;
  bool lastIsNativeAppleCacheArg;
  string lastLyricSource;
  string lastLyricDetail;
  string lastLyricLanguage;
  bool lastNativeActive;
  bool hasTimingState;
  string lastTimingSummaryArg;
  string lastTimingText;
  bool lastCanAdjustTiming;
  bool hasVersionSwitchState;
  string lastSwitchVersionLabelArg;
  string lastSwitchVersionLabel;
  bool lastCanSwitchVersion;

  internal const double PopupGapDip = 8;
  internal Func<Forms.IWin32Window, DrawingColor, DrawingColor?> ColorDialogPicker { get; set; }
  internal Func<Forms.IWin32Window, DrawingColor, int[], Tuple<DrawingColor?, int[]>> CustomColorDialogPicker { get; set; }
  internal int[] CustomColors { get { return LyricsDisplaySettings.NormalizeCustomColors(customColors); } }

  public event EventHandler DismissRequested;
  public event EventHandler AppearanceChanged;
  public event EventHandler DisplayChanged;
  public event EventHandler SettingsLocationChanged;

  public LyricsSettingsPanel(Action retry, Action import, Action<double> adjustTiming, Action resetTiming, Action switchVersion = null) {
   this.retry = retry;
   this.import = import;
   this.adjustTiming = adjustTiming;
   this.resetTiming = resetTiming;
   this.switchVersion = switchVersion;

   Background = Brushes.Transparent;
   BorderThickness = new Thickness(0);
   Padding = new Thickness(0);
   Width = 0;
   Height = double.NaN;
   IsHitTestVisible = false;
   Focusable = false;
   AutomationProperties.SetName(this, "桌面歌词设置");

   // Hidden compatibility controls for legacy smoke/test callers
   compatSectionTabs = new TabControl();
   for (int i = 0; i < PageCount; i++) {
    compatSectionTabs.Items.Add(new TabItem { Header = NavTitles[i] });
   }
   compatSectionTabs.SelectedIndex = 0;
   compatSectionTabs.SelectionChanged += (s, e) => {
    if (syncingCompatTabs) return;
    if (e.Source == compatSectionTabs && compatSectionTabs.SelectedIndex >= 0 && compatSectionTabs.SelectedIndex < PageCount) {
     SelectPage(compatSectionTabs.SelectedIndex, false);
    }
   };

   compatColorPresetCombo = new ComboBox { ItemsSource = LyricsColorPresets.PresetNames, SelectedIndex = 0 };
   compatColorPresetCombo.SelectionChanged += (s, e) => OnCompatColorPresetChanged();

   compatAnimationFpsCombo = new ComboBox { ItemsSource = new[] { Fps120Label, Fps60Label }, SelectedIndex = 0 };
   compatAnimationFpsCombo.SelectionChanged += (s, e) => {
    if (applyingAppearance) return;
    int fps = string.Equals(compatAnimationFpsCombo.SelectedItem as string, Fps60Label, StringComparison.Ordinal) ? 60 : 120;
    SetAnimationFps(fps, true);
   };

   // Outer Paper White Bevel surface (content-driven adaptive height)
   surface = new Border {
    Width = double.NaN,
    Height = double.NaN,
    MinWidth = CardWidth,
    Background = PaperWhiteBrush,
    CornerRadius = new CornerRadius(24),
    BorderThickness = new Thickness(0),
    SnapsToDevicePixels = true,
    UseLayoutRounding = true,
    Effect = new DropShadowEffect {
     Color = Colors.Black,
     Opacity = 0.15,
     BlurRadius = 20,
     ShadowDepth = 2,
     Direction = 270
    }
   };
   System.Windows.Documents.TextElement.SetFontFamily(surface, new FontFamily("Segoe UI, Microsoft YaHei UI, Microsoft YaHei"));
   AutomationProperties.SetName(surface, "桌面歌词设置窗口");

   Grid shell = new Grid();
   shell.RowDefinitions.Add(new RowDefinition { Height = new GridLength(60) });
   shell.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
   surface.Child = shell;

   // Header bar (draggable)
   Border headerBar = BuildHeaderBar();
   Grid.SetRow(headerBar, 0);
   shell.Children.Add(headerBar);

   // Main split body: Left sidebar + Right content page host (bottom margin strictly equals right margin = 20 DIP)
   Grid body = new Grid { Margin = new Thickness(16, 4, 20, 20) };
   body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(104) });
   body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
   body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

   Grid sidebar = new Grid {
    VerticalAlignment = VerticalAlignment.Top
   };
   sidebarThumbTranslate = new TranslateTransform();
   Border sidebarThumb = new Border {
    Height = 38,
    CornerRadius = new CornerRadius(19),
    Background = CharcoalBrush,
    VerticalAlignment = VerticalAlignment.Top,
    HorizontalAlignment = HorizontalAlignment.Stretch,
    IsHitTestVisible = false,
    RenderTransform = sidebarThumbTranslate
   };
   sidebar.Children.Add(sidebarThumb);

   StackPanel sidebarButtons = new StackPanel {
    Orientation = Orientation.Vertical,
    VerticalAlignment = VerticalAlignment.Top
   };
   for (int i = 0; i < PageCount; i++) {
    int captured = i;
    Button nav = CreateSidebarNavButton(NavTitles[i], captured, i == PageCount - 1);
    navButtons[i] = nav;
    sidebarButtons.Children.Add(nav);
   }
   sidebar.Children.Add(sidebarButtons);
   Grid.SetColumn(sidebar, 0);
   body.Children.Add(sidebar);

   Grid contentHost = new Grid {
    MinWidth = ContentHostWidth,
    VerticalAlignment = VerticalAlignment.Top
   };
   Grid.SetColumn(contentHost, 2);
   body.Children.Add(contentHost);

   // Build 5 pages
   pages[0] = BuildLayoutAndDisplayPage(
    out lineModeGroup, out orientationGroup, out fontWeightGroup,
    out lineDoubleButton, out lineSingleButton,
    out orientHorizontalButton, out orientVerticalButton,
    out fontSizeSlider, out fontSizeValueText,
    out fontFamilyCombo,
    out fontWeightLightButton, out fontWeightNormalButton, out fontWeightBoldButton,
    out opacitySlider, out opacityValueText,
    out adaptiveWidthSwitch, out adaptiveWidthCell, out adaptiveWidthLabels, out adaptiveWidthSubtitleText,
    out autoFadeSwitch, out duetAlignmentSwitch, out backgroundVocalsSwitch);

   pages[1] = BuildThemeAndColorsPage(
    out activePresetBadgeText,
    out highlightStartColor, out highlightEndColor,
    out foregroundColor, out strokeColor, out strokeCheckBox);

   pages[2] = BuildMotionAndPerformancePage(
    out fpsGroup, out fps120Button, out fps60Button,
    out wordFloatCheckBox, out wordGlowCheckBox,
    out shadowCheckBox, out animateCheckBox);

   pages[3] = BuildLyricsAndLanguagePage(
    out nativeCacheDot, out nativeCacheBadgeText,
    out sourceText, out detailText,
    out switchVersionButton, out retryButton, out importButton,
    out translationCheckBox, out romanizationCheckBox, out languageAvailabilityText);

   pages[4] = BuildTimingAndStatusPage(
    out timingStatusText,
    out earlierLargeButton, out earlierSmallButton,
    out laterSmallButton, out laterLargeButton,
    out resetTimingButton, out statusSummaryText);

   for (int i = 0; i < PageCount; i++) {
    pages[i].MaxWidth = ContentHostWidth;
    pages[i].VerticalAlignment = VerticalAlignment.Top;
    pages[i].Visibility = i == 0 ? Visibility.Visible : Visibility.Collapsed;
    contentHost.Children.Add(pages[i]);
   }

   Grid.SetRow(body, 1);
   shell.Children.Add(body);

   // Independent borderless rounded WPF Window (adaptive height via SizeToContent)
   Grid windowRoot = new Grid {
    Background = Brushes.Transparent,
    Margin = new Thickness(ShadowMargin)
   };
   windowRoot.Children.Add(surface);

   settingsWindow = new Window {
    Title = "桌面歌词设置",
    WindowStyle = WindowStyle.None,
    AllowsTransparency = true,
    Background = Brushes.Transparent,
    ShowInTaskbar = false,
    Topmost = false,
    ResizeMode = ResizeMode.NoResize,
    SizeToContent = SizeToContent.WidthAndHeight,
    Width = double.NaN,
    Height = double.NaN,
    MinWidth = CardWidth + ShadowMargin * 2,
    MaxHeight = SystemParameters.WorkArea.Height,
    WindowStartupLocation = WindowStartupLocation.Manual,
    UseLayoutRounding = true,
    SnapsToDevicePixels = true,
    Content = windowRoot
   };
   AutomationProperties.SetName(settingsWindow, "桌面歌词设置");

   settingsWindow.PreviewKeyDown += (s, e) => {
    if (e.Key == Key.Escape) {
     RaiseEvent(DismissRequested);
     e.Handled = true;
    }
   };
   settingsWindow.Closing += (s, e) => {
    if (!disposingWindow) {
     e.Cancel = true;
     HideSettings();
     RaiseEvent(DismissRequested);
    }
   };
   settingsWindow.LocationChanged += (s, e) => {
    if (settingsWindow.IsVisible && IsFinite(settingsWindow.Left) && IsFinite(settingsWindow.Top)) {
     savedWindowLeft = settingsWindow.Left;
     savedWindowTop = settingsWindow.Top;
     RaiseEvent(SettingsLocationChanged);
    }
   };
   settingsWindow.SizeChanged += OnSettingsWindowSizeChanged;
   settingsWindow.Deactivated += (s, e) => OnSettingsWindowDeactivated();

   IsVisibleChanged += (s, e) => {
    if (syncingVisibility) return;
    if (IsVisible) ShowSettingsInternal(null);
    else HideSettingsInternal();
   };

   UpdateStrokeFieldState();
   UpdateAdaptiveWidthOrientationState(false);
   UpdateSegmentedVisuals(false);
   UpdateSidebarVisuals(false);
   SyncAllPillSwitchesImmediate();
   SyncColorPresetSelection();
  }

  public bool IsOpen { get { return settingsWindow != null && settingsWindow.IsVisible; } }
  public Rect WindowBounds {
   get {
    double left = settingsWindow.IsVisible && IsFinite(settingsWindow.Left) ? settingsWindow.Left : savedWindowLeft;
    double top = settingsWindow.IsVisible && IsFinite(settingsWindow.Top) ? settingsWindow.Top : savedWindowTop;
    Size size = GetEffectiveWindowSize();
    return new Rect(
     IsFinite(left) ? left : 0,
     IsFinite(top) ? top : 0,
     size.Width,
     size.Height);
   }
  }
  public double SettingsWindowLeft { get { return savedWindowLeft; } }
  public double SettingsWindowTop { get { return savedWindowTop; } }
  public int ActivePageIndex { get { return activePageIndex; } }

  public bool CanImport { get { return importButton.IsEnabled; } }
  public string TimingStatusText { get { return timingStatusText.Text; } }
  public string DetailText { get { return detailText.Text; } }
  public CheckBox TranslationCheckBox { get { return translationCheckBox; } }
  public CheckBox RomanizationCheckBox { get { return romanizationCheckBox; } }
  public string LanguageStatusText { get { return languageAvailabilityText.Text; } }
  public TextBox ForegroundColorBox { get { return foregroundColor.Box; } }
  public TextBox StrokeColorBox { get { return strokeColor.Box; } }

  internal ComboBox ColorPresetCombo { get { return compatColorPresetCombo; } }
  internal TextBox HighlightStartColorBox { get { return highlightStartColor.Box; } }
  internal TextBox HighlightEndColorBox { get { return highlightEndColor.Box; } }
  internal CheckBox StrokeCheckBox { get { return strokeCheckBox; } }
  internal Button StrokeColorPickerButton { get { return strokeColor.PickerButton; } }
  internal CheckBox WordFloatCheckBox { get { return wordFloatCheckBox; } }
  internal CheckBox WordGlowCheckBox { get { return wordGlowCheckBox; } }
  internal ComboBox AnimationFpsCombo { get { return compatAnimationFpsCombo; } }
  internal Border PopupSurface { get { return surface; } }
  internal Window SettingsWindow { get { return settingsWindow; } }
  internal UIElement AnchorTarget { get; set; }
  internal FrameworkElement ToolbarSurface { get; set; }
  internal TabControl SectionTabs { get { return compatSectionTabs; } }
  internal Button SwitchVersionButton { get { return switchVersionButton; } }
  internal Button EarlierLargeButton { get { return earlierLargeButton; } }
  internal Button EarlierSmallButton { get { return earlierSmallButton; } }
  internal Button LaterSmallButton { get { return laterSmallButton; } }
  internal Button LaterLargeButton { get { return laterLargeButton; } }
  internal Button ResetTimingButton { get { return resetTimingButton; } }
  internal CheckBox AdaptiveWidthSwitch { get { return adaptiveWidthSwitch; } }
  internal CheckBox AutoFadeSwitch { get { return autoFadeSwitch; } }
  internal CheckBox DuetAlignmentSwitch { get { return duetAlignmentSwitch; } }
  internal CheckBox BackgroundVocalsSwitch { get { return backgroundVocalsSwitch; } }
  internal Button FontWeightLightButton { get { return fontWeightLightButton; } }
  internal Button FontWeightNormalButton { get { return fontWeightNormalButton; } }
  internal Button FontWeightBoldButton { get { return fontWeightBoldButton; } }
  internal Button OrientationHorizontalButton { get { return orientHorizontalButton; } }
  internal Button OrientationVerticalButton { get { return orientVerticalButton; } }
  internal bool AutoCloseOnDeactivate {
   get { return autoCloseOnDeactivate; }
   set { autoCloseOnDeactivate = value; }
  }
  internal bool SuppressDeactivateDismiss {
   get { return suppressDeactivateDismiss; }
   set { suppressDeactivateDismiss = value; }
  }

  internal bool WasJustDismissedByDeactivate(double withinMs = 280) {
   if (lastDeactivatedDismissUtc == DateTime.MinValue || withinMs <= 0) return false;
   double elapsedMs = (DateTime.UtcNow - lastDeactivatedDismissUtc).TotalMilliseconds;
   return elapsedMs >= 0 && elapsedMs <= withinMs;
  }

  internal void SimulateDeactivatedForTest() {
   OnSettingsWindowDeactivated();
  }

  void OnSettingsWindowDeactivated() {
   if (!autoCloseOnDeactivate || colorDialogOpen || suppressDeactivateDismiss || disposingWindow || settingsWindow == null || !settingsWindow.IsVisible) {
    return;
   }
   lastDeactivatedDismissUtc = DateTime.UtcNow;
   HideSettings();
   RaiseEvent(DismissRequested);
  }

  public void ShowSettings(Window owner = null) {
   syncingVisibility = true;
   try {
    Visibility = Visibility.Visible;
   } finally {
    syncingVisibility = false;
   }
   ShowSettingsInternal(owner);
  }

  public void HideSettings() {
   syncingVisibility = true;
   try {
    Visibility = Visibility.Collapsed;
   } finally {
    syncingVisibility = false;
   }
   HideSettingsInternal();
  }

  public void Show() { ShowSettings(null); }
  public void Hide() { HideSettings(); }

  public void SetWindowPosition(double left, double top) {
   savedWindowLeft = IsFinite(left) ? left : double.NaN;
   savedWindowTop = IsFinite(top) ? top : double.NaN;
   if (settingsWindow != null && IsFinite(savedWindowLeft) && IsFinite(savedWindowTop)) {
    PositionWindowWithinWorkArea(savedWindowLeft, savedWindowTop);
   }
  }

  public void DisposeWindow() {
   disposingWindow = true;
   try {
    if (settingsWindow != null) settingsWindow.Close();
   } catch { }
  }

  internal void RepositionPopup() {
   // No-op: independent draggable settings window is no longer coupled to lyric overlay bounds.
  }

  public void SelectPage(int pageIndex) {
   SelectPage(pageIndex, false);
  }

  public void SelectPage(int pageIndex, bool animate) {
   if (pageIndex < 0 || pageIndex >= PageCount) return;
   bool pageChanged = activePageIndex != pageIndex;
   activePageIndex = pageIndex;
   for (int i = 0; i < PageCount; i++) {
    pages[i].Visibility = i == activePageIndex ? Visibility.Visible : Visibility.Collapsed;
   }
   if (compatSectionTabs.SelectedIndex != activePageIndex) {
    syncingCompatTabs = true;
    try {
     compatSectionTabs.SelectedIndex = activePageIndex;
    } finally {
     syncingCompatTabs = false;
    }
   }
   UpdateSidebarVisuals(animate && pageChanged);
   if (settingsWindow != null && settingsWindow.IsVisible) {
    settingsWindow.UpdateLayout();
   }
  }

  public FrameworkElement GetRenderableSurface(int pageIndex = -1) {
   if (pageIndex >= 0 && pageIndex < PageCount) {
    SelectPage(pageIndex, false);
   }
   Size natural = MeasureSurfaceNaturalSize();
   surface.Arrange(new Rect(0, 0, natural.Width, natural.Height));
   surface.UpdateLayout();
   SyncAllSlidingThumbsImmediate();
   surface.UpdateLayout();
   return surface;
  }

  public void RenderPageToPng(int pageIndex, string outputPath) {
   if (string.IsNullOrWhiteSpace(outputPath)) throw new ArgumentNullException("outputPath");
   SelectPage(pageIndex, false);
   var container = new Border {
    Background = Brushes.Transparent,
    Padding = new Thickness(ShadowMargin)
   };
   var originalParent = VisualTreeHelper.GetParent(surface) as Panel;
   if (originalParent != null) originalParent.Children.Remove(surface);
   try {
    container.Child = surface;
    container.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
    double width = Math.Ceiling(Math.Max(CardWidth + ShadowMargin * 2, container.DesiredSize.Width));
    double height = Math.Ceiling(Math.Max(1, container.DesiredSize.Height));
    container.Arrange(new Rect(0, 0, width, height));
    container.UpdateLayout();
    SyncAllSlidingThumbsImmediate();
    container.UpdateLayout();
    var bmp = new RenderTargetBitmap((int)width, (int)height, 96, 96, PixelFormats.Pbgra32);
    bmp.Render(container);
    string dir = System.IO.Path.GetDirectoryName(outputPath);
    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
    var encoder = new PngBitmapEncoder();
    encoder.Frames.Add(BitmapFrame.Create(bmp));
    using (var stream = File.Create(outputPath)) {
     encoder.Save(stream);
    }
   } finally {
    container.Child = null;
    if (originalParent != null) originalParent.Children.Add(surface);
   }
  }

  public void FocusFirstControl() {
   if (settingsWindow != null && settingsWindow.IsVisible) {
    try { settingsWindow.Activate(); } catch { }
   }
   if (activePageIndex == 0 && fontSizeSlider != null) fontSizeSlider.Focus();
   else if (navButtons[activePageIndex] != null) navButtons[activePageIndex].Focus();
  }

  public LyricsDisplaySettings ReadAppearance() {
   LyricsDisplaySettings result = new LyricsDisplaySettings {
    FontSize = fontSizeSlider.Value,
    FontFamilyName = fontFamilyCombo.SelectedItem as string,
    FontWeightName = currentFontWeightName,
    ColorPresetName = LyricsColorPresets.MatchPresetName(highlightStartColor.Hex, highlightEndColor.Hex, foregroundColor.Hex, strokeColor.Hex),
    HighlightStartHex = highlightStartColor.Hex,
    HighlightEndHex = highlightEndColor.Hex,
    ForegroundHex = foregroundColor.Hex,
    StrokeHex = strokeColor.Hex,
    BackgroundOpacity = opacitySlider.Value,
    StrokeEnabled = strokeCheckBox.IsChecked == true,
    ShadowEnabled = shadowCheckBox.IsChecked == true,
    AnimateLongLines = animateCheckBox.IsChecked == true,
    WordFloatEnabled = wordFloatCheckBox.IsChecked == true,
    WordGlowEnabled = wordGlowCheckBox.IsChecked == true,
    AnimationFps = currentAnimationFps == 60 ? 60 : 120,
    ShowTranslation = translationCheckBox.IsChecked == true,
    ShowRomanization = romanizationCheckBox.IsChecked == true,
    LineCountMode = currentLineCountMode,
    Orientation = currentOrientation,
    AdaptiveWidthEnabled = IsAdaptiveWidthDisabled() ? rememberedHorizontalAdaptiveWidth : (adaptiveWidthSwitch.IsChecked == true),
    AutoFadeOnPauseEnabled = autoFadeSwitch.IsChecked == true,
    DuetAlignmentEnabled = duetAlignmentSwitch.IsChecked == true,
    BackgroundVocalsEnabled = backgroundVocalsSwitch.IsChecked == true,
    VerticalHeight = currentVerticalHeight,
    CustomColors = LyricsDisplaySettings.NormalizeCustomColors(customColors)
   };
   result.Normalize();
   return result;
  }

  public void SetDisplaySettings(LyricsDisplaySettings settings) {
   ApplyAppearance(settings);
  }

  public void SetLyricState(string source, string detail, bool canRetry, bool canImport, string languageStatus = null, bool isNativeAppleCache = false) {
   if (hasLyricState &&
       lastCanRetry == canRetry &&
       lastCanImport == canImport &&
       lastIsNativeAppleCacheArg == isNativeAppleCache &&
       string.Equals(lastSourceArg, source, StringComparison.Ordinal) &&
       string.Equals(lastDetailArg, detail, StringComparison.Ordinal) &&
       string.Equals(lastLanguageArg, languageStatus, StringComparison.Ordinal)) {
    return;
   }

   bool nativeActive = isNativeAppleCache || (!string.IsNullOrWhiteSpace(source) &&
    (source.IndexOf("原生缓存", StringComparison.OrdinalIgnoreCase) >= 0 ||
     source.IndexOf("Apple Music 原生", StringComparison.OrdinalIgnoreCase) >= 0));
   string nextSource = string.IsNullOrWhiteSpace(source) ? "歌词来源：未选择" : "歌词来源：" + source;
   string nextDetail = string.IsNullOrWhiteSpace(detail) ? "状态：暂无详细信息" : detail;
   string nextLanguage = string.IsNullOrWhiteSpace(languageStatus)
    ? "翻译/音译：随 Apple Music 原生歌词或双语 LRC 自动识别"
    : languageStatus;

   bool changed = !hasLyricState ||
    lastNativeActive != nativeActive ||
    lastCanRetry != canRetry ||
    lastCanImport != canImport ||
    !string.Equals(lastLyricSource, nextSource, StringComparison.Ordinal) ||
    !string.Equals(lastLyricDetail, nextDetail, StringComparison.Ordinal) ||
    !string.Equals(lastLyricLanguage, nextLanguage, StringComparison.Ordinal);

   hasLyricState = true;
   lastSourceArg = source;
   lastDetailArg = detail;
   lastLanguageArg = languageStatus;
   lastCanRetry = canRetry;
   lastCanImport = canImport;
   lastIsNativeAppleCacheArg = isNativeAppleCache;
   lastNativeActive = nativeActive;
   lastLyricSource = nextSource;
   lastLyricDetail = nextDetail;
   lastLyricLanguage = nextLanguage;
   if (!changed) return;

   Brush targetDotBrush = nativeActive ? RecoveryGreenBrush : InactiveDotBrush;
   if (!ReferenceEquals(nativeCacheDot.Fill, targetDotBrush)) nativeCacheDot.Fill = targetDotBrush;
   string badge = nativeActive ? "Apple 原生缓存已激活" : "在线多源 / 本地歌词";
   if (nativeCacheBadgeText.Text != badge) nativeCacheBadgeText.Text = badge;

   if (sourceText.Text != nextSource) sourceText.Text = nextSource;
   if (detailText.Text != nextDetail) detailText.Text = nextDetail;
   if (statusSummaryText.Text != nextDetail) statusSummaryText.Text = nextDetail;
   if (languageAvailabilityText.Text != nextLanguage) languageAvailabilityText.Text = nextLanguage;
   if (retryButton.IsEnabled != canRetry) retryButton.IsEnabled = canRetry;
   if (importButton.IsEnabled != canImport) importButton.IsEnabled = canImport;
  }

  public void SetTimingState(string timingSummary, bool canAdjustTiming) {
   if (hasTimingState &&
       lastCanAdjustTiming == canAdjustTiming &&
       string.Equals(lastTimingSummaryArg, timingSummary, StringComparison.Ordinal)) {
    return;
   }
   string nextTiming = string.IsNullOrWhiteSpace(timingSummary) ? "当前歌曲校时：默认（0.0 秒）" : "当前歌曲校时：" + timingSummary;
   bool changed = !hasTimingState ||
    lastCanAdjustTiming != canAdjustTiming ||
    !string.Equals(lastTimingText, nextTiming, StringComparison.Ordinal);

   hasTimingState = true;
   lastTimingSummaryArg = timingSummary;
   lastTimingText = nextTiming;
   lastCanAdjustTiming = canAdjustTiming;
   if (!changed) return;

   if (timingStatusText.Text != nextTiming) timingStatusText.Text = nextTiming;
   if (earlierLargeButton.IsEnabled != canAdjustTiming) earlierLargeButton.IsEnabled = canAdjustTiming;
   if (earlierSmallButton.IsEnabled != canAdjustTiming) earlierSmallButton.IsEnabled = canAdjustTiming;
   if (laterSmallButton.IsEnabled != canAdjustTiming) laterSmallButton.IsEnabled = canAdjustTiming;
   if (laterLargeButton.IsEnabled != canAdjustTiming) laterLargeButton.IsEnabled = canAdjustTiming;
   if (resetTimingButton.IsEnabled != canAdjustTiming) resetTimingButton.IsEnabled = canAdjustTiming;
  }

  public void SetVersionSwitchState(bool canSwitchVersion, string switchVersionLabel = null) {
   if (hasVersionSwitchState &&
       lastCanSwitchVersion == canSwitchVersion &&
       string.Equals(lastSwitchVersionLabelArg, switchVersionLabel, StringComparison.Ordinal)) {
    return;
   }
   string nextSwitchLabel = string.IsNullOrWhiteSpace(switchVersionLabel) ? "换一版歌词" : switchVersionLabel;
   bool changed = !hasVersionSwitchState ||
    lastCanSwitchVersion != canSwitchVersion ||
    !string.Equals(lastSwitchVersionLabel, nextSwitchLabel, StringComparison.Ordinal);

   hasVersionSwitchState = true;
   lastSwitchVersionLabelArg = switchVersionLabel;
   lastSwitchVersionLabel = nextSwitchLabel;
   lastCanSwitchVersion = canSwitchVersion;
   if (!changed) return;

   if (switchVersionButton.IsEnabled != canSwitchVersion) switchVersionButton.IsEnabled = canSwitchVersion;
   if (!Equals(switchVersionButton.Content, nextSwitchLabel)) switchVersionButton.Content = nextSwitchLabel;
  }

  public void Apply(LyricsDisplaySettings settings, string source, string detail, string timingSummary, bool canRetry, bool canImport, bool canAdjustTiming, string languageStatus = null, bool canSwitchVersion = false, string switchVersionLabel = null) {
   settings = settings == null ? new LyricsDisplaySettings() : settings.Clone();
   settings.Normalize();
   if (!colorDialogOpen && !IsKeyboardFocusWithin && !surface.IsKeyboardFocusWithin) {
    ApplyAppearance(settings);
   }
   SetLyricState(source, detail, canRetry, canImport, languageStatus, false);
   SetTimingState(timingSummary, canAdjustTiming);
   SetVersionSwitchState(canSwitchVersion, switchVersionLabel);
  }

  public void ApplyAppearance(LyricsDisplaySettings appearance) {
   appearance = appearance == null ? new LyricsDisplaySettings() : appearance.Clone();
   appearance.Normalize();
   applyingAppearance = true;
   try {
    currentLineCountMode = appearance.LineCountMode;
    currentOrientation = appearance.Orientation;
    currentVerticalHeight = appearance.VerticalHeight;
    currentAnimationFps = appearance.AnimationFps <= 60 ? 60 : 120;

    if (Math.Abs(fontSizeSlider.Value - appearance.FontSize) > 0.0001) fontSizeSlider.Value = appearance.FontSize;
    fontSizeValueText.Text = FormatSliderValue(fontSizeSlider.Value, fontSizeSlider.Maximum);
    if (Math.Abs(opacitySlider.Value - appearance.BackgroundOpacity) > 0.0001) opacitySlider.Value = appearance.BackgroundOpacity;
    opacityValueText.Text = FormatSliderValue(opacitySlider.Value, opacitySlider.Maximum);

    ApplyColor(highlightStartColor, appearance.HighlightStartHex);
    ApplyColor(highlightEndColor, appearance.HighlightEndHex);
    ApplyColor(foregroundColor, appearance.ForegroundHex);
    ApplyColor(strokeColor, appearance.StrokeHex);
    customColors = LyricsDisplaySettings.NormalizeCustomColors(appearance.CustomColors);

    if (strokeCheckBox.IsChecked != appearance.StrokeEnabled) strokeCheckBox.IsChecked = appearance.StrokeEnabled;
    if (shadowCheckBox.IsChecked != appearance.ShadowEnabled) shadowCheckBox.IsChecked = appearance.ShadowEnabled;
    if (animateCheckBox.IsChecked != appearance.AnimateLongLines) animateCheckBox.IsChecked = appearance.AnimateLongLines;
    if (wordFloatCheckBox.IsChecked != appearance.WordFloatEnabled) wordFloatCheckBox.IsChecked = appearance.WordFloatEnabled;
    if (wordGlowCheckBox.IsChecked != appearance.WordGlowEnabled) wordGlowCheckBox.IsChecked = appearance.WordGlowEnabled;
    if (translationCheckBox.IsChecked != appearance.ShowTranslation) translationCheckBox.IsChecked = appearance.ShowTranslation;
    if (romanizationCheckBox.IsChecked != appearance.ShowRomanization) romanizationCheckBox.IsChecked = appearance.ShowRomanization;
    rememberedHorizontalAdaptiveWidth = appearance.AdaptiveWidthEnabled;
    if (adaptiveWidthSwitch.IsChecked != appearance.AdaptiveWidthEnabled) adaptiveWidthSwitch.IsChecked = appearance.AdaptiveWidthEnabled;
    if (autoFadeSwitch.IsChecked != appearance.AutoFadeOnPauseEnabled) autoFadeSwitch.IsChecked = appearance.AutoFadeOnPauseEnabled;
    if (duetAlignmentSwitch.IsChecked != appearance.DuetAlignmentEnabled) duetAlignmentSwitch.IsChecked = appearance.DuetAlignmentEnabled;
    if (backgroundVocalsSwitch.IsChecked != appearance.BackgroundVocalsEnabled) backgroundVocalsSwitch.IsChecked = appearance.BackgroundVocalsEnabled;

    UpdateStrokeFieldState();
    UpdateAdaptiveWidthOrientationState(false);
    if (!fontFamilyCombo.Items.Contains(appearance.FontFamilyName)) {
     var families = new List<string>((IEnumerable<string>)fontFamilyCombo.ItemsSource);
     families.Add(appearance.FontFamilyName);
     fontFamilyCombo.ItemsSource = families;
    }
    SelectItem(fontFamilyCombo, appearance.FontFamilyName);
    currentFontWeightName = NormalizeFontWeightName(appearance.FontWeightName);
    SelectItem(compatAnimationFpsCombo, currentAnimationFps == 60 ? Fps60Label : Fps120Label);
    UpdateSegmentedVisuals(false);
    SyncAllPillSwitchesImmediate();
    SyncColorPresetSelection();
   } finally {
    applyingAppearance = false;
   }
  }

  void ShowSettingsInternal(Window owner) {
   if (settingsWindow == null || disposingWindow) return;
   lastDeactivatedDismissUtc = DateTime.MinValue;
   Rect work = SystemParameters.WorkArea;
   if (IsFinite(work.Height) && work.Height > 0) {
    settingsWindow.MaxHeight = work.Height;
   }
   Size size = GetEffectiveWindowSize();
   if (IsFinite(savedWindowLeft) && IsFinite(savedWindowTop)) {
    PositionWindowWithinWorkArea(savedWindowLeft, savedWindowTop);
   } else {
    double left = work.Left + (work.Width - size.Width) / 2.0;
    double top = work.Top + (work.Height - size.Height) / 2.0;
    PositionWindowWithinWorkArea(left, top);
   }
   settingsWindow.Topmost = false;
   if (!settingsWindow.IsVisible) {
    settingsWindow.Show();
   }
   if (settingsWindow.WindowState == WindowState.Minimized) {
    settingsWindow.WindowState = WindowState.Normal;
   }
   settingsWindow.Topmost = false;
   try { settingsWindow.Activate(); } catch { }
  }

  void HideSettingsInternal() {
   if (settingsWindow == null || disposingWindow) return;
   if (settingsWindow.IsVisible) {
    settingsWindow.Hide();
   }
  }

  Size MeasureSurfaceNaturalSize() {
   surface.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
   double w = IsFinite(surface.DesiredSize.Width) && surface.DesiredSize.Width > 0 ? Math.Max(CardWidth, surface.DesiredSize.Width) : CardWidth;
   double h = IsFinite(surface.DesiredSize.Height) && surface.DesiredSize.Height > 0 ? surface.DesiredSize.Height : 360;
   return new Size(Math.Ceiling(w), Math.Ceiling(h));
  }

  Size GetEffectiveWindowSize() {
   if (settingsWindow != null && settingsWindow.IsVisible &&
    IsFinite(settingsWindow.ActualWidth) && settingsWindow.ActualWidth > 0 &&
    IsFinite(settingsWindow.ActualHeight) && settingsWindow.ActualHeight > 0) {
    return new Size(settingsWindow.ActualWidth, settingsWindow.ActualHeight);
   }
   Size surfaceSize = MeasureSurfaceNaturalSize();
   return new Size(surfaceSize.Width + ShadowMargin * 2, surfaceSize.Height + ShadowMargin * 2);
  }

  void OnSettingsWindowSizeChanged(object sender, SizeChangedEventArgs e) {
   if (settingsWindow == null || disposingWindow || !settingsWindow.IsVisible) return;
   double currentLeft = IsFinite(settingsWindow.Left) ? settingsWindow.Left : savedWindowLeft;
   double currentTop = IsFinite(settingsWindow.Top) ? settingsWindow.Top : savedWindowTop;
   if (!IsFinite(currentLeft) || !IsFinite(currentTop)) return;
   Size size = GetEffectiveWindowSize();
   Rect work = SystemParameters.WorkArea;
   bool outOfBounds =
    currentLeft < work.Left ||
    currentTop < work.Top ||
    (currentLeft + size.Width) > work.Right ||
    (currentTop + size.Height) > work.Bottom;
   if (outOfBounds) {
    PositionWindowWithinWorkArea(currentLeft, currentTop);
   }
  }

  void PositionWindowWithinWorkArea(double desiredLeft, double desiredTop) {
   Rect work = SystemParameters.WorkArea;
   Size size = GetEffectiveWindowSize();
   Rect clamped = LyricsWindowGeometry.KeepVisible(new Rect(desiredLeft, desiredTop, size.Width, size.Height), work, 0);
   settingsWindow.Left = clamped.Left;
   settingsWindow.Top = clamped.Top;
   savedWindowLeft = clamped.Left;
   savedWindowTop = clamped.Top;
  }

  Border BuildHeaderBar() {
   Border header = new Border {
    Background = Brushes.Transparent,
    Padding = new Thickness(20, 14, 18, 10),
    Cursor = Cursors.SizeAll
   };
   header.MouseLeftButtonDown += (s, e) => {
    if (e.ChangedButton == MouseButton.Left && !(e.OriginalSource is Button)) {
     try { settingsWindow.DragMove(); } catch { }
    }
   };

   DockPanel dock = new DockPanel { LastChildFill = true };

   Button closeBtn = new Button {
    Width = 30,
    Height = 30,
    Cursor = Cursors.Hand,
    ToolTip = "关闭设置 (Esc)",
    Style = CreateCircularCloseButtonStyle()
   };
   closeBtn.Content = CreateCloseGlyph();
   AutomationProperties.SetName(closeBtn, "关闭设置");
   closeBtn.Click += (s, e) => RaiseEvent(DismissRequested);
   DockPanel.SetDock(closeBtn, Dock.Right);
   dock.Children.Add(closeBtn);

   StackPanel brand = new StackPanel {
    Orientation = Orientation.Horizontal,
    VerticalAlignment = VerticalAlignment.Center
   };
   brand.Children.Add(BuildMonochromeAppLogo(28));
   brand.Children.Add(new TextBlock {
    Text = "桌面歌词设置",
    FontSize = 18,
    FontWeight = FontWeights.SemiBold,
    Foreground = InkBrush,
    VerticalAlignment = VerticalAlignment.Center,
    Margin = new Thickness(10, 0, 0, 0)
   });
   dock.Children.Add(brand);

   header.Child = dock;
   return header;
  }

  static UIElement BuildMonochromeAppLogo(double size) {
   // 1:1 monochrome vector match to src/assets/app.ico:
   // Charcoal #1F2025 squircle + Paper White #FFFFFF speech bubble with bottom-left tail
   // + Charcoal #1F2025 beamed eighth note on left & two lyric bars on right.
   Canvas canvas = new Canvas { Width = 64, Height = 64 };

   // Charcoal squircle
   Rectangle squircle = new Rectangle {
    Width = 64,
    Height = 64,
    RadiusX = 16,
    RadiusY = 16,
    Fill = CharcoalBrush
   };
   canvas.Children.Add(squircle);

   // Paper White speech bubble with bottom-left tail
   System.Windows.Shapes.Path bubble = new System.Windows.Shapes.Path {
    Fill = PaperWhiteBrush,
    Data = Geometry.Parse("M 18,14 L 46,14 A 8,8 0 0 1 54,22 L 54,39 A 8,8 0 0 1 46,47 L 26,47 L 15,54 L 18,44 A 8,8 0 0 1 10,39 L 10,22 A 8,8 0 0 1 18,14 Z")
   };
   canvas.Children.Add(bubble);

   // Beamed eighth note (left side of bubble) in Charcoal #1F2025
   System.Windows.Shapes.Path noteBeam = new System.Windows.Shapes.Path {
    Fill = CharcoalBrush,
    Data = Geometry.Parse("M 21,23 L 32,20.5 L 32,24 L 21,26.5 Z")
   };
   canvas.Children.Add(noteBeam);

   Rectangle stemLeft = new Rectangle { Width = 2.6, Height = 12.5, Fill = CharcoalBrush };
   Canvas.SetLeft(stemLeft, 21);
   Canvas.SetTop(stemLeft, 24.5);
   canvas.Children.Add(stemLeft);

   Rectangle stemRight = new Rectangle { Width = 2.6, Height = 12.5, Fill = CharcoalBrush };
   Canvas.SetLeft(stemRight, 29.4);
   Canvas.SetTop(stemRight, 22);
   canvas.Children.Add(stemRight);

   Ellipse headLeft = new Ellipse { Width = 6.2, Height = 4.6, Fill = CharcoalBrush };
   Canvas.SetLeft(headLeft, 17.4);
   Canvas.SetTop(headLeft, 35.2);
   canvas.Children.Add(headLeft);

   Ellipse headRight = new Ellipse { Width = 6.2, Height = 4.6, Fill = CharcoalBrush };
   Canvas.SetLeft(headRight, 25.8);
   Canvas.SetTop(headRight, 32.8);
   canvas.Children.Add(headRight);

   // Two horizontal lyric bars (right side of bubble) in Charcoal #1F2025
   Rectangle barTop = new Rectangle { Width = 12.5, Height = 3.2, RadiusX = 1.6, RadiusY = 1.6, Fill = CharcoalBrush };
   Canvas.SetLeft(barTop, 36);
   Canvas.SetTop(barTop, 25.5);
   canvas.Children.Add(barTop);

   Rectangle barBottom = new Rectangle { Width = 9.5, Height = 3.2, RadiusX = 1.6, RadiusY = 1.6, Fill = CharcoalBrush };
   Canvas.SetLeft(barBottom, 36);
   Canvas.SetTop(barBottom, 32.5);
   canvas.Children.Add(barBottom);

   return new Viewbox {
    Width = size,
    Height = size,
    Stretch = Stretch.Uniform,
    Child = canvas
   };
  }

  static UIElement CreateCloseGlyph() {
   return new System.Windows.Shapes.Path {
    Data = Geometry.Parse("M 1,1 L 9,9 M 9,1 L 1,9"),
    Stroke = InkBrush,
    StrokeThickness = 1.7,
    StrokeStartLineCap = PenLineCap.Round,
    StrokeEndLineCap = PenLineCap.Round,
    Width = 10,
    Height = 10,
    HorizontalAlignment = HorizontalAlignment.Center,
    VerticalAlignment = VerticalAlignment.Center
   };
  }

  Button CreateSidebarNavButton(string label, int pageIndex, bool isLast) {
   Button btn = new Button {
    Content = label,
    Height = 38,
    Margin = new Thickness(0, 0, 0, isLast ? 0 : 6),
    Padding = new Thickness(12, 0, 12, 0),
    HorizontalContentAlignment = HorizontalAlignment.Center,
    VerticalContentAlignment = VerticalAlignment.Center,
    FontSize = 13.5,
    Cursor = Cursors.Hand,
    Style = CreateSidebarPillStyle()
   };
   AutomationProperties.SetName(btn, label + "设置页");
   btn.Click += (s, e) => SelectPage(pageIndex, true);
   return btn;
  }

  void UpdateSidebarVisuals(bool animate) {
   for (int i = 0; i < PageCount; i++) {
    bool active = i == activePageIndex;
    navButtons[i].Background = Brushes.Transparent;
    navButtons[i].Foreground = active ? CloudCardBrush : BodyGrayBrush;
    navButtons[i].FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
    navButtons[i].Tag = active ? "active" : null;
   }
   if (sidebarThumbTranslate == null) return;
   double targetY = activePageIndex * SidebarStepDip;
   if (animate && SystemParameters.ClientAreaAnimation && settingsWindow != null && settingsWindow.IsVisible) {
    var anim = new DoubleAnimation {
     To = targetY,
     Duration = PillSlideDuration,
     EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = PillSlideBackAmplitude }
    };
    Timeline.SetDesiredFrameRate(anim, 120);
    sidebarThumbTranslate.BeginAnimation(TranslateTransform.YProperty, anim, HandoffBehavior.SnapshotAndReplace);
   } else {
    sidebarThumbTranslate.BeginAnimation(TranslateTransform.YProperty, null);
    sidebarThumbTranslate.Y = targetY;
   }
  }

  // Page 0: 布局与显示
  FrameworkElement BuildLayoutAndDisplayPage(
   out SlidingSegmentedGroup lineGroup, out SlidingSegmentedGroup orientGroup, out SlidingSegmentedGroup weightGroup,
   out Button doubleBtn, out Button singleBtn,
   out Button horizBtn, out Button vertBtn,
   out Slider sizeSlider, out TextBlock sizeValue,
   out ComboBox familyCombo,
   out Button weightLightBtn, out Button weightNormalBtn, out Button weightBoldBtn,
   out Slider bgSlider, out TextBlock bgValue,
   out CheckBox adaptiveSwitch, out DockPanel adaptiveCell, out StackPanel adaptiveLabels, out TextBlock adaptiveSubtitle,
   out CheckBox fadeSwitch, out CheckBox duetSwitch, out CheckBox bgVocalsSwitch) {

   StackPanel page = new StackPanel { Orientation = Orientation.Vertical };

   // Card 1: 排版模式 (单行/双行, 横排/竖排)
   StackPanel modeContent = new StackPanel { Orientation = Orientation.Vertical };
   Grid modeGrid = new Grid();
   modeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
   modeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
   modeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

   StackPanel lineCol = new StackPanel();
   lineCol.Children.Add(MakeCardLabel("显示行数", new Thickness(0, 0, 0, 6)));
   lineGroup = CreateSegmentedPair("双行", "单行", "双行歌词模式", "单行歌词模式", out doubleBtn, out singleBtn,
    () => SetLineCountMode(LyricsLineCountMode.Double, true),
    () => SetLineCountMode(LyricsLineCountMode.Single, true));
   lineCol.Children.Add(lineGroup.Container);
   Grid.SetColumn(lineCol, 0);
   modeGrid.Children.Add(lineCol);

   StackPanel orientCol = new StackPanel();
   orientCol.Children.Add(MakeCardLabel("排版方向", new Thickness(0, 0, 0, 6)));
   orientGroup = CreateSegmentedPair("横排", "竖排", "横排歌词模式", "竖排歌词模式", out horizBtn, out vertBtn,
    () => SetOrientation(LyricsOrientation.Horizontal, true),
    () => SetOrientation(LyricsOrientation.Vertical, true));
   orientCol.Children.Add(orientGroup.Container);
   Grid.SetColumn(orientCol, 2);
   modeGrid.Children.Add(orientCol);

   modeContent.Children.Add(modeGrid);
   page.Children.Add(WrapCloudCard(modeContent, new Thickness(0, 0, 0, 12)));

   // Card 2: 字体与背景
   StackPanel typoContent = new StackPanel { Orientation = Orientation.Vertical };

   // Font size row
   Grid sizeRow = new Grid { Margin = new Thickness(0, 0, 0, 10) };
   sizeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
   sizeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
   sizeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
   sizeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
   sizeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

   sizeRow.Children.Add(MakeCardLabel("字号", new Thickness(0)));
   Slider localSizeSlider = new Slider {
    Minimum = LyricsLayoutMetrics.MinimumFontSize,
    Maximum = LyricsLayoutMetrics.MaximumFontSize,
    Value = LyricsLayoutMetrics.DefaultFontSize,
    TickFrequency = 1,
    IsSnapToTickEnabled = true,
    IsMoveToPointEnabled = true,
    VerticalAlignment = VerticalAlignment.Center,
    Style = CreateBevelSliderStyle()
   };
   sizeSlider = localSizeSlider;
   AutomationProperties.SetName(localSizeSlider, "歌词字号");
   Grid.SetColumn(localSizeSlider, 1);
   sizeRow.Children.Add(localSizeSlider);

   TextBlock localSizeValue = new TextBlock {
    Text = FormatSliderValue(localSizeSlider.Value, localSizeSlider.Maximum),
    Foreground = BodyGrayBrush,
    FontSize = 12,
    HorizontalAlignment = HorizontalAlignment.Right,
    VerticalAlignment = VerticalAlignment.Center,
    Margin = new Thickness(0, 0, 8, 0)
   };
   System.Windows.Documents.Typography.SetNumeralAlignment(localSizeValue, FontNumeralAlignment.Tabular);
   sizeValue = localSizeValue;
   Grid.SetColumn(localSizeValue, 2);
   sizeRow.Children.Add(localSizeValue);

   Button decBtn = MakeSecondaryPillButton("A−", "减小歌词字号", delegate { localSizeSlider.Value = Math.Max(localSizeSlider.Minimum, localSizeSlider.Value - 1); });
   decBtn.Height = 28;
   decBtn.Padding = new Thickness(10, 0, 10, 0);
   decBtn.Margin = new Thickness(0, 0, 4, 0);
   Grid.SetColumn(decBtn, 3);
   sizeRow.Children.Add(decBtn);

   Button incBtn = MakeSecondaryPillButton("A＋", "增大歌词字号", delegate { localSizeSlider.Value = Math.Min(localSizeSlider.Maximum, localSizeSlider.Value + 1); });
   incBtn.Height = 28;
   incBtn.Padding = new Thickness(10, 0, 10, 0);
   incBtn.Margin = new Thickness(0);
   Grid.SetColumn(incBtn, 4);
   sizeRow.Children.Add(incBtn);

   localSizeSlider.ValueChanged += (s, e) => {
    localSizeValue.Text = FormatSliderValue(localSizeSlider.Value, localSizeSlider.Maximum);
    RaiseAppearanceChanged();
   };
   typoContent.Children.Add(sizeRow);

   // Font family + weight row
   Grid fontRow = new Grid { Margin = new Thickness(0, 0, 0, 10) };
   fontRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
   fontRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
   fontRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
   familyCombo = CreateInlineComboBox(fontRow, 0, "字体", new[] { "Segoe UI", "Microsoft YaHei UI", "微软雅黑", "等线" }, "歌词字体样式", 40);
   Grid weightCell = new Grid();
   weightCell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
   weightCell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
   weightCell.Children.Add(MakeCardLabel("字重", new Thickness(0)));
   weightGroup = CreateSegmentedTriple(
    "细体", "常规", "粗体",
    "细体字重", "常规字重", "粗体字重",
    out weightLightBtn, out weightNormalBtn, out weightBoldBtn,
    () => SetFontWeightName("细体", true),
    () => SetFontWeightName("常规", true),
    () => SetFontWeightName("粗体", true));
   weightGroup.Container.VerticalAlignment = VerticalAlignment.Center;
   Grid.SetColumn(weightGroup.Container, 1);
   weightCell.Children.Add(weightGroup.Container);
   Grid.SetColumn(weightCell, 2);
   fontRow.Children.Add(weightCell);
   typoContent.Children.Add(fontRow);

   // Background opacity row
   Grid opRow = new Grid();
   opRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
   opRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
   opRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
   opRow.Children.Add(MakeCardLabel("背景透明", new Thickness(0)));
   Slider localBgSlider = new Slider {
    Minimum = 0,
    Maximum = 1,
    Value = 0,
    SmallChange = 0.05,
    LargeChange = 0.1,
    IsMoveToPointEnabled = true,
    VerticalAlignment = VerticalAlignment.Center,
    Style = CreateBevelSliderStyle()
   };
   bgSlider = localBgSlider;
   AutomationProperties.SetName(localBgSlider, "歌词背景透明度");
   Grid.SetColumn(localBgSlider, 1);
   opRow.Children.Add(localBgSlider);

   TextBlock localBgValue = new TextBlock {
    Text = "0%",
    Foreground = BodyGrayBrush,
    FontSize = 12,
    HorizontalAlignment = HorizontalAlignment.Right,
    VerticalAlignment = VerticalAlignment.Center
   };
   System.Windows.Documents.Typography.SetNumeralAlignment(localBgValue, FontNumeralAlignment.Tabular);
   bgValue = localBgValue;
   Grid.SetColumn(localBgValue, 2);
   opRow.Children.Add(localBgValue);
   localBgSlider.ValueChanged += (s, e) => {
    localBgValue.Text = FormatSliderValue(localBgSlider.Value, localBgSlider.Maximum);
    RaiseAppearanceChanged();
   };
   typoContent.Children.Add(opRow);

   page.Children.Add(WrapCloudCard(typoContent, new Thickness(0, 0, 0, 12)));

   // Card 3: 智能显示开关 (2x2 Bevel pill switches)
   StackPanel behaviorContent = new StackPanel { Orientation = Orientation.Vertical };
   behaviorContent.Children.Add(MakeCardLabel("显示增强", new Thickness(0, 0, 0, 8)));

   Grid switchGrid = new Grid();
   switchGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
   switchGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
   switchGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
   switchGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
   switchGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(10) });
   switchGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

   adaptiveSwitch = AddCompactSwitchCell(switchGrid, 0, 0, "Pure Mode 自适应宽度", AdaptiveWidthDefaultSubtitle, true, "Pure Mode 自适应宽度", out adaptiveCell, out adaptiveLabels, out adaptiveSubtitle);
   adaptiveSwitch.Checked += (s, e) => {
    if (!applyingAppearance && !suppressingSwitchAppearanceNotify && !IsAdaptiveWidthDisabled()) {
     rememberedHorizontalAdaptiveWidth = true;
    }
   };
   adaptiveSwitch.Unchecked += (s, e) => {
    if (!applyingAppearance && !suppressingSwitchAppearanceNotify && !IsAdaptiveWidthDisabled()) {
     rememberedHorizontalAdaptiveWidth = false;
    }
   };
   fadeSwitch = AddCompactSwitchCell(switchGrid, 0, 2, "暂停 5 秒自动淡出", "恢复播放立即显现", true, "暂停 5 秒自动淡出");
   duetSwitch = AddCompactSwitchCell(switchGrid, 2, 0, "对唱左右分轨", "区分主唱与对唱位置", true, "对唱左右分轨");
   duetSwitch.Checked += (s, e) => {
    if (!applyingAppearance && !suppressingSwitchAppearanceNotify) {
     UpdateAdaptiveWidthOrientationState(true);
    }
   };
   duetSwitch.Unchecked += (s, e) => {
    if (!applyingAppearance && !suppressingSwitchAppearanceNotify) {
     UpdateAdaptiveWidthOrientationState(true);
    }
   };
   bgVocalsSwitch = AddCompactSwitchCell(switchGrid, 2, 2, "背景和声轻量化", "独立轻柔呈现和声", true, "背景和声轻量化");

   behaviorContent.Children.Add(switchGrid);
   page.Children.Add(WrapCloudCard(behaviorContent, new Thickness(0)));

   return page;
  }

  // Page 1: 主题与配色
  FrameworkElement BuildThemeAndColorsPage(
   out TextBlock activeBadge,
   out ColorField hlStart, out ColorField hlEnd,
   out ColorField fgField, out ColorField strokeField,
   out CheckBox strokeToggle) {

   StackPanel page = new StackPanel { Orientation = Orientation.Vertical };

   // Card 1: 7-preset gradient swatch cards grid
   StackPanel presetContent = new StackPanel { Orientation = Orientation.Vertical };
   DockPanel presetHeader = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
   activeBadge = new TextBlock {
    Text = "当前：" + LyricsColorPresets.DefaultPresetName,
    Foreground = InkBrush,
    FontSize = 11.5,
    FontWeight = FontWeights.Medium,
    VerticalAlignment = VerticalAlignment.Center
   };
   Border activeBadgePill = new Border {
    Background = PaperWhiteBrush,
    BorderBrush = SubtleBorderBrush,
    BorderThickness = new Thickness(1),
    CornerRadius = new CornerRadius(11),
    Padding = new Thickness(9, 2, 9, 2),
    VerticalAlignment = VerticalAlignment.Center,
    Child = activeBadge
   };
   DockPanel.SetDock(activeBadgePill, Dock.Right);
   presetHeader.Children.Add(activeBadgePill);
   presetHeader.Children.Add(MakeCardLabel("预设配色方案", new Thickness(0)));
   presetContent.Children.Add(presetHeader);

   UniformGrid swatchGrid = new UniformGrid { Columns = 4, Rows = 2 };
   IList<LyricsColorPreset> allPresets = LyricsColorPresets.All;
   for (int i = 0; i < allPresets.Count; i++) {
    LyricsColorPreset preset = allPresets[i];
    Border card = CreatePresetSwatchCard(preset);
    swatchGrid.Children.Add(card);
   }
   presetContent.Children.Add(swatchGrid);
   page.Children.Add(WrapCloudCard(presetContent, new Thickness(0, 0, 0, 12)));

   // Card 2: 2x2 custom color row
   StackPanel customContent = new StackPanel { Orientation = Orientation.Vertical };
   customContent.Children.Add(MakeCardLabel("自定义色彩（支持 HEX 与 16 槽调色盘）", new Thickness(0, 0, 0, 10)));

   Grid colorGrid = new Grid();
   colorGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
   colorGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
   colorGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
   colorGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
   colorGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(10) });
   colorGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

   hlStart = CreateColorFieldCell(colorGrid, 0, 0, "已唱主色", "#FF2A85", "已唱主色（HEX）", null);
   hlEnd = CreateColorFieldCell(colorGrid, 0, 2, "已唱渐变", "#00F0FF", "已唱渐变（HEX）", null);
   fgField = CreateColorFieldCell(colorGrid, 2, 0, "未唱颜色", "#F4F8FF", "歌词字体颜色（HEX）", null);

   strokeToggle = CreateCheckboxControl("描边颜色", true, "使用文字描边提升可读性");
   strokeToggle.Checked += (s, e) => { UpdateStrokeFieldState(); RaiseAppearanceChanged(); };
   strokeToggle.Unchecked += (s, e) => { UpdateStrokeFieldState(); RaiseAppearanceChanged(); };
   strokeField = CreateColorFieldCell(colorGrid, 2, 2, "描边颜色", "#140B24", "歌词描边颜色（HEX）", strokeToggle);

   customContent.Children.Add(colorGrid);
   page.Children.Add(WrapCloudCard(customContent, new Thickness(0)));

   return page;
  }

  Border CreatePresetSwatchCard(LyricsColorPreset preset) {
   Color startColor;
   Color endColor;
   if (!TryReadColor(preset.HighlightStartHex, out startColor)) startColor = Color.FromRgb(0xFF, 0x2A, 0x85);
   if (!TryReadColor(preset.HighlightEndHex, out endColor)) endColor = Color.FromRgb(0x00, 0xF0, 0xFF);

   LinearGradientBrush swatchGrad = new LinearGradientBrush(startColor, endColor, new Point(0, 0.5), new Point(1, 0.5));
   swatchGrad.Freeze();

   Border swatchBar = new Border {
    Height = 20,
    CornerRadius = new CornerRadius(10),
    Background = swatchGrad,
    BorderBrush = SwatchSubtleStrokeBrush,
    BorderThickness = new Thickness(1),
    Margin = new Thickness(0, 0, 0, 6)
   };

   DockPanel labelRow = new DockPanel { LastChildFill = true };
   Border activeDot = new Border {
    Width = 7,
    Height = 7,
    CornerRadius = new CornerRadius(3.5),
    Background = CharcoalBrush,
    VerticalAlignment = VerticalAlignment.Center,
    Margin = new Thickness(4, 0, 0, 0),
    Visibility = Visibility.Collapsed
   };
   DockPanel.SetDock(activeDot, Dock.Right);
   labelRow.Children.Add(activeDot);

   TextBlock title = new TextBlock {
    Text = preset.Name,
    FontSize = 11.5,
    Foreground = InkBrush,
    TextTrimming = TextTrimming.CharacterEllipsis,
    VerticalAlignment = VerticalAlignment.Center
   };
   labelRow.Children.Add(title);

   StackPanel inner = new StackPanel { Orientation = Orientation.Vertical };
   inner.Children.Add(swatchBar);
   inner.Children.Add(labelRow);

   Border card = new Border {
    Background = PaperWhiteBrush,
    CornerRadius = new CornerRadius(12),
    Padding = new Thickness(8, 7, 8, 7),
    Margin = new Thickness(0, 0, 8, 8),
    BorderThickness = new Thickness(1.5),
    BorderBrush = Brushes.Transparent,
    Cursor = Cursors.Hand,
    Focusable = true,
    ToolTip = preset.Name + "（" + preset.Category + "）",
    Child = inner
   };
   AutomationProperties.SetName(card, "配色方案 " + preset.Name);

   LyricsColorPreset captured = preset;
   card.MouseLeftButtonDown += (s, e) => {
    ApplyPresetImmediate(captured);
    e.Handled = true;
   };
   card.KeyDown += (s, e) => {
    if (e.Key == Key.Enter || e.Key == Key.Space) {
     ApplyPresetImmediate(captured);
     e.Handled = true;
    }
   };

   presetCards.Add(new PresetCardRef { Preset = preset, Card = card, Title = title, ActiveDot = activeDot });
   return card;
  }

  void ApplyPresetImmediate(LyricsColorPreset preset) {
   if (preset == null) return;
   applyingAppearance = true;
   try {
    ApplyColor(highlightStartColor, preset.HighlightStartHex);
    ApplyColor(highlightEndColor, preset.HighlightEndHex);
    ApplyColor(foregroundColor, preset.ForegroundHex);
    ApplyColor(strokeColor, preset.StrokeHex);
   } finally {
    applyingAppearance = false;
   }
   SyncColorPresetSelection();
   RaiseAppearanceChanged();
  }

  // Page 2: 动效与性能
  FrameworkElement BuildMotionAndPerformancePage(
   out SlidingSegmentedGroup fpsSegGroup, out Button fps120Btn, out Button fps60Btn,
   out CheckBox floatSwitch, out CheckBox glowSwitch,
   out CheckBox shadowSwitch, out CheckBox longLineSwitch) {

   StackPanel page = new StackPanel { Orientation = Orientation.Vertical };

   // Card 1: 动效帧率
   DockPanel fpsRow = new DockPanel { LastChildFill = true };
   fpsSegGroup = CreateSegmentedPair("120 帧 · 丝滑", "60 帧 · 省电", "120 帧丝滑模式", "60 帧省电模式", out fps120Btn, out fps60Btn,
    () => SetAnimationFps(120, true),
    () => SetAnimationFps(60, true));
   fpsSegGroup.Container.Width = 210;
   DockPanel.SetDock(fpsSegGroup.Container, Dock.Right);
   fpsRow.Children.Add(fpsSegGroup.Container);

   StackPanel fpsMeta = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
   fpsMeta.Children.Add(MakeCardLabel("动效帧率", new Thickness(0, 0, 0, 2)));
   fpsMeta.Children.Add(MakeHelperText("播放时刷新率，暂停自动降频"));
   fpsRow.Children.Add(fpsMeta);

   page.Children.Add(WrapCloudCard(fpsRow, new Thickness(0, 0, 0, 12)));

   // Card 2: 4 Bevel pill switches
   StackPanel fxList = new StackPanel { Orientation = Orientation.Vertical };
   floatSwitch = AddFullSwitchRow(fxList, "逐字微膨胀动效", "当前演唱字词柔和微抬，增强节奏聚焦", false, "逐字微膨胀动效", true);
   glowSwitch = AddFullSwitchRow(fxList, "已唱霓虹柔光", "为已唱区域叠加柔和外发光层次", false, "已唱霓虹柔光", true);
   shadowSwitch = AddFullSwitchRow(fxList, "文字轻阴影", "在复杂明亮壁纸下保持清晰可读性", true, "文字轻阴影", true);
   longLineSwitch = AddFullSwitchRow(fxList, "超长句平滑滚动跟随", "长歌词自动居中跟随当前唱词，关闭则省略截断", true, "超长句平滑滚动跟随", false);

   page.Children.Add(WrapCloudCard(fxList, new Thickness(0)));
   return page;
  }

  // Page 3: 歌词与语言
  FrameworkElement BuildLyricsAndLanguagePage(
   out Ellipse cacheDot, out TextBlock cacheBadge,
   out TextBlock srcText, out TextBlock detText,
   out Button switchBtn, out Button retryBtn, out Button importBtn,
   out CheckBox transSwitch, out CheckBox romanSwitch, out TextBlock langText) {

   StackPanel page = new StackPanel { Orientation = Orientation.Vertical };

   // Card 1: Apple Native Cache status + source/detail + action pills
   StackPanel sourceCard = new StackPanel { Orientation = Orientation.Vertical };

   Border statusPill = new Border {
    Background = PaperWhiteBrush,
    CornerRadius = new CornerRadius(12),
    Padding = new Thickness(10, 4, 12, 4),
    HorizontalAlignment = HorizontalAlignment.Left,
    Margin = new Thickness(0, 0, 0, 10)
   };
   StackPanel statusPillRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
   cacheDot = new Ellipse {
    Width = 8,
    Height = 8,
    Fill = InactiveDotBrush,
    VerticalAlignment = VerticalAlignment.Center,
    Margin = new Thickness(0, 0, 7, 0)
   };
   cacheBadge = new TextBlock {
    Text = "在线多源 / 本地歌词",
    FontSize = 11.5,
    FontWeight = FontWeights.SemiBold,
    Foreground = InkBrush,
    VerticalAlignment = VerticalAlignment.Center
   };
   statusPillRow.Children.Add(cacheDot);
   statusPillRow.Children.Add(cacheBadge);
   statusPill.Child = statusPillRow;
   sourceCard.Children.Add(statusPill);

   srcText = new TextBlock {
    Text = "歌词来源：未选择",
    FontSize = 13.5,
    FontWeight = FontWeights.SemiBold,
    Foreground = InkBrush,
    TextWrapping = TextWrapping.Wrap,
    Margin = new Thickness(0, 0, 0, 4)
   };
   detText = new TextBlock {
    Text = "状态：等待播放",
    FontSize = 12,
    Foreground = BodyGrayBrush,
    TextWrapping = TextWrapping.Wrap,
    Margin = new Thickness(0, 0, 0, 12)
   };
   AutomationProperties.SetName(srcText, "歌词来源");
   AutomationProperties.SetName(detText, "歌词状态详情");
   sourceCard.Children.Add(srcText);
   sourceCard.Children.Add(detText);

   StackPanel actionRow = new StackPanel { Orientation = Orientation.Horizontal };
   switchBtn = MakePrimaryPillButton("换一版歌词", "在当前歌曲的不同词源最佳版本间切换", delegate { if (switchVersion != null) switchVersion(); });
   switchBtn.Margin = new Thickness(0, 0, 8, 0);
   retryBtn = MakeSecondaryPillButton("重试", "重新获取歌词", delegate { if (retry != null) retry(); });
   retryBtn.Margin = new Thickness(0, 0, 8, 0);
   importBtn = MakeSecondaryPillButton("本地导入", "导入本地歌词（*.lrc;*.yrc;*.qrc;*.krc;*.ttml;*.txt）", delegate { if (import != null) import(); });
   importBtn.Margin = new Thickness(0);
   actionRow.Children.Add(switchBtn);
   actionRow.Children.Add(retryBtn);
   actionRow.Children.Add(importBtn);
   sourceCard.Children.Add(actionRow);

   page.Children.Add(WrapCloudCard(sourceCard, new Thickness(0, 0, 0, 12)));

   // Card 2: 翻译与音译
   StackPanel langCard = new StackPanel { Orientation = Orientation.Vertical };
   transSwitch = AddFullSwitchRow(langCard, "显示翻译", "在副轨显示中文译文（支持原生与多语歌词）", false, "显示歌词翻译", true);
   romanSwitch = AddFullSwitchRow(langCard, "显示音译", "在副轨显示罗马音/音译（双开自动紧凑三轨）", false, "显示歌词音译", false);

   langText = new TextBlock {
    Text = "翻译/音译：随 Apple Music 原生歌词或双语 LRC 自动识别",
    Foreground = BodyGrayBrush,
    FontSize = 11.5,
    TextWrapping = TextWrapping.Wrap,
    Margin = new Thickness(0, 10, 0, 0)
   };
   AutomationProperties.SetName(langText, "翻译与音译状态");
   langCard.Children.Add(langText);

   page.Children.Add(WrapCloudCard(langCard, new Thickness(0)));
   return page;
  }

  // Page 4: 校时与状态
  FrameworkElement BuildTimingAndStatusPage(
   out TextBlock timingText,
   out Button earlyLarge, out Button earlySmall,
   out Button lateSmall, out Button lateLarge,
   out Button resetBtn, out TextBlock summaryText) {

   StackPanel page = new StackPanel { Orientation = Orientation.Vertical };

   // Card 1: 当前歌曲偏移 + 5 pill buttons
   StackPanel timingCard = new StackPanel { Orientation = Orientation.Vertical };
   timingCard.Children.Add(MakeCardLabel("单曲校时微调", new Thickness(0, 0, 0, 8)));

   Border offsetBadge = new Border {
    Background = PaperWhiteBrush,
    CornerRadius = new CornerRadius(14),
    Padding = new Thickness(12, 5, 12, 5),
    HorizontalAlignment = HorizontalAlignment.Left,
    Margin = new Thickness(0, 0, 0, 12)
   };
   timingText = new TextBlock {
    Text = "当前歌曲校时：默认（0.0 秒）",
    FontSize = 12.5,
    FontWeight = FontWeights.SemiBold,
    Foreground = InkBrush
   };
   AutomationProperties.SetName(timingText, "当前歌曲校时状态");
   offsetBadge.Child = timingText;
   timingCard.Children.Add(offsetBadge);

   StackPanel pillsRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
   lateLarge = MakeSecondaryPillButton("-0.5s", "当前歌曲歌词延后 0.5 秒", delegate { if (adjustTiming != null) adjustTiming(-0.5); });
   lateSmall = MakeSecondaryPillButton("-0.1s", "当前歌曲歌词延后 0.1 秒", delegate { if (adjustTiming != null) adjustTiming(-0.1); });
   earlySmall = MakeSecondaryPillButton("+0.1s", "当前歌曲歌词提前 0.1 秒", delegate { if (adjustTiming != null) adjustTiming(0.1); });
   earlyLarge = MakeSecondaryPillButton("+0.5s", "当前歌曲歌词提前 0.5 秒", delegate { if (adjustTiming != null) adjustTiming(0.5); });
   resetBtn = MakePrimaryPillButton("归零", "恢复当前歌曲默认校时", delegate { if (resetTiming != null) resetTiming(); });

   lateLarge.Margin = new Thickness(0, 0, 6, 0);
   lateSmall.Margin = new Thickness(0, 0, 6, 0);
   earlySmall.Margin = new Thickness(0, 0, 6, 0);
   earlyLarge.Margin = new Thickness(0, 0, 8, 0);
   resetBtn.Margin = new Thickness(0);

   pillsRow.Children.Add(lateLarge);
   pillsRow.Children.Add(lateSmall);
   pillsRow.Children.Add(earlySmall);
   pillsRow.Children.Add(earlyLarge);
   pillsRow.Children.Add(resetBtn);
   timingCard.Children.Add(pillsRow);

   timingCard.Children.Add(MakeHelperText("按当前歌曲与词源分别保存（范围 ±15.0 秒，即时自动生效）"));
   page.Children.Add(WrapCloudCard(timingCard, new Thickness(0, 0, 0, 12)));

   // Card 2: 快捷键与状态说明
   StackPanel infoCard = new StackPanel { Orientation = Orientation.Vertical };
   infoCard.Children.Add(MakeCardLabel("快捷键与运行状态", new Thickness(0, 0, 0, 8)));

   Grid shortcutGrid = new Grid();
   shortcutGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
   shortcutGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
   AddShortcutRow(shortcutGrid, 0, "Ctrl + Alt + L", "显示 / 恢复桌面歌词");
   AddShortcutRow(shortcutGrid, 1, "Ctrl + Alt + Shift + L", "锁定 / 解锁鼠标穿透");
   AddShortcutRow(shortcutGrid, 2, "Ctrl + O / Ctrl + ±", "本地导入歌词 / 增减字号");
   AddShortcutRow(shortcutGrid, 3, "Esc", "关闭设置窗口或隐藏歌词");
   infoCard.Children.Add(shortcutGrid);

   Border sep = new Border { Height = 1, Background = SubtleBorderBrush, Margin = new Thickness(0, 8, 0, 8) };
   infoCard.Children.Add(sep);

   summaryText = new TextBlock {
    Text = "状态：等待播放",
    FontSize = 12,
    Foreground = BodyGrayBrush,
    TextWrapping = TextWrapping.Wrap
   };
   infoCard.Children.Add(summaryText);

   page.Children.Add(WrapCloudCard(infoCard, new Thickness(0)));
   return page;
  }

  static void AddShortcutRow(Grid grid, int rowIndex, string keys, string desc) {
   grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
   Thickness rowMargin = rowIndex < 3 ? new Thickness(0, 0, 0, 6) : new Thickness(0);

   Border keyBadge = new Border {
    Background = PaperWhiteBrush,
    CornerRadius = new CornerRadius(6),
    Padding = new Thickness(7, 2, 7, 2),
    HorizontalAlignment = HorizontalAlignment.Left,
    VerticalAlignment = VerticalAlignment.Center,
    Margin = rowMargin
   };
   keyBadge.Child = new TextBlock {
    Text = keys,
    FontSize = 11,
    FontWeight = FontWeights.SemiBold,
    Foreground = InkBrush,
    TextWrapping = TextWrapping.NoWrap
   };
   Grid.SetRow(keyBadge, rowIndex);
   Grid.SetColumn(keyBadge, 0);
   grid.Children.Add(keyBadge);

   TextBlock descBlock = new TextBlock {
    Text = desc,
    FontSize = 12,
    Foreground = BodyGrayBrush,
    VerticalAlignment = VerticalAlignment.Center,
    Margin = new Thickness(12, rowMargin.Top, 0, rowMargin.Bottom)
   };
   Grid.SetRow(descBlock, rowIndex);
   Grid.SetColumn(descBlock, 1);
   grid.Children.Add(descBlock);
  }

  static Border WrapCloudCard(UIElement child, Thickness margin) {
   // Strictly DESIGN.md Level 1 Cloud Card (#EBF0F8): CornerRadius 16, NO visible border, NO drop shadow!
   return new Border {
    Background = CloudCardBrush,
    CornerRadius = new CornerRadius(16),
    BorderThickness = new Thickness(0),
    Effect = null,
    Padding = new Thickness(16, 13, 16, 13),
    Margin = margin,
    Child = child
   };
  }

  static TextBlock MakeCardLabel(string text, Thickness margin) {
   return new TextBlock {
    Text = text,
    FontSize = 13,
    FontWeight = FontWeights.SemiBold,
    Foreground = InkBrush,
    VerticalAlignment = VerticalAlignment.Center,
    Margin = margin
   };
  }

  static TextBlock MakeHelperText(string text) {
   return new TextBlock {
    Text = text,
    FontSize = 11.5,
    Foreground = BodyGrayBrush,
    TextWrapping = TextWrapping.Wrap
   };
  }

  SlidingSegmentedGroup CreateSegmentedPair(string firstLabel, string secondLabel, string firstName, string secondName, out Button firstBtn, out Button secondBtn, Action onFirst, Action onSecond) {
   firstBtn = CreateSegmentButton(firstLabel, firstName, onFirst);
   secondBtn = CreateSegmentButton(secondLabel, secondName, onSecond);
   return new SlidingSegmentedGroup(new[] { firstBtn, secondBtn }, () => settingsWindow != null && settingsWindow.IsVisible);
  }

  SlidingSegmentedGroup CreateSegmentedTriple(
   string firstLabel, string secondLabel, string thirdLabel,
   string firstName, string secondName, string thirdName,
   out Button firstBtn, out Button secondBtn, out Button thirdBtn,
   Action onFirst, Action onSecond, Action onThird) {
   firstBtn = CreateSegmentButton(firstLabel, firstName, onFirst);
   secondBtn = CreateSegmentButton(secondLabel, secondName, onSecond);
   thirdBtn = CreateSegmentButton(thirdLabel, thirdName, onThird);
   return new SlidingSegmentedGroup(new[] { firstBtn, secondBtn, thirdBtn }, () => settingsWindow != null && settingsWindow.IsVisible);
  }

  Button CreateSegmentButton(string label, string accessibleName, Action onClick) {
   Button btn = new Button {
    Content = label,
    Height = 28,
    FontSize = 12.5,
    Cursor = Cursors.Hand,
    Style = CreateSegmentPillStyle()
   };
   AutomationProperties.SetName(btn, accessibleName);
   if (onClick != null) btn.Click += (s, e) => onClick();
   return btn;
  }

  void SetLineCountMode(LyricsLineCountMode mode, bool notify) {
   if (currentLineCountMode == mode) return;
   currentLineCountMode = mode;
   if (lineModeGroup != null) lineModeGroup.SetActiveIndex(currentLineCountMode == LyricsLineCountMode.Single ? 1 : 0, notify);
   if (notify) RaiseAppearanceChanged();
  }

  void SetOrientation(LyricsOrientation orientation, bool notify) {
   if (currentOrientation == orientation) return;
   currentOrientation = orientation;
   if (orientationGroup != null) orientationGroup.SetActiveIndex(currentOrientation == LyricsOrientation.Vertical ? 1 : 0, notify);
   UpdateAdaptiveWidthOrientationState(notify);
   if (notify) RaiseAppearanceChanged();
  }

  void SetFontWeightName(string weightName, bool notify) {
   string normalized = NormalizeFontWeightName(weightName);
   if (string.Equals(currentFontWeightName, normalized, StringComparison.Ordinal)) return;
   currentFontWeightName = normalized;
   if (fontWeightGroup != null) fontWeightGroup.SetActiveIndex(FontWeightToSegmentIndex(currentFontWeightName), notify);
   if (notify) RaiseAppearanceChanged();
  }

  static int FontWeightToSegmentIndex(string weightName) {
   if (string.Equals(weightName, "细体", StringComparison.Ordinal)) return 0;
   if (string.Equals(weightName, "粗体", StringComparison.Ordinal)) return 2;
   return 1;
  }

  static string NormalizeFontWeightName(string value) {
   if (string.Equals(value, "细体", StringComparison.Ordinal)) return "细体";
   if (string.Equals(value, "粗体", StringComparison.Ordinal) || string.Equals(value, "半粗", StringComparison.Ordinal)) return "粗体";
   return "常规";
  }

  void SetAnimationFps(int fps, bool notify) {
   int normalized = fps <= 60 ? 60 : 120;
   if (currentAnimationFps == normalized) return;
   currentAnimationFps = normalized;
   applyingAppearance = true;
   try {
    SelectItem(compatAnimationFpsCombo, currentAnimationFps == 60 ? Fps60Label : Fps120Label);
   } finally {
    applyingAppearance = false;
   }
   if (fpsGroup != null) fpsGroup.SetActiveIndex(currentAnimationFps == 60 ? 1 : 0, notify);
   if (notify) RaiseAppearanceChanged();
  }

  void UpdateSegmentedVisuals(bool animate) {
   if (lineModeGroup != null) lineModeGroup.SetActiveIndex(currentLineCountMode == LyricsLineCountMode.Single ? 1 : 0, animate);
   if (orientationGroup != null) orientationGroup.SetActiveIndex(currentOrientation == LyricsOrientation.Vertical ? 1 : 0, animate);
   if (fontWeightGroup != null) fontWeightGroup.SetActiveIndex(FontWeightToSegmentIndex(currentFontWeightName), animate);
   if (fpsGroup != null) fpsGroup.SetActiveIndex(currentAnimationFps == 60 ? 1 : 0, animate);
  }

  void SyncAllSlidingThumbsImmediate() {
   if (lineModeGroup != null) lineModeGroup.SyncThumbImmediate();
   if (orientationGroup != null) orientationGroup.SyncThumbImmediate();
   if (fontWeightGroup != null) fontWeightGroup.SyncThumbImmediate();
   if (fpsGroup != null) fpsGroup.SyncThumbImmediate();
   if (sidebarThumbTranslate != null) {
    sidebarThumbTranslate.BeginAnimation(TranslateTransform.YProperty, null);
    sidebarThumbTranslate.Y = activePageIndex * SidebarStepDip;
   }
   SyncAllPillSwitchesImmediate();
  }

  public void SetDuetTrackActive(bool hasDuetAgents) {
   if (currentTrackHasDuetAgents == hasDuetAgents) return;
   currentTrackHasDuetAgents = hasDuetAgents;
   UpdateAdaptiveWidthOrientationState(IsOpen);
  }

  bool IsAdaptiveWidthPausedByDuet() {
   return currentOrientation != LyricsOrientation.Vertical &&
    currentTrackHasDuetAgents &&
    duetAlignmentSwitch != null &&
    duetAlignmentSwitch.IsChecked == true;
  }

  bool IsAdaptiveWidthDisabled() {
   return currentOrientation == LyricsOrientation.Vertical || IsAdaptiveWidthPausedByDuet();
  }

  void UpdateAdaptiveWidthOrientationState(bool animateSwitch) {
   if (adaptiveWidthSwitch == null) return;
   bool isVertical = currentOrientation == LyricsOrientation.Vertical;
   bool pausedByDuet = IsAdaptiveWidthPausedByDuet();
   bool disabled = isVertical || pausedByDuet;
   bool targetChecked = disabled ? false : rememberedHorizontalAdaptiveWidth;
   if (adaptiveWidthSwitch.IsChecked != targetChecked) {
    bool prevSuppress = suppressingSwitchAppearanceNotify;
    bool prevApplying = applyingAppearance;
    suppressingSwitchAppearanceNotify = true;
    if (!animateSwitch) applyingAppearance = true;
    try {
     adaptiveWidthSwitch.IsChecked = targetChecked;
    } finally {
     applyingAppearance = prevApplying;
     suppressingSwitchAppearanceNotify = prevSuppress;
    }
   }
   if (disabled) {
    string reason = isVertical ? AdaptiveWidthVerticalSubtitle : AdaptiveWidthDuetSubtitle;
    adaptiveWidthSwitch.IsEnabled = false;
    if (adaptiveWidthLabels != null) adaptiveWidthLabels.Opacity = 0.48;
    if (adaptiveWidthCell != null) adaptiveWidthCell.ToolTip = reason;
    if (adaptiveWidthSubtitleText != null) adaptiveWidthSubtitleText.Text = reason;
   } else {
    adaptiveWidthSwitch.IsEnabled = true;
    if (adaptiveWidthLabels != null) adaptiveWidthLabels.Opacity = 1.0;
    if (adaptiveWidthCell != null) adaptiveWidthCell.ToolTip = null;
    if (adaptiveWidthSubtitleText != null) adaptiveWidthSubtitleText.Text = AdaptiveWidthDefaultSubtitle;
   }
  }

  CheckBox AddCompactSwitchCell(Grid grid, int row, int column, string title, string subtitle, bool defaultValue, string accessibleName) {
   DockPanel ignoredCell;
   StackPanel ignoredLabels;
   TextBlock ignoredSubtitle;
   return AddCompactSwitchCell(grid, row, column, title, subtitle, defaultValue, accessibleName, out ignoredCell, out ignoredLabels, out ignoredSubtitle);
  }

  CheckBox AddCompactSwitchCell(Grid grid, int row, int column, string title, string subtitle, bool defaultValue, string accessibleName, out DockPanel cell, out StackPanel labels, out TextBlock subtitleBlock) {
   cell = new DockPanel { LastChildFill = true };
   CheckBox sw = CreatePillSwitch(defaultValue, accessibleName);
   sw.Checked += (s, e) => RaiseAppearanceChanged();
   sw.Unchecked += (s, e) => RaiseAppearanceChanged();
   DockPanel.SetDock(sw, Dock.Right);
   cell.Children.Add(sw);

   labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
   labels.Children.Add(new TextBlock { Text = title, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = InkBrush });
   subtitleBlock = new TextBlock { Text = subtitle, FontSize = 11, Foreground = BodyGrayBrush };
   labels.Children.Add(subtitleBlock);
   cell.Children.Add(labels);

   Grid.SetRow(cell, row);
   Grid.SetColumn(cell, column);
   grid.Children.Add(cell);
   return sw;
  }

  CheckBox AddFullSwitchRow(Panel parent, string title, string subtitle, bool defaultValue, string accessibleName, bool addBottomSpacing) {
   DockPanel row = new DockPanel {
    LastChildFill = true,
    Margin = addBottomSpacing ? new Thickness(0, 0, 0, 12) : new Thickness(0)
   };
   CheckBox sw = CreatePillSwitch(defaultValue, accessibleName);
   sw.Checked += (s, e) => RaiseAppearanceChanged();
   sw.Unchecked += (s, e) => RaiseAppearanceChanged();
   DockPanel.SetDock(sw, Dock.Right);
   row.Children.Add(sw);

   StackPanel labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
   labels.Children.Add(new TextBlock { Text = title, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = InkBrush });
   labels.Children.Add(new TextBlock { Text = subtitle, FontSize = 11.5, Foreground = BodyGrayBrush, TextWrapping = TextWrapping.Wrap });
   row.Children.Add(labels);

   parent.Children.Add(row);
   return sw;
  }

  CheckBox CreatePillSwitch(bool value, string accessibleName) {
   CheckBox sw = new CheckBox {
    IsChecked = value,
    VerticalAlignment = VerticalAlignment.Center,
    Cursor = Cursors.Hand,
    Style = CreateBevelPillSwitchStyle()
   };
   AutomationProperties.SetName(sw, accessibleName);
   pillSwitches.Add(sw);
   sw.Loaded += (s, e) => SyncPillSwitchVisual(sw, false);
   sw.Checked += (s, e) => SyncPillSwitchVisual(sw, !applyingAppearance);
   sw.Unchecked += (s, e) => SyncPillSwitchVisual(sw, !applyingAppearance);
   return sw;
  }

  static bool EnsurePillSwitchParts(CheckBox sw, out Border track, out SolidColorBrush trackBrush, out TranslateTransform thumbTranslate) {
   track = null;
   trackBrush = null;
   thumbTranslate = null;
   if (sw == null) return false;
   if (sw.Template == null) return false;
   track = sw.Template.FindName("track", sw) as Border;
   if (track == null) {
    sw.ApplyTemplate();
    track = sw.Template.FindName("track", sw) as Border;
   }
   Border thumb = sw.Template.FindName("thumb", sw) as Border;
   if (track == null || thumb == null) return false;

   trackBrush = track.Background as SolidColorBrush;
   if (trackBrush == null || trackBrush.IsFrozen) {
    Color c = trackBrush != null ? trackBrush.Color : SwitchOffTrackColor;
    trackBrush = new SolidColorBrush(c);
    track.Background = trackBrush;
   }

   thumbTranslate = thumb.RenderTransform as TranslateTransform;
   if (thumbTranslate == null || thumbTranslate.IsFrozen) {
    thumbTranslate = new TranslateTransform();
    thumb.RenderTransform = thumbTranslate;
   }
   return true;
  }

  void SyncPillSwitchVisual(CheckBox sw, bool animate) {
   if (sw == null) return;
   Border track;
   SolidColorBrush trackBrush;
   TranslateTransform thumbTranslate;
   if (!EnsurePillSwitchParts(sw, out track, out trackBrush, out thumbTranslate)) return;

   bool isOn = sw.IsChecked == true;
   double targetX = isOn ? SwitchThumbOnX : 0.0;
   Color targetColor = isOn ? SwitchOnTrackColor : SwitchOffTrackColor;

   if (animate && !applyingAppearance && SystemParameters.ClientAreaAnimation && settingsWindow != null && settingsWindow.IsVisible) {
    var xAnim = new DoubleAnimation {
     To = targetX,
     Duration = SwitchThumbSlideDuration,
     EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = SwitchThumbBackAmplitude }
    };
    Timeline.SetDesiredFrameRate(xAnim, 120);
    thumbTranslate.BeginAnimation(TranslateTransform.XProperty, xAnim, HandoffBehavior.SnapshotAndReplace);

    var colorAnim = new ColorAnimation {
     To = targetColor,
     Duration = SwitchTrackColorDuration,
     EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
    };
    Timeline.SetDesiredFrameRate(colorAnim, 120);
    trackBrush.BeginAnimation(SolidColorBrush.ColorProperty, colorAnim, HandoffBehavior.SnapshotAndReplace);
   } else {
    thumbTranslate.BeginAnimation(TranslateTransform.XProperty, null);
    thumbTranslate.X = targetX;
    trackBrush.BeginAnimation(SolidColorBrush.ColorProperty, null);
    trackBrush.Color = targetColor;
   }
  }

  void SyncAllPillSwitchesImmediate() {
   for (int i = 0; i < pillSwitches.Count; i++) {
    SyncPillSwitchVisual(pillSwitches[i], false);
   }
  }

  CheckBox CreateCheckboxControl(string label, bool value, string accessibleName) {
   CheckBox check = new CheckBox {
    Content = label,
    IsChecked = value,
    Foreground = InkBrush,
    FontSize = 12.5,
    FontWeight = FontWeights.SemiBold,
    VerticalAlignment = VerticalAlignment.Center,
    Cursor = Cursors.Hand,
    Style = CreateBevelCheckboxStyle()
   };
   AutomationProperties.SetName(check, accessibleName);
   return check;
  }

  ComboBox CreateInlineComboBox(Grid parent, int column, string label, IEnumerable<string> items, string accessibleName, double labelWidth) {
   Grid cell = new Grid();
   cell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(labelWidth) });
   cell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
   cell.Children.Add(MakeCardLabel(label, new Thickness(0)));
   ComboBox combo = new ComboBox {
    ItemsSource = items,
    SelectedIndex = 0,
    Height = 30,
    Style = CreateBevelComboBoxStyle(),
    ItemContainerStyle = CreateBevelComboBoxItemStyle()
   };
   AutomationProperties.SetName(combo, accessibleName);
   Grid.SetColumn(combo, 1);
   cell.Children.Add(combo);
   combo.SelectionChanged += (s, e) => RaiseAppearanceChanged();
   Grid.SetColumn(cell, column);
   parent.Children.Add(cell);
   return combo;
  }

  ColorField CreateColorFieldCell(Grid grid, int row, int column, string label, string value, string accessibleName, CheckBox headerCheck) {
   StackPanel cell = new StackPanel();
   if (headerCheck != null) {
    headerCheck.Margin = new Thickness(0, 0, 0, 5);
    cell.Children.Add(headerCheck);
   } else {
    cell.Children.Add(new TextBlock {
     Text = label,
     Foreground = InkBrush,
     FontSize = 12.5,
     FontWeight = FontWeights.SemiBold,
     Margin = new Thickness(0, 0, 0, 5)
    });
   }

   Grid inputRow = new Grid();
   inputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
   inputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
   inputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

   TextBox box = new TextBox {
    Height = 28,
    Padding = new Thickness(8, 3, 8, 3),
    MaxLength = 9,
    VerticalContentAlignment = VerticalAlignment.Center,
    Style = CreateBevelTextBoxStyle()
   };
   Border swatch = new Border {
    Width = 22,
    Height = 22,
    Margin = new Thickness(6, 0, 0, 0),
    VerticalAlignment = VerticalAlignment.Center,
    BorderBrush = SubtleBorderBrush,
    BorderThickness = new Thickness(1),
    CornerRadius = new CornerRadius(11)
   };
   AutomationProperties.SetName(box, accessibleName);
   Grid.SetColumn(box, 0);
   inputRow.Children.Add(box);
   AutomationProperties.SetName(swatch, "当前" + label);
   Grid.SetColumn(swatch, 1);
   inputRow.Children.Add(swatch);

   Button picker = MakeSecondaryPillButton("选色", "选择" + label, null);
   picker.Height = 28;
   picker.Padding = new Thickness(10, 0, 10, 0);
   picker.Margin = new Thickness(6, 0, 0, 0);
   Grid.SetColumn(picker, 2);
   inputRow.Children.Add(picker);
   cell.Children.Add(inputRow);

   Grid.SetRow(cell, row);
   Grid.SetColumn(cell, column);
   grid.Children.Add(cell);

   var field = new ColorField { Label = label, Box = box, Swatch = swatch, PickerButton = picker, DefaultHex = value };
   ApplyColor(field, value);
   box.TextChanged += (s, e) => CommitColorEdit(field, false);
   box.LostKeyboardFocus += (s, e) => CommitColorEdit(field, true);
   picker.Click += (s, e) => PickColor(field, picker);
   return field;
  }

  void CommitColorEdit(ColorField field, bool finished) {
   if (applyingAppearance || field.Box.Text == field.Hex) return;
   string hex = field.Box.Text.Trim();
   Color color;
   bool hasHexPrefix = hex.StartsWith("#", StringComparison.Ordinal);
   bool rgb = hex.Length == 7 && (finished || field.Hex.Length != 9 || !field.Box.IsKeyboardFocusWithin);
   if (hasHexPrefix && (rgb || hex.Length == 9 || (finished && (hex.Length == 4 || hex.Length == 5))) && TryReadColor(hex, out color)) {
    SetColor(field, hex, color);
    SyncColorPresetSelection();
    RaiseAppearanceChanged();
   } else if (finished) {
    field.Box.Text = field.Hex;
   }
  }

  void PickColor(ColorField field, Button picker) {
   if (colorDialogOpen) return;
   HwndSource source = PresentationSource.FromVisual(picker) as HwndSource;
   if (source == null && AnchorTarget != null) source = PresentationSource.FromVisual(AnchorTarget) as HwndSource;
   if (source == null) source = PresentationSource.FromVisual(this) as HwndSource;
   if (source == null || source.Handle == IntPtr.Zero) return;

   var owner = new ColorDialogOwner(source.Handle);
   Color current = field.Color;
   var initial = DrawingColor.FromArgb(current.R, current.G, current.B);
   colorDialogOpen = true;
   try {
    DrawingColor? selection = null;
    int[] updatedCustom = customColors;
    var customChoose = CustomColorDialogPicker;
    if (customChoose != null) {
     var resultTuple = customChoose(owner, initial, LyricsDisplaySettings.NormalizeCustomColors(customColors));
     selection = resultTuple == null ? null : resultTuple.Item1;
     updatedCustom = resultTuple == null ? customColors : resultTuple.Item2;
    } else if (ColorDialogPicker != null) {
     selection = ColorDialogPicker(owner, initial);
    } else {
     selection = ShowColorDialog(owner, initial, customColors, "选择" + field.Label, out updatedCustom);
    }
    int[] normalizedUpdated = LyricsDisplaySettings.NormalizeCustomColors(updatedCustom);
    bool customChanged = !LyricsDisplaySettings.CustomColorsEqual(customColors, normalizedUpdated);
    if (customChanged) customColors = normalizedUpdated;
    bool colorChanged = false;
    if (selection.HasValue) {
     var rgb = selection.Value;
     if (rgb.R != current.R || rgb.G != current.G || rgb.B != current.B) {
      Color color = Color.FromArgb(current.A, rgb.R, rgb.G, rgb.B);
      SetColor(field, FormatPickedHex(field.Hex, color), color);
      field.Box.Text = field.Hex;
      colorChanged = true;
     }
    }
    if (colorChanged) SyncColorPresetSelection();
    if (colorChanged || customChanged) RaiseAppearanceChanged();
   } finally {
    colorDialogOpen = false;
    if (picker.IsVisible && picker.IsEnabled) picker.Focus();
   }
  }

  static DrawingColor? ShowColorDialog(Forms.IWin32Window owner, DrawingColor initial, int[] existingCustomColors, string title, out int[] updatedCustomColors) {
   Color wpfInitial = Color.FromRgb(initial.R, initial.G, initial.B);
   var dialog = new LyricsColorPickerDialog(wpfInitial, existingCustomColors, title);
   if (owner != null && owner.Handle != IntPtr.Zero) {
    dialog.SetOwnerAndPosition(owner.Handle);
   }
   bool? result = dialog.ShowDialog();
   updatedCustomColors = LyricsDisplaySettings.NormalizeCustomColors(dialog.GetUpdatedCustomColors());
   if (result == true) {
    Color picked = dialog.SelectedColor;
    return DrawingColor.FromArgb(picked.R, picked.G, picked.B);
   }
   return null;
  }

  void OnCompatColorPresetChanged() {
   if (applyingAppearance || syncingColorPreset) return;
   LyricsColorPreset preset = LyricsColorPresets.FindByName(compatColorPresetCombo.SelectedItem as string);
   if (preset == null) return;
   ApplyPresetImmediate(preset);
  }

  void SyncColorPresetSelection() {
   string matched = LyricsColorPresets.MatchPresetName(
    highlightStartColor.Hex,
    highlightEndColor.Hex,
    foregroundColor.Hex,
    strokeColor.Hex);
   syncingColorPreset = true;
   try {
    SelectItem(compatColorPresetCombo, matched);
    activePresetBadgeText.Text = "当前：" + matched;
    for (int i = 0; i < presetCards.Count; i++) {
     PresetCardRef item = presetCards[i];
     bool isMatch = string.Equals(item.Preset.Name, matched, StringComparison.OrdinalIgnoreCase);
     item.Card.BorderBrush = isMatch ? CharcoalBrush : Brushes.Transparent;
     item.Title.FontWeight = isMatch ? FontWeights.SemiBold : FontWeights.Normal;
     item.ActiveDot.Visibility = isMatch ? Visibility.Visible : Visibility.Collapsed;
    }
   } finally {
    syncingColorPreset = false;
   }
  }

  void UpdateStrokeFieldState() {
   bool enabled = strokeCheckBox.IsChecked == true;
   strokeColor.Box.IsEnabled = enabled;
   strokeColor.PickerButton.IsEnabled = enabled;
   strokeColor.Swatch.Opacity = enabled ? 1.0 : 0.4;
  }

  static void ApplyColor(ColorField field, string value) {
   if (field.Hex == value && field.Box.Text == value) return;
   Color color;
   if (!TryReadColor(value, out color)) {
    value = field.DefaultHex;
    TryReadColor(value, out color);
   }
   SetColor(field, value, color);
   field.Box.Text = value;
  }

  static void SetColor(ColorField field, string hex, Color color) {
   field.Hex = hex;
   field.Color = color;
   field.Swatch.Background = new SolidColorBrush(color);
   field.Swatch.ToolTip = hex;
  }

  static string FormatPickedHex(string original, Color color) {
   original = original.Trim();
   bool isHex = original.StartsWith("#", StringComparison.Ordinal);
   bool hasAlpha = color.A != 255 || (isHex && (original.Length == 5 || original.Length == 9));
   if (isHex && (original.Length == 4 || original.Length == 5) && color.R % 17 == 0 && color.G % 17 == 0 && color.B % 17 == 0) {
    return "#" + (hasAlpha ? (color.A / 17).ToString("X1") : "") + (color.R / 17).ToString("X1") + (color.G / 17).ToString("X1") + (color.B / 17).ToString("X1");
   }
   return "#" + (hasAlpha ? color.A.ToString("X2") : "") + color.R.ToString("X2") + color.G.ToString("X2") + color.B.ToString("X2");
  }

  Button MakePrimaryPillButton(string content, string name, Action action) {
   Button button = new Button {
    Content = content,
    ToolTip = name,
    Height = 32,
    Padding = new Thickness(14, 0, 14, 0),
    FontSize = 12.5,
    FontWeight = FontWeights.SemiBold,
    Cursor = Cursors.Hand,
    Style = CreatePrimaryPillButtonStyle()
   };
   AutomationProperties.SetName(button, name);
   if (action != null) button.Click += (s, e) => action();
   return button;
  }

  Button MakeSecondaryPillButton(string content, string name, Action action) {
   Button button = new Button {
    Content = content,
    ToolTip = name,
    Height = 32,
    Padding = new Thickness(12, 0, 12, 0),
    FontSize = 12.5,
    Cursor = Cursors.Hand,
    Style = CreateSecondaryPillButtonStyle()
   };
   AutomationProperties.SetName(button, name);
   if (action != null) button.Click += (s, e) => action();
   return button;
  }

  // --- Bevel Control Styles ---

  static Style CreateCircularCloseButtonStyle() {
   Style style = new Style(typeof(Button));
   style.Setters.Add(new Setter(Control.BackgroundProperty, CloudCardBrush));
   style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));

   ControlTemplate tpl = new ControlTemplate(typeof(Button));
   FrameworkElementFactory border = new FrameworkElementFactory(typeof(Border));
   border.Name = "bd";
   border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
   border.SetValue(Border.CornerRadiusProperty, new CornerRadius(15));
   FrameworkElementFactory presenter = new FrameworkElementFactory(typeof(ContentPresenter));
   presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
   presenter.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
   border.AppendChild(presenter);
   tpl.VisualTree = border;

   Trigger hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
   hover.Setters.Add(new Setter(Border.BackgroundProperty, SoftHoverBrush, "bd"));
   tpl.Triggers.Add(hover);

   style.Setters.Add(new Setter(Control.TemplateProperty, tpl));
   return style;
  }

  static Style CreateSidebarPillStyle() {
   Style style = new Style(typeof(Button));
   style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
   style.Setters.Add(new Setter(Control.ForegroundProperty, BodyGrayBrush));
   style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));

   ControlTemplate tpl = new ControlTemplate(typeof(Button));
   FrameworkElementFactory border = new FrameworkElementFactory(typeof(Border));
   border.Name = "pill";
   border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
   border.SetValue(Border.CornerRadiusProperty, new CornerRadius(19));
   border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
   FrameworkElementFactory presenter = new FrameworkElementFactory(typeof(ContentPresenter));
   presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty, new TemplateBindingExtension(Control.HorizontalContentAlignmentProperty));
   presenter.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
   border.AppendChild(presenter);
   tpl.VisualTree = border;

   MultiTrigger hoverInactive = new MultiTrigger();
   hoverInactive.Conditions.Add(new System.Windows.Condition(UIElement.IsMouseOverProperty, true));
   hoverInactive.Conditions.Add(new System.Windows.Condition(FrameworkElement.TagProperty, null));
   hoverInactive.Setters.Add(new Setter(Border.BackgroundProperty, CloudCardBrush, "pill"));
   tpl.Triggers.Add(hoverInactive);

   style.Setters.Add(new Setter(Control.TemplateProperty, tpl));
   return style;
  }

  static Style CreateSegmentPillStyle() {
   Style style = new Style(typeof(Button));
   style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
   style.Setters.Add(new Setter(Control.ForegroundProperty, BodyGrayBrush));
   style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));

   ControlTemplate tpl = new ControlTemplate(typeof(Button));
   FrameworkElementFactory border = new FrameworkElementFactory(typeof(Border));
   border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
   border.SetValue(Border.CornerRadiusProperty, new CornerRadius(14));
   FrameworkElementFactory presenter = new FrameworkElementFactory(typeof(ContentPresenter));
   presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
   presenter.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
   border.AppendChild(presenter);
   tpl.VisualTree = border;

   style.Setters.Add(new Setter(Control.TemplateProperty, tpl));
   return style;
  }

  static Style CreatePrimaryPillButtonStyle() {
   Style style = new Style(typeof(Button));
   style.Setters.Add(new Setter(Control.BackgroundProperty, CharcoalBrush));
   style.Setters.Add(new Setter(Control.ForegroundProperty, CloudCardBrush));
   style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));

   ControlTemplate tpl = new ControlTemplate(typeof(Button));
   FrameworkElementFactory border = new FrameworkElementFactory(typeof(Border));
   border.Name = "bd";
   border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
   border.SetValue(Border.CornerRadiusProperty, new CornerRadius(16));
   border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
   FrameworkElementFactory presenter = new FrameworkElementFactory(typeof(ContentPresenter));
   presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
   presenter.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
   border.AppendChild(presenter);
   tpl.VisualTree = border;

   Trigger hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
   hover.Setters.Add(new Setter(Border.BackgroundProperty, CharcoalHoverBrush, "bd"));
   tpl.Triggers.Add(hover);

   Trigger disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
   disabled.Setters.Add(new Setter(Border.BackgroundProperty, PrimaryDisabledBgBrush, "bd"));
   disabled.Setters.Add(new Setter(Control.ForegroundProperty, PrimaryDisabledFgBrush));
   tpl.Triggers.Add(disabled);

   style.Setters.Add(new Setter(Control.TemplateProperty, tpl));
   return style;
  }

  static Style CreateSecondaryPillButtonStyle() {
   Style style = new Style(typeof(Button));
   style.Setters.Add(new Setter(Control.BackgroundProperty, PaperWhiteBrush));
   style.Setters.Add(new Setter(Control.ForegroundProperty, InkBrush));
   style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));

   ControlTemplate tpl = new ControlTemplate(typeof(Button));
   FrameworkElementFactory border = new FrameworkElementFactory(typeof(Border));
   border.Name = "bd";
   border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
   border.SetValue(Border.CornerRadiusProperty, new CornerRadius(14));
   border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
   FrameworkElementFactory presenter = new FrameworkElementFactory(typeof(ContentPresenter));
   presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
   presenter.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
   border.AppendChild(presenter);
   tpl.VisualTree = border;

   Trigger hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
   hover.Setters.Add(new Setter(Border.BackgroundProperty, SoftHoverBrush, "bd"));
   tpl.Triggers.Add(hover);

   Trigger disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
   disabled.Setters.Add(new Setter(UIElement.OpacityProperty, 0.48, "bd"));
   tpl.Triggers.Add(disabled);

   style.Setters.Add(new Setter(Control.TemplateProperty, tpl));
   return style;
  }

  static Style CreateBevelPillSwitchStyle() {
   Style style = new Style(typeof(CheckBox));
   style.Setters.Add(new Setter(FrameworkElement.FocusVisualStyleProperty, null));
   ControlTemplate tpl = new ControlTemplate(typeof(CheckBox));

   FrameworkElementFactory track = new FrameworkElementFactory(typeof(Border));
   track.Name = "track";
   track.SetValue(FrameworkElement.WidthProperty, 40.0);
   track.SetValue(FrameworkElement.HeightProperty, 22.0);
   track.SetValue(Border.CornerRadiusProperty, new CornerRadius(11));
   track.SetValue(Border.BackgroundProperty, new SolidColorBrush(SwitchOffTrackColor));

   FrameworkElementFactory thumb = new FrameworkElementFactory(typeof(Border));
   thumb.Name = "thumb";
   thumb.SetValue(FrameworkElement.WidthProperty, 16.0);
   thumb.SetValue(FrameworkElement.HeightProperty, 16.0);
   thumb.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
   thumb.SetValue(Border.BackgroundProperty, PaperWhiteBrush);
   thumb.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left);
   thumb.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
   thumb.SetValue(FrameworkElement.MarginProperty, new Thickness(3, 0, 0, 0));
   thumb.SetValue(UIElement.RenderTransformProperty, new TranslateTransform(0, 0));
   track.AppendChild(thumb);

   tpl.VisualTree = track;

   Trigger disabledTrigger = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
   disabledTrigger.Setters.Add(new Setter(UIElement.OpacityProperty, 0.5, "track"));
   tpl.Triggers.Add(disabledTrigger);

   style.Setters.Add(new Setter(Control.TemplateProperty, tpl));
   return style;
  }

  static Style CreateBevelCheckboxStyle() {
   Style style = new Style(typeof(CheckBox));
   ControlTemplate tpl = new ControlTemplate(typeof(CheckBox));

   FrameworkElementFactory stack = new FrameworkElementFactory(typeof(StackPanel));
   stack.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
   stack.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);

   FrameworkElementFactory box = new FrameworkElementFactory(typeof(Border));
   box.Name = "box";
   box.SetValue(FrameworkElement.WidthProperty, 16.0);
   box.SetValue(FrameworkElement.HeightProperty, 16.0);
   box.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
   box.SetValue(Border.BackgroundProperty, PaperWhiteBrush);
   box.SetValue(Border.BorderBrushProperty, SwitchOffTrackBrush);
   box.SetValue(Border.BorderThicknessProperty, new Thickness(1.5));
   box.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);

   FrameworkElementFactory checkMark = new FrameworkElementFactory(typeof(System.Windows.Shapes.Path));
   checkMark.Name = "checkMark";
   checkMark.SetValue(System.Windows.Shapes.Path.DataProperty, Geometry.Parse("M 3,8 L 6.5,11.5 L 12.5,4.5"));
   checkMark.SetValue(Shape.StrokeProperty, PaperWhiteBrush);
   checkMark.SetValue(Shape.StrokeThicknessProperty, 1.8);
   checkMark.SetValue(Shape.StrokeStartLineCapProperty, PenLineCap.Round);
   checkMark.SetValue(Shape.StrokeEndLineCapProperty, PenLineCap.Round);
   checkMark.SetValue(UIElement.VisibilityProperty, Visibility.Collapsed);
   box.AppendChild(checkMark);
   stack.AppendChild(box);

   FrameworkElementFactory content = new FrameworkElementFactory(typeof(ContentPresenter));
   content.SetValue(FrameworkElement.MarginProperty, new Thickness(6, 0, 0, 0));
   content.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
   stack.AppendChild(content);

   tpl.VisualTree = stack;

   Trigger checkedTrigger = new Trigger { Property = ToggleButton.IsCheckedProperty, Value = true };
   checkedTrigger.Setters.Add(new Setter(Border.BackgroundProperty, CharcoalBrush, "box"));
   checkedTrigger.Setters.Add(new Setter(Border.BorderBrushProperty, CharcoalBrush, "box"));
   checkedTrigger.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Visible, "checkMark"));
   tpl.Triggers.Add(checkedTrigger);

   style.Setters.Add(new Setter(Control.TemplateProperty, tpl));
   return style;
  }

  static Style CreateBevelSliderStyle() {
   Style style = new Style(typeof(Slider));
   style.Setters.Add(new Setter(Control.ForegroundProperty, CharcoalBrush));
   style.Setters.Add(new Setter(FrameworkElement.HeightProperty, 20.0));
   style.Setters.Add(new Setter(FrameworkElement.FocusVisualStyleProperty, null));
   style.Setters.Add(new Setter(FrameworkElement.CursorProperty, Cursors.Hand));
   style.Setters.Add(new Setter(UIElement.SnapsToDevicePixelsProperty, true));

   const string sliderTemplateXaml =
    "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'" +
    " xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='Slider'>" +
    "<Grid x:Name='root' VerticalAlignment='Center' Height='20'>" +
    " <Border Height='6' VerticalAlignment='Center' CornerRadius='3' Background='#D8DFEC'/>" +
    " <Track x:Name='PART_Track' VerticalAlignment='Center'>" +
    "  <Track.DecreaseRepeatButton>" +
    "   <RepeatButton Command='Slider.DecreaseLarge' Focusable='False'>" +
    "    <RepeatButton.Template>" +
    "     <ControlTemplate TargetType='RepeatButton'>" +
    "      <Grid Background='Transparent' Height='20'>" +
    "       <Border Height='6' VerticalAlignment='Center' CornerRadius='3,0,0,3' Background='#1F2025'/>" +
    "      </Grid>" +
    "     </ControlTemplate>" +
    "    </RepeatButton.Template>" +
    "   </RepeatButton>" +
    "  </Track.DecreaseRepeatButton>" +
    "  <Track.IncreaseRepeatButton>" +
    "   <RepeatButton Command='Slider.IncreaseLarge' Focusable='False'>" +
    "    <RepeatButton.Template>" +
    "     <ControlTemplate TargetType='RepeatButton'>" +
    "      <Border Background='Transparent' Height='20'/>" +
    "     </ControlTemplate>" +
    "    </RepeatButton.Template>" +
    "   </RepeatButton>" +
    "  </Track.IncreaseRepeatButton>" +
    "  <Track.Thumb>" +
    "   <Thumb Width='16' Height='16' Cursor='Hand'>" +
    "    <Thumb.Template>" +
    "     <ControlTemplate TargetType='Thumb'>" +
    "      <Border x:Name='thumbCircle' CornerRadius='8' Background='#FFFFFF' BorderBrush='#261F2025' BorderThickness='1'>" +
    "       <Border.Effect>" +
    "        <DropShadowEffect Color='Black' BlurRadius='5' ShadowDepth='1' Direction='270' Opacity='0.22'/>" +
    "       </Border.Effect>" +
    "      </Border>" +
    "      <ControlTemplate.Triggers>" +
    "       <Trigger Property='IsMouseOver' Value='True'>" +
    "        <Setter TargetName='thumbCircle' Property='BorderBrush' Value='#1F2025'/>" +
    "       </Trigger>" +
    "      </ControlTemplate.Triggers>" +
    "     </ControlTemplate>" +
    "    </Thumb.Template>" +
    "   </Thumb>" +
    "  </Track.Thumb>" +
    " </Track>" +
    "</Grid>" +
    "<ControlTemplate.Triggers>" +
    " <Trigger Property='IsEnabled' Value='False'>" +
    "  <Setter TargetName='root' Property='Opacity' Value='0.48'/>" +
    " </Trigger>" +
    "</ControlTemplate.Triggers>" +
    "</ControlTemplate>";

   ControlTemplate tpl = (ControlTemplate)System.Windows.Markup.XamlReader.Parse(sliderTemplateXaml);
   style.Setters.Add(new Setter(Control.TemplateProperty, tpl));
   return style;
  }

  static Style CreateBevelTextBoxStyle() {
   Style style = new Style(typeof(TextBox));
   style.Setters.Add(new Setter(Control.BackgroundProperty, PaperWhiteBrush));
   style.Setters.Add(new Setter(Control.ForegroundProperty, InkBrush));
   style.Setters.Add(new Setter(Control.BorderBrushProperty, SubtleBorderBrush));
   style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
   style.Setters.Add(new Setter(TextBoxBase.SelectionBrushProperty, MetricBlueBrush));
   style.Setters.Add(new Setter(TextBoxBase.SelectionTextBrushProperty, PaperWhiteBrush));
   style.Setters.Add(new Setter(UIElement.SnapsToDevicePixelsProperty, true));

   ControlTemplate tpl = new ControlTemplate(typeof(TextBox));
   FrameworkElementFactory bd = new FrameworkElementFactory(typeof(Border));
   bd.Name = "bd";
   bd.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
   bd.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
   bd.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
   bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(10));
   bd.SetValue(UIElement.SnapsToDevicePixelsProperty, true);

   FrameworkElementFactory host = new FrameworkElementFactory(typeof(ScrollViewer));
   host.Name = "PART_ContentHost";
   host.SetValue(UIElement.FocusableProperty, false);
   host.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Hidden);
   host.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Hidden);
   host.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
   bd.AppendChild(host);
   tpl.VisualTree = bd;

   Trigger focus = new Trigger { Property = UIElement.IsKeyboardFocusWithinProperty, Value = true };
   focus.Setters.Add(new Setter(Border.BorderBrushProperty, MetricBlueBrush, "bd"));
   tpl.Triggers.Add(focus);

   Trigger disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
   disabled.Setters.Add(new Setter(UIElement.OpacityProperty, 0.55, "bd"));
   tpl.Triggers.Add(disabled);

   style.Setters.Add(new Setter(Control.TemplateProperty, tpl));
   return style;
  }

  static Style CreateBevelComboBoxStyle() {
   Style style = new Style(typeof(ComboBox));
   style.Setters.Add(new Setter(Control.BackgroundProperty, PaperWhiteBrush));
   style.Setters.Add(new Setter(Control.ForegroundProperty, InkBrush));
   style.Setters.Add(new Setter(Control.BorderBrushProperty, SubtleBorderBrush));
   style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
   style.Setters.Add(new Setter(Control.FontSizeProperty, 12.5));
   style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(12, 0, 28, 0)));
   style.Setters.Add(new Setter(Control.VerticalContentAlignmentProperty, VerticalAlignment.Center));
   style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Left));
   style.Setters.Add(new Setter(FrameworkElement.HeightProperty, 30.0));
   style.Setters.Add(new Setter(FrameworkElement.CursorProperty, Cursors.Hand));
   style.Setters.Add(new Setter(FrameworkElement.FocusVisualStyleProperty, null));
   style.Setters.Add(new Setter(FrameworkElement.SnapsToDevicePixelsProperty, true));
   style.Setters.Add(new Setter(ScrollViewer.CanContentScrollProperty, true));

   // Full pill trigger (CornerRadius = 15, height = 30) with clean vector chevron
   ControlTemplate toggleTpl = new ControlTemplate(typeof(ToggleButton));
   FrameworkElementFactory chrome = new FrameworkElementFactory(typeof(Border));
   chrome.Name = "chrome";
   chrome.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
   chrome.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
   chrome.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
   chrome.SetValue(Border.CornerRadiusProperty, new CornerRadius(15));
   chrome.SetValue(FrameworkElement.SnapsToDevicePixelsProperty, true);

   FrameworkElementFactory chromeGrid = new FrameworkElementFactory(typeof(Grid));
   FrameworkElementFactory leftCol = new FrameworkElementFactory(typeof(ColumnDefinition));
   leftCol.SetValue(ColumnDefinition.WidthProperty, new GridLength(1, GridUnitType.Star));
   FrameworkElementFactory rightCol = new FrameworkElementFactory(typeof(ColumnDefinition));
   rightCol.SetValue(ColumnDefinition.WidthProperty, new GridLength(28));
   chromeGrid.AppendChild(leftCol);
   chromeGrid.AppendChild(rightCol);

   Geometry chevronGeo = Geometry.Parse("M 0,0 L 4,4 L 8,0");
   chevronGeo.Freeze();
   FrameworkElementFactory arrow = new FrameworkElementFactory(typeof(System.Windows.Shapes.Path));
   arrow.Name = "arrow";
   arrow.SetValue(Grid.ColumnProperty, 1);
   arrow.SetValue(System.Windows.Shapes.Path.DataProperty, chevronGeo);
   arrow.SetValue(Shape.StrokeProperty, BodyGrayBrush);
   arrow.SetValue(Shape.StrokeThicknessProperty, 1.6);
   arrow.SetValue(Shape.StrokeStartLineCapProperty, PenLineCap.Round);
   arrow.SetValue(Shape.StrokeEndLineCapProperty, PenLineCap.Round);
   arrow.SetValue(Shape.StrokeLineJoinProperty, PenLineJoin.Round);
   arrow.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
   arrow.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
   chromeGrid.AppendChild(arrow);

   chrome.AppendChild(chromeGrid);
   toggleTpl.VisualTree = chrome;

   Trigger toggleHover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
   toggleHover.Setters.Add(new Setter(Shape.StrokeProperty, InkBrush, "arrow"));
   toggleTpl.Triggers.Add(toggleHover);

   Trigger toggleOpen = new Trigger { Property = ToggleButton.IsCheckedProperty, Value = true };
   toggleOpen.Setters.Add(new Setter(Shape.StrokeProperty, InkBrush, "arrow"));
   toggleTpl.Triggers.Add(toggleOpen);

   ControlTemplate tpl = new ControlTemplate(typeof(ComboBox));
   FrameworkElementFactory root = new FrameworkElementFactory(typeof(Grid));
   root.SetValue(FrameworkElement.SnapsToDevicePixelsProperty, true);

   FrameworkElementFactory toggleBtn = new FrameworkElementFactory(typeof(ToggleButton));
   toggleBtn.Name = "ToggleButton";
   toggleBtn.SetValue(Control.TemplateProperty, toggleTpl);
   toggleBtn.SetValue(UIElement.FocusableProperty, false);
   toggleBtn.SetValue(ButtonBase.ClickModeProperty, ClickMode.Press);
   toggleBtn.SetValue(Control.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
   toggleBtn.SetValue(Control.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
   toggleBtn.SetValue(Control.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
   Binding isDropDownBinding = new Binding("IsDropDownOpen");
   isDropDownBinding.Mode = BindingMode.TwoWay;
   isDropDownBinding.RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent);
   toggleBtn.SetBinding(ToggleButton.IsCheckedProperty, isDropDownBinding);
   root.AppendChild(toggleBtn);

   FrameworkElementFactory contentSite = new FrameworkElementFactory(typeof(ContentPresenter));
   contentSite.Name = "ContentSite";
   contentSite.SetValue(UIElement.IsHitTestVisibleProperty, false);
   contentSite.SetValue(UIElement.ClipToBoundsProperty, true);
   contentSite.SetValue(ContentPresenter.ContentProperty, new TemplateBindingExtension(ComboBox.SelectionBoxItemProperty));
   contentSite.SetValue(ContentPresenter.ContentTemplateProperty, new TemplateBindingExtension(ComboBox.SelectionBoxItemTemplateProperty));
   contentSite.SetValue(ContentPresenter.ContentTemplateSelectorProperty, new TemplateBindingExtension(ComboBox.ItemTemplateSelectorProperty));
   contentSite.SetValue(FrameworkElement.MarginProperty, new TemplateBindingExtension(Control.PaddingProperty));
   contentSite.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
   contentSite.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Stretch);
   root.AppendChild(contentSite);

   // Transparent rounded Popup hosting Paper White CornerRadius 14 dropdown menu with soft shadow
   FrameworkElementFactory popup = new FrameworkElementFactory(typeof(Popup));
   popup.Name = "Popup";
   popup.SetValue(Popup.PlacementProperty, PlacementMode.Bottom);
   popup.SetValue(Popup.HorizontalOffsetProperty, -8.0);
   popup.SetValue(Popup.VerticalOffsetProperty, 2.0);
   popup.SetValue(Popup.AllowsTransparencyProperty, true);
   popup.SetValue(UIElement.FocusableProperty, false);
   popup.SetValue(Popup.PopupAnimationProperty, PopupAnimation.Fade);
   popup.SetValue(Popup.IsOpenProperty, new TemplateBindingExtension(ComboBox.IsDropDownOpenProperty));

   FrameworkElementFactory dropDown = new FrameworkElementFactory(typeof(Grid));
   dropDown.Name = "DropDown";
   dropDown.SetValue(FrameworkElement.SnapsToDevicePixelsProperty, true);
   dropDown.SetValue(FrameworkElement.MarginProperty, new Thickness(8, 4, 8, 14));

   DropShadowEffect dropShadow = new DropShadowEffect {
    Color = Colors.Black,
    Opacity = 0.14,
    BlurRadius = 14,
    ShadowDepth = 3,
    Direction = 270
   };
   dropShadow.Freeze();

   FrameworkElementFactory dropDownBorder = new FrameworkElementFactory(typeof(Border));
   dropDownBorder.Name = "DropDownBorder";
   dropDownBorder.SetValue(Border.BackgroundProperty, PaperWhiteBrush);
   dropDownBorder.SetValue(Border.BorderBrushProperty, SubtleBorderBrush);
   dropDownBorder.SetValue(Border.BorderThicknessProperty, new Thickness(1));
   dropDownBorder.SetValue(Border.CornerRadiusProperty, new CornerRadius(14));
   dropDownBorder.SetValue(Border.PaddingProperty, new Thickness(4));
   dropDownBorder.SetValue(FrameworkElement.SnapsToDevicePixelsProperty, true);
   dropDownBorder.SetValue(UIElement.EffectProperty, dropShadow);
   Binding minWidthBinding = new Binding("ActualWidth");
   minWidthBinding.RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent);
   dropDownBorder.SetBinding(FrameworkElement.MinWidthProperty, minWidthBinding);
   dropDownBorder.SetValue(FrameworkElement.MaxHeightProperty, new TemplateBindingExtension(ComboBox.MaxDropDownHeightProperty));

   FrameworkElementFactory scrollViewer = new FrameworkElementFactory(typeof(ScrollViewer));
   scrollViewer.SetValue(FrameworkElement.MarginProperty, new Thickness(0));
   scrollViewer.SetValue(FrameworkElement.SnapsToDevicePixelsProperty, true);
   scrollViewer.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Auto);
   scrollViewer.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);

   FrameworkElementFactory itemsPanel = new FrameworkElementFactory(typeof(StackPanel));
   itemsPanel.SetValue(Panel.IsItemsHostProperty, true);
   itemsPanel.SetValue(KeyboardNavigation.DirectionalNavigationProperty, KeyboardNavigationMode.Contained);
   scrollViewer.AppendChild(itemsPanel);

   dropDownBorder.AppendChild(scrollViewer);
   dropDown.AppendChild(dropDownBorder);
   popup.AppendChild(dropDown);
   root.AppendChild(popup);

   tpl.VisualTree = root;

   Trigger hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
   hover.Setters.Add(new Setter(Control.BackgroundProperty, SoftHoverBrush, "ToggleButton"));
   tpl.Triggers.Add(hover);

   Trigger focus = new Trigger { Property = UIElement.IsKeyboardFocusWithinProperty, Value = true };
   focus.Setters.Add(new Setter(Control.BorderBrushProperty, MetricBlueBrush, "ToggleButton"));
   tpl.Triggers.Add(focus);

   Trigger open = new Trigger { Property = ComboBox.IsDropDownOpenProperty, Value = true };
   open.Setters.Add(new Setter(Control.BorderBrushProperty, MetricBlueBrush, "ToggleButton"));
   tpl.Triggers.Add(open);

   Trigger disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
   disabled.Setters.Add(new Setter(UIElement.OpacityProperty, 0.5, "ToggleButton"));
   disabled.Setters.Add(new Setter(UIElement.OpacityProperty, 0.5, "ContentSite"));
   tpl.Triggers.Add(disabled);

   style.Setters.Add(new Setter(Control.TemplateProperty, tpl));
   return style;
  }

  static Style CreateBevelComboBoxItemStyle() {
   Style style = new Style(typeof(ComboBoxItem));
   style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
   style.Setters.Add(new Setter(Control.ForegroundProperty, InkBrush));
   style.Setters.Add(new Setter(Control.FontSizeProperty, 12.5));
   style.Setters.Add(new Setter(Control.FontWeightProperty, FontWeights.Normal));
   style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(10, 6, 10, 6)));
   style.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(0, 1, 0, 1)));
   style.Setters.Add(new Setter(FrameworkElement.CursorProperty, Cursors.Hand));
   style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Left));
   style.Setters.Add(new Setter(Control.VerticalContentAlignmentProperty, VerticalAlignment.Center));
   style.Setters.Add(new Setter(FrameworkElement.FocusVisualStyleProperty, null));
   style.Setters.Add(new Setter(FrameworkElement.SnapsToDevicePixelsProperty, true));

   ControlTemplate tpl = new ControlTemplate(typeof(ComboBoxItem));
   FrameworkElementFactory itemBorder = new FrameworkElementFactory(typeof(Border));
   itemBorder.Name = "itemBd";
   itemBorder.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
   itemBorder.SetValue(Border.CornerRadiusProperty, new CornerRadius(10));
   itemBorder.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
   itemBorder.SetValue(FrameworkElement.SnapsToDevicePixelsProperty, true);

   FrameworkElementFactory presenter = new FrameworkElementFactory(typeof(ContentPresenter));
   presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty, new TemplateBindingExtension(Control.HorizontalContentAlignmentProperty));
   presenter.SetValue(ContentPresenter.VerticalAlignmentProperty, new TemplateBindingExtension(Control.VerticalContentAlignmentProperty));
   itemBorder.AppendChild(presenter);
   tpl.VisualTree = itemBorder;

   style.Setters.Add(new Setter(Control.TemplateProperty, tpl));

   Trigger hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
   hover.Setters.Add(new Setter(Control.BackgroundProperty, CloudCardBrush));
   style.Triggers.Add(hover);

   Trigger highlighted = new Trigger { Property = ComboBoxItem.IsHighlightedProperty, Value = true };
   highlighted.Setters.Add(new Setter(Control.BackgroundProperty, CloudCardBrush));
   style.Triggers.Add(highlighted);

   Trigger selected = new Trigger { Property = ComboBoxItem.IsSelectedProperty, Value = true };
   selected.Setters.Add(new Setter(Control.BackgroundProperty, CharcoalBrush));
   selected.Setters.Add(new Setter(Control.ForegroundProperty, CloudCardBrush));
   selected.Setters.Add(new Setter(Control.FontWeightProperty, FontWeights.SemiBold));
   style.Triggers.Add(selected);

   return style;
  }

  void RaiseAppearanceChanged() {
   if (applyingAppearance || suppressingSwitchAppearanceNotify) return;
   var appearanceHandler = AppearanceChanged;
   if (appearanceHandler != null) appearanceHandler(this, EventArgs.Empty);
   var displayHandler = DisplayChanged;
   if (displayHandler != null) displayHandler(this, EventArgs.Empty);
  }

  void RaiseEvent(EventHandler handler) {
   if (handler != null) handler(this, EventArgs.Empty);
  }

  static void SelectItem(ComboBox combo, string value) {
   if (combo.Items.Contains(value) && !Equals(combo.SelectedItem, value)) combo.SelectedItem = value;
  }

  static bool TryReadColor(string value, out Color color) {
   try {
    object converted = ColorConverter.ConvertFromString(value);
    if (converted is Color) { color = (Color)converted; return true; }
   } catch (Exception) { }
   color = default(Color);
   return false;
  }

  static string FormatSliderValue(double value, double maximum) {
   return maximum <= 2 ? Math.Round(value * 100).ToString("0") + "%" : Math.Round(value).ToString("0");
  }

  static bool IsFinite(double value) {
   return !double.IsNaN(value) && !double.IsInfinity(value);
  }

  static SolidColorBrush FreezeBrush(byte r, byte g, byte b) {
   SolidColorBrush brush = new SolidColorBrush(Color.FromRgb(r, g, b));
   brush.Freeze();
   return brush;
  }

  static SolidColorBrush FreezeBrushArgb(byte a, byte r, byte g, byte b) {
   SolidColorBrush brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
   brush.Freeze();
   return brush;
  }
 }
}
