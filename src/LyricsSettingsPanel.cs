using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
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
  const string Fps60Label = "60 帧 (丝滑)";
  const string Fps30Label = "30 帧 (省电)";

  sealed class ColorField {
   internal string Label;
   internal TextBox Box;
   internal Border Swatch;
   internal Button PickerButton;
   internal string DefaultHex;
   internal string Hex;
   internal Color Color;
  }

  sealed class ColorDialogOwner : Forms.IWin32Window {
   public IntPtr Handle { get; private set; }
   internal ColorDialogOwner(IntPtr handle) { Handle = handle; }
  }

  readonly Popup popup;
  readonly Border surface;
  readonly TabControl sectionTabs;
  readonly StackPanel displayGroup;
  readonly StackPanel lyricsGroup;
  readonly StackPanel syncGroup;
  readonly Slider fontSizeSlider;
  readonly Slider opacitySlider;
  readonly CheckBox animateCheckBox;
  readonly CheckBox strokeCheckBox;
  readonly CheckBox shadowCheckBox;
  readonly CheckBox wordFloatCheckBox;
  readonly CheckBox wordGlowCheckBox;
  readonly ComboBox fontFamilyCombo;
  readonly ComboBox fontWeightCombo;
  readonly ComboBox colorPresetCombo;
  readonly ComboBox animationFpsCombo;
  readonly ColorField highlightStartColor;
  readonly ColorField highlightEndColor;
  readonly ColorField foregroundColor;
  readonly ColorField strokeColor;
  readonly TextBlock sourceText;
  readonly TextBlock detailText;
  readonly Button retryButton;
  readonly Button switchVersionButton;
  readonly Button importButton;
  readonly TextBlock timingStatusText;
  readonly Button earlierLargeButton;
  readonly Button earlierSmallButton;
  readonly Button laterSmallButton;
  readonly Button laterLargeButton;
  readonly Button resetTimingButton;
  readonly CheckBox translationCheckBox;
  readonly CheckBox romanizationCheckBox;
  readonly TextBlock languageAvailabilityText;
  readonly Action retry;
  readonly Action import;
  readonly Action<double> adjustTiming;
  readonly Action resetTiming;
  readonly Action switchVersion;
  bool applyingAppearance;
  bool syncingColorPreset;
  internal const double PopupGapDip = 8;
  bool colorDialogOpen;

  int[] customColors = new int[0];

  internal Func<Forms.IWin32Window, DrawingColor, DrawingColor?> ColorDialogPicker { get; set; }
  internal Func<Forms.IWin32Window, DrawingColor, int[], Tuple<DrawingColor?, int[]>> CustomColorDialogPicker { get; set; }
  internal int[] CustomColors { get { return LyricsDisplaySettings.NormalizeCustomColors(customColors); } }

  public LyricsSettingsPanel(Action retry, Action import, Action<double> adjustTiming, Action resetTiming, Action switchVersion = null) {
   this.retry = retry; this.import = import; this.adjustTiming = adjustTiming; this.resetTiming = resetTiming; this.switchVersion = switchVersion;
   Background = Brushes.Transparent;
   BorderThickness = new Thickness(0); Padding = new Thickness(0);
   Width = 476; MinWidth = 476; MaxWidth = 476; Height = Double.NaN; MinHeight = 0; MaxHeight = Double.PositiveInfinity;
   HorizontalAlignment = HorizontalAlignment.Right; VerticalAlignment = VerticalAlignment.Top;
   Focusable = true;
   AutomationProperties.SetName(this, "歌词设置面板");

   surface = new Border {
    Width = 476, Height = Double.NaN, Background = Brushes.White,
    BorderBrush = new SolidColorBrush(Color.FromRgb(190, 193, 202)), BorderThickness = new Thickness(1),
    CornerRadius = new CornerRadius(10), Padding = new Thickness(14), SnapsToDevicePixels = true
   };
   popup = new Popup {
    Child = surface, PlacementTarget = this, Placement = PlacementMode.Custom, CustomPopupPlacementCallback = PlacePopup,
    HorizontalOffset = 0, VerticalOffset = 0, StaysOpen = true, AllowsTransparency = true, Focusable = false
   };
   Grid host = new Grid { Width = Width, Height = 0, IsHitTestVisible = false };
   host.Children.Add(popup);
   Child = host;
   IsVisibleChanged += (s, e) => { if (popup != null) popup.IsOpen = IsVisible; };
   surface.SizeChanged += (s, e) => { if (popup != null && popup.IsOpen) RepositionPopup(); };

   Grid root = new Grid();
   root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
   root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
   surface.Child = root;

   DockPanel header = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 8) };
   TextBlock title = new TextBlock {
    Text = "歌词设置", FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Color.FromRgb(28, 29, 34)),
    VerticalAlignment = VerticalAlignment.Center
   };
   Button close = MakeButton("×", "关闭设置", delegate { RaiseEvent(DismissRequested); });
   close.Width = 32; close.MinHeight = 28; close.Margin = new Thickness(0);
   DockPanel.SetDock(close, Dock.Right); header.Children.Add(close); header.Children.Add(title);
   Grid.SetRow(header, 0); root.Children.Add(header);

   sectionTabs = new TabControl {
    Background = Brushes.White, BorderBrush = new SolidColorBrush(Color.FromRgb(214, 216, 224)),
    BorderThickness = new Thickness(1), ItemContainerStyle = CreateTabItemStyle()
   };
   AutomationProperties.SetName(sectionTabs, "歌词设置分组");
   sectionTabs.SelectionChanged += (s, e) => {
    if (e.Source == sectionTabs && popup != null && popup.IsOpen) RepositionPopup();
   };
   Grid.SetRow(sectionTabs, 1); root.Children.Add(sectionTabs);

   displayGroup = new StackPanel { Margin = new Thickness(8, 4, 8, 6) };
   AddSectionHeading(displayGroup, "字号与排版", new Thickness(0, 2, 0, 4));
   fontSizeSlider = AddFontSizeRow(displayGroup);

   Grid fontRow = new Grid { Margin = new Thickness(0, 2, 0, 4) };
   fontRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
   fontRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
   fontRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
   fontFamilyCombo = CreateInlineComboBox(fontRow, 0, "字体样式", new[] { "Segoe UI", "Microsoft YaHei UI", "微软雅黑", "等线" }, "歌词字体样式", 56);
   fontWeightCombo = CreateInlineComboBox(fontRow, 2, "字体粗细", new[] { "常规", "半粗", "粗体" }, "歌词字体粗细", 56);
   displayGroup.Children.Add(fontRow);

   opacitySlider = AddSlider(displayGroup, "背景透明度", 0, 1, 0, "歌词背景透明度");
   opacitySlider.SmallChange = 0.05; opacitySlider.LargeChange = 0.1;

   AddSectionHeading(displayGroup, "配色与渐变", new Thickness(0, 8, 0, 4));
   colorPresetCombo = AddComboBox(displayGroup, "配色方案", LyricsColorPresets.PresetNames, "歌词配色方案", 70, false);
   colorPresetCombo.SelectionChanged += (s, e) => OnColorPresetChanged();

   Grid colorGrid = new Grid { Margin = new Thickness(0, 2, 0, 4) };
   colorGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
   colorGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
   colorGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
   colorGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
   colorGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

   highlightStartColor = CreateColorFieldCell(colorGrid, 0, 0, "已唱主色", "#FF2A85", "已唱主色（HEX）", null);
   highlightEndColor = CreateColorFieldCell(colorGrid, 0, 2, "已唱渐变", "#00F0FF", "已唱渐变（HEX）", null);
   foregroundColor = CreateColorFieldCell(colorGrid, 1, 0, "未唱颜色", "#F4F8FF", "歌词字体颜色（HEX）", null);
   strokeCheckBox = CreateBareCheckBox("文字描边", true, "使用文字描边提升可读性");
   strokeCheckBox.Margin = new Thickness(0, 0, 6, 3);
   strokeCheckBox.Checked += (s, e) => { UpdateStrokeFieldState(); RaiseAppearanceChanged(); };
   strokeCheckBox.Unchecked += (s, e) => { UpdateStrokeFieldState(); RaiseAppearanceChanged(); };
   strokeColor = CreateColorFieldCell(colorGrid, 1, 2, "描边颜色", "#140B24", "歌词描边颜色（HEX）", strokeCheckBox);
   displayGroup.Children.Add(colorGrid);
   UpdateStrokeFieldState();

   Grid effectHeader = new Grid { Margin = new Thickness(0, 8, 0, 4) };
   effectHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
   effectHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
   TextBlock effectHeading = CreateSectionHeadingText("逐字动效与渲染");
   effectHeading.VerticalAlignment = VerticalAlignment.Center;
   effectHeader.Children.Add(effectHeading);
   StackPanel fpsPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
   fpsPanel.Children.Add(new TextBlock {
    Text = "动效帧率", Foreground = new SolidColorBrush(Color.FromRgb(31, 32, 38)),
    VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0), FontSize = 12
   });
   animationFpsCombo = new ComboBox {
    ItemsSource = new[] { Fps60Label, Fps30Label }, SelectedIndex = 0, MinHeight = 26, MinWidth = 112,
    Style = CreateComboBoxStyle(), ItemContainerStyle = CreateComboBoxItemStyle()
   };
   AutomationProperties.SetName(animationFpsCombo, "动效帧率");
   animationFpsCombo.SelectionChanged += (s, e) => RaiseAppearanceChanged();
   fpsPanel.Children.Add(animationFpsCombo);
   Grid.SetColumn(fpsPanel, 1);
   effectHeader.Children.Add(fpsPanel);
   displayGroup.Children.Add(effectHeader);

   Grid effectGrid = new Grid { Margin = new Thickness(0, 0, 0, 2) };
   effectGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
   effectGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
   effectGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
   effectGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
   effectGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
   shadowCheckBox = AddGridCheckBox(effectGrid, 0, 0, "文字阴影", true, "使用轻阴影提升可读性");
   animateCheckBox = AddGridCheckBox(effectGrid, 0, 2, "长句平滑横向展示", true, "超长歌词允许横向展示");
   wordFloatCheckBox = AddGridCheckBox(effectGrid, 1, 0, "逐字微上浮", false, "当前正在唱的字词微幅上浮");
   wordGlowCheckBox = AddGridCheckBox(effectGrid, 1, 2, "已唱霓虹辉光", false, "为已唱区域叠加柔和辉光");
   displayGroup.Children.Add(effectGrid);

   lyricsGroup = AddGroup("歌词");
   sourceText = new TextBlock { Foreground = new SolidColorBrush(Color.FromRgb(31, 32, 38)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) };
   detailText = new TextBlock { Foreground = new SolidColorBrush(Color.FromRgb(88, 91, 101)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
   AutomationProperties.SetName(sourceText, "歌词来源"); AutomationProperties.SetName(detailText, "歌词状态详情");
   lyricsGroup.Children.Add(sourceText); lyricsGroup.Children.Add(detailText);
   StackPanel lyricsButtons = new StackPanel { Orientation = Orientation.Horizontal };
   retryButton = MakeButton("重试", "重新获取歌词", delegate { if (retry != null) retry(); });
   switchVersionButton = MakeButton("换一版歌词", "在当前歌曲的不同词源最佳版本间切换", delegate { if (this.switchVersion != null) this.switchVersion(); });
   importButton = MakeButton("本地备用", "导入本地歌词（*.lrc;*.yrc;*.qrc;*.ttml;*.txt）", delegate { if (import != null) import(); });
   lyricsButtons.Children.Add(retryButton); lyricsButtons.Children.Add(switchVersionButton); lyricsButtons.Children.Add(importButton); lyricsGroup.Children.Add(lyricsButtons);
   translationCheckBox = AddCheckBox(lyricsGroup, "显示翻译", false, "显示歌词翻译");
   romanizationCheckBox = AddCheckBox(lyricsGroup, "显示音译", false, "显示歌词音译");
   languageAvailabilityText = new TextBlock {
    Foreground = new SolidColorBrush(Color.FromRgb(88, 91, 101)),
    TextWrapping = TextWrapping.Wrap,
    Margin = new Thickness(0, 4, 0, 6),
    Text = "翻译/音译：随 Apple Music 原生歌词或双语 LRC 自动识别"
   };
   AutomationProperties.SetName(languageAvailabilityText, "翻译与音译状态");
   lyricsGroup.Children.Add(languageAvailabilityText);

   syncGroup = AddGroup("同步");
   timingStatusText = new TextBlock {
    Text = "当前歌曲校时：默认（0.0 秒）",
    Foreground = new SolidColorBrush(Color.FromRgb(88, 91, 101)),
    TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8)
   };
   AutomationProperties.SetName(timingStatusText, "当前歌曲校时状态");
   syncGroup.Children.Add(timingStatusText);
   StackPanel earlierRow = new StackPanel { Orientation = Orientation.Horizontal };
   earlierLargeButton = MakeButton("提前 0.5 秒", "当前歌曲歌词提前 0.5 秒", delegate { if (adjustTiming != null) adjustTiming(0.5); });
   earlierSmallButton = MakeButton("提前 0.1 秒", "当前歌曲歌词提前 0.1 秒", delegate { if (adjustTiming != null) adjustTiming(0.1); });
   earlierRow.Children.Add(earlierSmallButton); earlierRow.Children.Add(earlierLargeButton);
   StackPanel laterRow = new StackPanel { Orientation = Orientation.Horizontal };
   laterSmallButton = MakeButton("延后 0.1 秒", "当前歌曲歌词延后 0.1 秒", delegate { if (adjustTiming != null) adjustTiming(-0.1); });
   laterLargeButton = MakeButton("延后 0.5 秒", "当前歌曲歌词延后 0.5 秒", delegate { if (adjustTiming != null) adjustTiming(-0.5); });
   laterRow.Children.Add(laterSmallButton); laterRow.Children.Add(laterLargeButton);
   StackPanel resetRow = new StackPanel { Orientation = Orientation.Horizontal };
   resetTimingButton = MakeButton("恢复默认", "恢复当前歌曲默认校时", delegate { if (resetTiming != null) resetTiming(); });
   resetRow.Children.Add(resetTimingButton);
   TextBlock syncHint = new TextBlock {
    Text = "按当前歌曲与词源分别保存（范围 ±15 秒，自动保存）",
    Foreground = new SolidColorBrush(Color.FromRgb(88, 91, 101)),
    FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0)
   };
   syncGroup.Children.Add(earlierRow); syncGroup.Children.Add(laterRow); syncGroup.Children.Add(resetRow); syncGroup.Children.Add(syncHint);
   sectionTabs.Items.Add(new TabItem { Header = "显示", Content = displayGroup, ToolTip = "显示设置" });
   sectionTabs.Items.Add(new TabItem { Header = "歌词", Content = lyricsGroup, ToolTip = "歌词来源和状态" });
   sectionTabs.Items.Add(new TabItem { Header = "同步", Content = syncGroup, ToolTip = "歌词同步设置" });
   AutomationProperties.SetName((TabItem)sectionTabs.Items[0], "显示设置页");
   AutomationProperties.SetName((TabItem)sectionTabs.Items[1], "歌词设置页");
   AutomationProperties.SetName((TabItem)sectionTabs.Items[2], "同步设置页");

   PreviewKeyDown += (s, e) => {
    if (e.Key == System.Windows.Input.Key.Escape) {
     RaiseEvent(DismissRequested); e.Handled = true;
    }
   };
  }

  public event EventHandler DismissRequested;
  public event EventHandler AppearanceChanged;
  public bool CanImport { get { return importButton.IsEnabled; } }
  public string TimingStatusText { get { return timingStatusText.Text; } }
  public string DetailText { get { return detailText.Text; } }
  public CheckBox TranslationCheckBox { get { return translationCheckBox; } }
  public CheckBox RomanizationCheckBox { get { return romanizationCheckBox; } }
  public string LanguageStatusText { get { return languageAvailabilityText.Text; } }
  public TextBox ForegroundColorBox { get { return foregroundColor.Box; } }
  public TextBox StrokeColorBox { get { return strokeColor.Box; } }
  internal ComboBox ColorPresetCombo { get { return colorPresetCombo; } }
  internal TextBox HighlightStartColorBox { get { return highlightStartColor.Box; } }
  internal TextBox HighlightEndColorBox { get { return highlightEndColor.Box; } }
  internal CheckBox StrokeCheckBox { get { return strokeCheckBox; } }
  internal Button StrokeColorPickerButton { get { return strokeColor.PickerButton; } }
  internal CheckBox WordFloatCheckBox { get { return wordFloatCheckBox; } }
  internal CheckBox WordGlowCheckBox { get { return wordGlowCheckBox; } }
  internal ComboBox AnimationFpsCombo { get { return animationFpsCombo; } }
  internal Border PopupSurface { get { return surface; } }
  internal UIElement AnchorTarget {
   get { return popup.PlacementTarget; }
   set { popup.PlacementTarget = value ?? this; }
  }
  internal FrameworkElement ToolbarSurface { get; set; }
  internal void RepositionPopup() {
   if (popup == null || !popup.IsOpen) return;
   double offset = popup.HorizontalOffset;
   popup.HorizontalOffset = offset + 0.1;
   popup.HorizontalOffset = offset;
  }
  CustomPopupPlacement[] PlacePopup(Size popupSize, Size targetSize, Point offset) {
   var targetVisual = popup.PlacementTarget as Visual ?? this;
   DpiScale dpi = VisualTreeHelper.GetDpi(targetVisual);
   double scaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1;
   double gapPixels = Math.Round(LyricsSettingsPopupPlacement.PopupGapDip * scaleY);
   bool preferAbove = false;
   double belowClearancePx = 0;
   double aboveClearancePx = 0;
   if (PresentationSource.FromVisual(targetVisual) != null) {
    Point originPx = targetVisual.PointToScreen(new Point(0, 0));
    double targetTopPx = originPx.Y;
    double targetBottomPx = originPx.Y + targetSize.Height;
    if (ToolbarSurface != null && ToolbarSurface.IsVisible && PresentationSource.FromVisual(ToolbarSurface) != null && ToolbarSurface.ActualHeight > 0) {
     double toolbarTopPx = ToolbarSurface.PointToScreen(new Point(0, 0)).Y;
     double toolbarBottomPx = toolbarTopPx + ToolbarSurface.ActualHeight * scaleY;
     if (toolbarTopPx >= targetBottomPx - 2) belowClearancePx = Math.Max(0, toolbarBottomPx - targetBottomPx);
     else if (toolbarBottomPx <= targetTopPx + 2) aboveClearancePx = Math.Max(0, targetTopPx - toolbarTopPx);
    }
    double targetTopDip = targetTopPx / scaleY;
    double targetBottomDip = targetBottomPx / scaleY;
    double popupHeightDip = popupSize.Height / scaleY;
    var screen = Forms.Screen.FromPoint(new System.Drawing.Point((int)Math.Round(originPx.X + targetSize.Width / 2), (int)Math.Round(originPx.Y + targetSize.Height / 2)));
    var working = screen != null ? screen.WorkingArea : System.Drawing.Rectangle.Empty;
    double workTopDip = working.IsEmpty ? SystemParameters.WorkArea.Top : working.Top / scaleY;
    double workBottomDip = working.IsEmpty ? SystemParameters.WorkArea.Bottom : working.Bottom / scaleY;
    preferAbove = LyricsSettingsPopupPlacement.ShouldPlaceAbove(targetTopDip, targetBottomDip, popupHeightDip, LyricsSettingsPopupPlacement.PopupGapDip, workTopDip, workBottomDip, belowClearancePx / scaleY, aboveClearancePx / scaleY);
   }
   return LyricsSettingsPopupPlacement.ComputePlacements(popupSize, targetSize, gapPixels, preferAbove, belowClearancePx, aboveClearancePx);
  }
  internal TabControl SectionTabs { get { return sectionTabs; } }
  internal Button SwitchVersionButton { get { return switchVersionButton; } }
  internal Button EarlierLargeButton { get { return earlierLargeButton; } }
  internal Button EarlierSmallButton { get { return earlierSmallButton; } }
  internal Button LaterSmallButton { get { return laterSmallButton; } }
  internal Button LaterLargeButton { get { return laterLargeButton; } }
  internal Button ResetTimingButton { get { return resetTimingButton; } }

  public LyricsDisplaySettings ReadAppearance() {
   LyricsDisplaySettings result = new LyricsDisplaySettings {
    FontSize = fontSizeSlider.Value,
    FontFamilyName = fontFamilyCombo.SelectedItem as string,
    FontWeightName = fontWeightCombo.SelectedItem as string,
    ColorPresetName = colorPresetCombo.SelectedItem as string,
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
    AnimationFps = string.Equals(animationFpsCombo.SelectedItem as string, Fps30Label, StringComparison.Ordinal) ? 30 : 60,
    ShowTranslation = translationCheckBox.IsChecked == true,
    ShowRomanization = romanizationCheckBox.IsChecked == true,
    CustomColors = LyricsDisplaySettings.NormalizeCustomColors(customColors)
   };
   result.Normalize(); return result;
  }

  public void Apply(LyricsDisplaySettings settings, string source, string detail, string timingSummary, bool canRetry, bool canImport, bool canAdjustTiming, string languageStatus = null, bool canSwitchVersion = false, string switchVersionLabel = null) {
   settings = settings == null ? new LyricsDisplaySettings() : settings.Clone(); settings.Normalize();
   if (!colorDialogOpen && !IsKeyboardFocusWithin && !surface.IsKeyboardFocusWithin) ApplyAppearance(settings);
   string nextSource = string.IsNullOrWhiteSpace(source) ? "歌词来源：未选择" : "歌词来源：" + source;
   string nextDetail = string.IsNullOrWhiteSpace(detail) ? "状态：暂无详细信息" : detail;
   string nextTiming = string.IsNullOrWhiteSpace(timingSummary) ? "当前歌曲校时：默认（0.0 秒）" : "当前歌曲校时：" + timingSummary;
   string nextLanguage = string.IsNullOrWhiteSpace(languageStatus) ? "翻译/音译：随 Apple Music 原生歌词或双语 LRC 自动识别" : languageStatus;
   string nextSwitchLabel = string.IsNullOrWhiteSpace(switchVersionLabel) ? "换一版歌词" : switchVersionLabel;
   if (sourceText.Text != nextSource) sourceText.Text = nextSource;
   if (detailText.Text != nextDetail) detailText.Text = nextDetail;
   if (timingStatusText.Text != nextTiming) timingStatusText.Text = nextTiming;
   if (languageAvailabilityText.Text != nextLanguage) languageAvailabilityText.Text = nextLanguage;
   if (retryButton.IsEnabled != canRetry) retryButton.IsEnabled = canRetry;
   if (importButton.IsEnabled != canImport) importButton.IsEnabled = canImport;
   if (switchVersionButton.IsEnabled != canSwitchVersion) switchVersionButton.IsEnabled = canSwitchVersion;
   if (!Equals(switchVersionButton.Content, nextSwitchLabel)) switchVersionButton.Content = nextSwitchLabel;
   if (earlierLargeButton.IsEnabled != canAdjustTiming) earlierLargeButton.IsEnabled = canAdjustTiming;
   if (earlierSmallButton.IsEnabled != canAdjustTiming) earlierSmallButton.IsEnabled = canAdjustTiming;
   if (laterSmallButton.IsEnabled != canAdjustTiming) laterSmallButton.IsEnabled = canAdjustTiming;
   if (laterLargeButton.IsEnabled != canAdjustTiming) laterLargeButton.IsEnabled = canAdjustTiming;
   if (resetTimingButton.IsEnabled != canAdjustTiming) resetTimingButton.IsEnabled = canAdjustTiming;
  }

  public void ApplyAppearance(LyricsDisplaySettings appearance) {
   appearance = appearance == null ? new LyricsDisplaySettings() : appearance.Clone(); appearance.Normalize();
   applyingAppearance = true;
   try {
    if (Math.Abs(fontSizeSlider.Value - appearance.FontSize) > 0.0001) fontSizeSlider.Value = appearance.FontSize;
    if (Math.Abs(opacitySlider.Value - appearance.BackgroundOpacity) > 0.0001) opacitySlider.Value = appearance.BackgroundOpacity;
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
    UpdateStrokeFieldState();
    if (!fontFamilyCombo.Items.Contains(appearance.FontFamilyName)) {
     var families = new List<string>((IEnumerable<string>)fontFamilyCombo.ItemsSource);
     families.Add(appearance.FontFamilyName);
     fontFamilyCombo.ItemsSource = families;
    }
    SelectItem(fontFamilyCombo, appearance.FontFamilyName);
    SelectItem(fontWeightCombo, appearance.FontWeightName);
    SelectItem(animationFpsCombo, appearance.AnimationFps == 30 ? Fps30Label : Fps60Label);
    SyncColorPresetSelection();
   } finally { applyingAppearance = false; }
  }

  public void FocusFirstControl() { fontSizeSlider.Focus(); }

  void OnColorPresetChanged() {
   if (applyingAppearance || syncingColorPreset) return;
   LyricsColorPreset preset = LyricsColorPresets.FindByName(colorPresetCombo.SelectedItem as string);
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
   RaiseAppearanceChanged();
  }

  void SyncColorPresetSelection() {
   string matched = LyricsColorPresets.MatchPresetName(
    highlightStartColor.Hex,
    highlightEndColor.Hex,
    foregroundColor.Hex,
    strokeColor.Hex);
   syncingColorPreset = true;
   try {
    SelectItem(colorPresetCombo, matched);
   } finally {
    syncingColorPreset = false;
   }
  }

  void UpdateStrokeFieldState() {
   bool enabled = strokeCheckBox.IsChecked == true;
   strokeColor.Box.IsEnabled = enabled;
   strokeColor.PickerButton.IsEnabled = enabled;
   strokeColor.Swatch.Opacity = enabled ? 1.0 : 0.45;
  }

  StackPanel AddGroup(string title) {
   StackPanel group = new StackPanel { Margin = new Thickness(8, 2, 8, 8) };
   TextBlock heading = new TextBlock {
    Text = title, Foreground = new SolidColorBrush(Color.FromRgb(204, 78, 108)), FontWeight = FontWeights.SemiBold,
    Margin = new Thickness(0, 6, 0, 6)
   };
   AutomationProperties.SetName(heading, title + "设置分组");
   group.Children.Add(heading); return group;
  }

  static TextBlock CreateSectionHeadingText(string title) {
   return new TextBlock {
    Text = title,
    Foreground = new SolidColorBrush(Color.FromRgb(204, 78, 108)),
    FontWeight = FontWeights.SemiBold,
    FontSize = 12.5
   };
  }

  static void AddSectionHeading(Panel parent, string title, Thickness margin) {
   TextBlock heading = CreateSectionHeadingText(title);
   heading.Margin = margin;
   AutomationProperties.SetName(heading, title + "分组");
   parent.Children.Add(heading);
  }

  Slider AddFontSizeRow(Panel parent) {
   Grid row = new Grid { Margin = new Thickness(0, 2, 0, 4) };
   row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
   row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
   row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
   row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
   row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
   row.Children.Add(new TextBlock { Text = "字号", Foreground = new SolidColorBrush(Color.FromRgb(31, 32, 38)), VerticalAlignment = VerticalAlignment.Center });
   Slider slider = new Slider {
    Minimum = LyricsLayoutMetrics.MinimumFontSize,
    Maximum = LyricsLayoutMetrics.MaximumFontSize,
    Value = LyricsLayoutMetrics.DefaultFontSize,
    TickFrequency = 1,
    VerticalAlignment = VerticalAlignment.Center
   };
   AutomationProperties.SetName(slider, "歌词字号"); Grid.SetColumn(slider, 1); row.Children.Add(slider);
   TextBlock valueText = new TextBlock {
    Foreground = new SolidColorBrush(Color.FromRgb(88, 91, 101)),
    HorizontalAlignment = HorizontalAlignment.Right,
    VerticalAlignment = VerticalAlignment.Center,
    Margin = new Thickness(0, 0, 6, 0)
   };
   valueText.Text = FormatSliderValue(slider.Value, slider.Maximum);
   Grid.SetColumn(valueText, 2); row.Children.Add(valueText);
   Button dec = MakeButton("A−", "减小歌词字号", delegate { slider.Value = Math.Max(slider.Minimum, slider.Value - 1); });
   dec.MinHeight = 26; dec.Padding = new Thickness(8, 2, 8, 2); dec.Margin = new Thickness(0, 0, 4, 0);
   Grid.SetColumn(dec, 3); row.Children.Add(dec);
   Button inc = MakeButton("A＋", "增大歌词字号", delegate { slider.Value = Math.Min(slider.Maximum, slider.Value + 1); });
   inc.MinHeight = 26; inc.Padding = new Thickness(8, 2, 8, 2); inc.Margin = new Thickness(0);
   Grid.SetColumn(inc, 4); row.Children.Add(inc);
   slider.ValueChanged += (s, e) => { valueText.Text = FormatSliderValue(slider.Value, slider.Maximum); RaiseAppearanceChanged(); };
   parent.Children.Add(row);
   return slider;
  }

  Slider AddSlider(Panel parent, string label, double minimum, double maximum, double value, string accessibleName) {
   Grid row = new Grid { Margin = new Thickness(0, 2, 0, 4) };
   row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
   row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
   row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42) });
   row.Children.Add(new TextBlock { Text = label, Foreground = new SolidColorBrush(Color.FromRgb(31, 32, 38)), VerticalAlignment = VerticalAlignment.Center });
   Slider slider = new Slider { Minimum = minimum, Maximum = maximum, Value = value, TickFrequency = maximum > 2 ? 1 : 0.1, VerticalAlignment = VerticalAlignment.Center };
   AutomationProperties.SetName(slider, accessibleName); Grid.SetColumn(slider, 1); row.Children.Add(slider);
   TextBlock valueText = new TextBlock { Foreground = new SolidColorBrush(Color.FromRgb(88, 91, 101)), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
   valueText.Text = FormatSliderValue(value, maximum); Grid.SetColumn(valueText, 2); row.Children.Add(valueText);
   slider.ValueChanged += (s, e) => { valueText.Text = FormatSliderValue(slider.Value, maximum); RaiseAppearanceChanged(); };
   parent.Children.Add(row); return slider;
  }

  ComboBox CreateInlineComboBox(Grid parent, int column, string label, IEnumerable<string> items, string accessibleName, double labelWidth) {
   Grid cell = new Grid();
   cell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(labelWidth) });
   cell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
   cell.Children.Add(new TextBlock { Text = label, Foreground = new SolidColorBrush(Color.FromRgb(31, 32, 38)), VerticalAlignment = VerticalAlignment.Center });
   ComboBox combo = new ComboBox { ItemsSource = items, SelectedIndex = 0, MinHeight = 26, Style = CreateComboBoxStyle(), ItemContainerStyle = CreateComboBoxItemStyle() };
   AutomationProperties.SetName(combo, accessibleName);
   Grid.SetColumn(combo, 1); cell.Children.Add(combo);
   combo.SelectionChanged += (s, e) => RaiseAppearanceChanged();
   Grid.SetColumn(cell, column); parent.Children.Add(cell);
   return combo;
  }

  ComboBox AddComboBox(Panel parent, string label, IEnumerable<string> items, string accessibleName, double labelWidth, bool raiseOnSelectionChanged = true) {
   Grid row = new Grid { Margin = new Thickness(0, 2, 0, 4) };
   row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(labelWidth) });
   row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
   row.Children.Add(new TextBlock { Text = label, Foreground = new SolidColorBrush(Color.FromRgb(31, 32, 38)), VerticalAlignment = VerticalAlignment.Center });
   ComboBox combo = new ComboBox { ItemsSource = items, SelectedIndex = 0, MinHeight = 26, Style = CreateComboBoxStyle(), ItemContainerStyle = CreateComboBoxItemStyle() };
   AutomationProperties.SetName(combo, accessibleName); Grid.SetColumn(combo, 1); row.Children.Add(combo); parent.Children.Add(row);
   if (raiseOnSelectionChanged) combo.SelectionChanged += (s, e) => RaiseAppearanceChanged();
   return combo;
  }

  ColorField CreateColorFieldCell(Grid grid, int row, int column, string label, string value, string accessibleName, CheckBox headerCheck) {
   StackPanel cell = new StackPanel { Margin = new Thickness(0, row == 0 ? 0 : 6, 0, 0) };
   if (headerCheck != null) {
    StackPanel labelRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 3) };
    headerCheck.Margin = new Thickness(0, 0, 6, 0);
    headerCheck.VerticalAlignment = VerticalAlignment.Center;
    labelRow.Children.Add(headerCheck);
    labelRow.Children.Add(new TextBlock {
     Text = label, Foreground = new SolidColorBrush(Color.FromRgb(88, 91, 101)),
     FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center
    });
    cell.Children.Add(labelRow);
   } else {
    cell.Children.Add(new TextBlock {
     Text = label, Foreground = new SolidColorBrush(Color.FromRgb(31, 32, 38)),
     Margin = new Thickness(0, 0, 0, 3)
    });
   }

   Grid inputRow = new Grid();
   inputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
   inputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
   inputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
   TextBox box = new TextBox { MinHeight = 26, Padding = new Thickness(6, 3, 6, 3), MaxLength = 9, Style = CreateTextBoxStyle() };
   var swatch = new Border {
    Width = 22, Height = 20, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
    BorderBrush = new SolidColorBrush(Color.FromRgb(142, 145, 154)), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3)
   };
   AutomationProperties.SetName(box, accessibleName); Grid.SetColumn(box, 0); inputRow.Children.Add(box);
   AutomationProperties.SetName(swatch, "当前" + label); Grid.SetColumn(swatch, 1); inputRow.Children.Add(swatch);
   Button picker = MakeButton("选色", "选择" + label, null);
   picker.MinHeight = 26; picker.Padding = new Thickness(8, 2, 8, 2); picker.Margin = new Thickness(6, 0, 0, 0);
   Grid.SetColumn(picker, 2); inputRow.Children.Add(picker);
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
   } else if (finished) field.Box.Text = field.Hex;
  }

  void PickColor(ColorField field, Button picker) {
   if (colorDialogOpen) return;
   var source = PresentationSource.FromVisual(picker) as HwndSource;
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

  CheckBox CreateBareCheckBox(string label, bool value, string accessibleName) {
   CheckBox check = new CheckBox { Content = label, IsChecked = value, Foreground = new SolidColorBrush(Color.FromRgb(31, 32, 38)), Style = CreateCheckBoxStyle() };
   AutomationProperties.SetName(check, accessibleName);
   return check;
  }

  CheckBox AddGridCheckBox(Grid grid, int row, int column, string label, bool value, string accessibleName) {
   CheckBox check = CreateBareCheckBox(label, value, accessibleName);
   check.Margin = new Thickness(0, 3, 0, 3);
   check.Checked += (s, e) => RaiseAppearanceChanged();
   check.Unchecked += (s, e) => RaiseAppearanceChanged();
   Grid.SetRow(check, row);
   Grid.SetColumn(check, column);
   grid.Children.Add(check);
   return check;
  }

  CheckBox AddCheckBox(Panel parent, string label, bool value, string accessibleName) {
   CheckBox check = CreateBareCheckBox(label, value, accessibleName);
   check.Margin = new Thickness(0, 3, 0, 3);
   check.Checked += (s, e) => RaiseAppearanceChanged(); check.Unchecked += (s, e) => RaiseAppearanceChanged();
   parent.Children.Add(check); return check;
  }

  Button MakeButton(string content, string name, Action action) {
   Button button = new Button { Content = content, ToolTip = name, Margin = new Thickness(0, 0, 6, 6), Padding = new Thickness(9, 5, 9, 5), MinHeight = 30, Style = CreateButtonStyle() };
   AutomationProperties.SetName(button, name); if (action != null) button.Click += (s, e) => action(); return button;
  }

  Style CreateTabItemStyle() {
   Style style = new Style(typeof(TabItem));
   style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.White));
   style.Setters.Add(new Setter(Control.ForegroundProperty, new SolidColorBrush(Color.FromRgb(31, 32, 38))));
   style.Setters.Add(new Setter(Control.BorderBrushProperty, new SolidColorBrush(Color.FromRgb(190, 193, 202))));
   style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
   style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(10, 6, 10, 6)));
   Trigger hover = new Trigger { Property = TabItem.IsMouseOverProperty, Value = true };
   hover.SetValue(Control.BackgroundProperty, new SolidColorBrush(Color.FromRgb(255, 244, 247)));
   hover.SetValue(Control.BorderBrushProperty, new SolidColorBrush(Color.FromRgb(232, 142, 163)));
   style.Triggers.Add(hover);
   Trigger focus = new Trigger { Property = UIElement.IsKeyboardFocusWithinProperty, Value = true };
   focus.SetValue(Control.BackgroundProperty, new SolidColorBrush(Color.FromRgb(255, 248, 250)));
   focus.SetValue(Control.BorderBrushProperty, new SolidColorBrush(Color.FromRgb(204, 78, 108)));
   style.Triggers.Add(focus);
   Trigger selected = new Trigger { Property = TabItem.IsSelectedProperty, Value = true };
   selected.SetValue(Control.BackgroundProperty, new SolidColorBrush(Color.FromRgb(255, 235, 241)));
   selected.SetValue(Control.ForegroundProperty, new SolidColorBrush(Color.FromRgb(125, 42, 67)));
   selected.SetValue(Control.BorderBrushProperty, new SolidColorBrush(Color.FromRgb(204, 78, 108)));
   style.Triggers.Add(selected);
   Trigger disabled = new Trigger { Property = TabItem.IsEnabledProperty, Value = false };
   disabled.SetValue(Control.ForegroundProperty, new SolidColorBrush(Color.FromRgb(150, 153, 162)));
   disabled.SetValue(Control.OpacityProperty, 0.58);
   style.Triggers.Add(disabled);
   return style;
  }

  Style CreateComboBoxStyle() {
   Style style = new Style(typeof(ComboBox));
   style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.White));
   style.Setters.Add(new Setter(Control.ForegroundProperty, new SolidColorBrush(Color.FromRgb(31, 32, 38))));
   style.Setters.Add(new Setter(Control.BorderBrushProperty, new SolidColorBrush(Color.FromRgb(190, 193, 202))));
   style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
   style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(6, 3, 6, 3)));
   Trigger hover = new Trigger { Property = ComboBox.IsMouseOverProperty, Value = true };
   hover.SetValue(Control.BackgroundProperty, new SolidColorBrush(Color.FromRgb(255, 248, 250)));
   hover.SetValue(Control.BorderBrushProperty, new SolidColorBrush(Color.FromRgb(232, 142, 163)));
   style.Triggers.Add(hover);
   Trigger focus = new Trigger { Property = UIElement.IsKeyboardFocusWithinProperty, Value = true };
   focus.SetValue(Control.BackgroundProperty, new SolidColorBrush(Color.FromRgb(255, 248, 250)));
   focus.SetValue(Control.BorderBrushProperty, new SolidColorBrush(Color.FromRgb(204, 78, 108)));
   style.Triggers.Add(focus);
   Trigger open = new Trigger { Property = ComboBox.IsDropDownOpenProperty, Value = true };
   open.SetValue(Control.BackgroundProperty, new SolidColorBrush(Color.FromRgb(255, 235, 241)));
   open.SetValue(Control.BorderBrushProperty, new SolidColorBrush(Color.FromRgb(204, 78, 108)));
   style.Triggers.Add(open);
   Trigger disabled = new Trigger { Property = ComboBox.IsEnabledProperty, Value = false };
   disabled.SetValue(Control.BackgroundProperty, new SolidColorBrush(Color.FromRgb(244, 245, 247)));
   disabled.SetValue(Control.ForegroundProperty, new SolidColorBrush(Color.FromRgb(150, 153, 162)));
   disabled.SetValue(Control.BorderBrushProperty, new SolidColorBrush(Color.FromRgb(210, 212, 218)));
   disabled.SetValue(Control.OpacityProperty, 0.78);
   style.Triggers.Add(disabled);
   return style;
  }

  Style CreateComboBoxItemStyle() {
   Style style = new Style(typeof(ComboBoxItem));
   style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.White));
   style.Setters.Add(new Setter(Control.ForegroundProperty, new SolidColorBrush(Color.FromRgb(31, 32, 38))));
   style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8, 5, 8, 5)));
   Trigger hover = new Trigger { Property = ComboBoxItem.IsMouseOverProperty, Value = true };
   hover.SetValue(Control.BackgroundProperty, new SolidColorBrush(Color.FromRgb(255, 244, 247)));
   hover.SetValue(Control.ForegroundProperty, new SolidColorBrush(Color.FromRgb(125, 42, 67)));
   style.Triggers.Add(hover);
   Trigger focus = new Trigger { Property = UIElement.IsKeyboardFocusWithinProperty, Value = true };
   focus.SetValue(Control.BackgroundProperty, new SolidColorBrush(Color.FromRgb(255, 248, 250)));
   focus.SetValue(Control.BorderBrushProperty, new SolidColorBrush(Color.FromRgb(204, 78, 108)));
   style.Triggers.Add(focus);
   Trigger selected = new Trigger { Property = ComboBoxItem.IsSelectedProperty, Value = true };
   selected.SetValue(Control.BackgroundProperty, new SolidColorBrush(Color.FromRgb(255, 235, 241)));
   selected.SetValue(Control.ForegroundProperty, new SolidColorBrush(Color.FromRgb(125, 42, 67)));
   style.Triggers.Add(selected);
   Trigger disabled = new Trigger { Property = ComboBoxItem.IsEnabledProperty, Value = false };
   disabled.SetValue(Control.ForegroundProperty, new SolidColorBrush(Color.FromRgb(150, 153, 162)));
   disabled.SetValue(Control.OpacityProperty, 0.58);
   style.Triggers.Add(disabled);
   return style;
  }

  Style CreateTextBoxStyle() {
   Style style = new Style(typeof(TextBox));
   style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.White));
   style.Setters.Add(new Setter(Control.ForegroundProperty, new SolidColorBrush(Color.FromRgb(31, 32, 38))));
   style.Setters.Add(new Setter(Control.BorderBrushProperty, new SolidColorBrush(Color.FromRgb(190, 193, 202))));
   style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
   style.Setters.Add(new Setter(TextBoxBase.SelectionBrushProperty, new SolidColorBrush(Color.FromRgb(238, 151, 174))));
   style.Setters.Add(new Setter(TextBoxBase.SelectionTextBrushProperty, new SolidColorBrush(Color.FromRgb(50, 28, 36))));
   Trigger hover = new Trigger { Property = TextBox.IsMouseOverProperty, Value = true };
   hover.SetValue(Control.BackgroundProperty, new SolidColorBrush(Color.FromRgb(255, 248, 250)));
   hover.SetValue(Control.BorderBrushProperty, new SolidColorBrush(Color.FromRgb(232, 142, 163)));
   style.Triggers.Add(hover);
   Trigger focus = new Trigger { Property = UIElement.IsKeyboardFocusWithinProperty, Value = true };
   focus.SetValue(Control.BackgroundProperty, new SolidColorBrush(Color.FromRgb(255, 248, 250)));
   focus.SetValue(Control.BorderBrushProperty, new SolidColorBrush(Color.FromRgb(204, 78, 108)));
   style.Triggers.Add(focus);
   Trigger selected = new Trigger { Property = TextBoxBase.IsSelectionActiveProperty, Value = true };
   selected.SetValue(TextBoxBase.SelectionBrushProperty, new SolidColorBrush(Color.FromRgb(204, 78, 108)));
   selected.SetValue(TextBoxBase.SelectionTextBrushProperty, Brushes.White);
   style.Triggers.Add(selected);
   Trigger disabled = new Trigger { Property = TextBox.IsEnabledProperty, Value = false };
   disabled.SetValue(Control.BackgroundProperty, new SolidColorBrush(Color.FromRgb(244, 245, 247)));
   disabled.SetValue(Control.ForegroundProperty, new SolidColorBrush(Color.FromRgb(150, 153, 162)));
   disabled.SetValue(Control.BorderBrushProperty, new SolidColorBrush(Color.FromRgb(210, 212, 218)));
   disabled.SetValue(Control.OpacityProperty, 0.78);
   style.Triggers.Add(disabled);
   return style;
  }

  Style CreateCheckBoxStyle() {
   Style style = new Style(typeof(CheckBox));
   style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.White));
   style.Setters.Add(new Setter(Control.ForegroundProperty, new SolidColorBrush(Color.FromRgb(31, 32, 38))));
   style.Setters.Add(new Setter(Control.BorderBrushProperty, new SolidColorBrush(Color.FromRgb(142, 145, 154))));
   style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
   Trigger hover = new Trigger { Property = CheckBox.IsMouseOverProperty, Value = true };
   hover.SetValue(Control.BackgroundProperty, new SolidColorBrush(Color.FromRgb(255, 244, 247)));
   hover.SetValue(Control.BorderBrushProperty, new SolidColorBrush(Color.FromRgb(232, 142, 163)));
   style.Triggers.Add(hover);
   Trigger focus = new Trigger { Property = UIElement.IsKeyboardFocusWithinProperty, Value = true };
   focus.SetValue(Control.BackgroundProperty, new SolidColorBrush(Color.FromRgb(255, 248, 250)));
   focus.SetValue(Control.BorderBrushProperty, new SolidColorBrush(Color.FromRgb(204, 78, 108)));
   style.Triggers.Add(focus);
   Trigger selected = new Trigger { Property = ToggleButton.IsCheckedProperty, Value = true };
   selected.SetValue(Control.BackgroundProperty, new SolidColorBrush(Color.FromRgb(204, 78, 108)));
   selected.SetValue(Control.BorderBrushProperty, new SolidColorBrush(Color.FromRgb(154, 44, 76)));
   selected.SetValue(Control.ForegroundProperty, new SolidColorBrush(Color.FromRgb(31, 32, 38)));
   style.Triggers.Add(selected);
   Trigger disabled = new Trigger { Property = CheckBox.IsEnabledProperty, Value = false };
   disabled.SetValue(Control.BackgroundProperty, new SolidColorBrush(Color.FromRgb(244, 245, 247)));
   disabled.SetValue(Control.ForegroundProperty, new SolidColorBrush(Color.FromRgb(150, 153, 162)));
   disabled.SetValue(Control.BorderBrushProperty, new SolidColorBrush(Color.FromRgb(210, 212, 218)));
   disabled.SetValue(Control.OpacityProperty, 0.58);
   style.Triggers.Add(disabled);
   return style;
  }

  Style CreateButtonStyle() {
   Style style = new Style(typeof(Button));
   style.Setters.Add(new Setter(Control.BackgroundProperty, new SolidColorBrush(Color.FromRgb(248, 248, 250))));
   style.Setters.Add(new Setter(Control.ForegroundProperty, new SolidColorBrush(Color.FromRgb(31, 32, 38))));
   style.Setters.Add(new Setter(Control.BorderBrushProperty, new SolidColorBrush(Color.FromRgb(190, 193, 202))));
   style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
   Trigger hover = new Trigger { Property = Button.IsMouseOverProperty, Value = true };
   hover.SetValue(Control.BackgroundProperty, new SolidColorBrush(Color.FromRgb(255, 244, 247)));
   hover.SetValue(Control.BorderBrushProperty, new SolidColorBrush(Color.FromRgb(232, 142, 163)));
   style.Triggers.Add(hover);
   Trigger focus = new Trigger { Property = UIElement.IsKeyboardFocusWithinProperty, Value = true };
   focus.SetValue(Control.BackgroundProperty, new SolidColorBrush(Color.FromRgb(255, 235, 241)));
   focus.SetValue(Control.BorderBrushProperty, new SolidColorBrush(Color.FromRgb(204, 78, 108)));
   style.Triggers.Add(focus);
   Trigger pressed = new Trigger { Property = ButtonBase.IsPressedProperty, Value = true };
   pressed.SetValue(Control.BackgroundProperty, new SolidColorBrush(Color.FromRgb(238, 204, 214)));
   pressed.SetValue(Control.BorderBrushProperty, new SolidColorBrush(Color.FromRgb(154, 44, 76)));
   style.Triggers.Add(pressed);
   Trigger disabled = new Trigger { Property = Button.IsEnabledProperty, Value = false };
   disabled.SetValue(Control.BackgroundProperty, new SolidColorBrush(Color.FromRgb(244, 245, 247)));
   disabled.SetValue(Control.ForegroundProperty, new SolidColorBrush(Color.FromRgb(150, 153, 162)));
   disabled.SetValue(Control.BorderBrushProperty, new SolidColorBrush(Color.FromRgb(210, 212, 218)));
   disabled.SetValue(Control.OpacityProperty, 0.78);
   style.Triggers.Add(disabled);
   return style;
  }
  void RaiseAppearanceChanged() {
   if (applyingAppearance) return;
   var appearanceHandler = AppearanceChanged; if (appearanceHandler != null) appearanceHandler(this, EventArgs.Empty);
  }
  void RaiseEvent(EventHandler handler) { if (handler != null) handler(this, EventArgs.Empty); }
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
  static string FormatSliderValue(double value, double maximum) { return maximum <= 2 ? Math.Round(value * 100).ToString("0") + "%" : Math.Round(value).ToString("0"); }
 }
}
