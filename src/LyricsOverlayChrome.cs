using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace AMLyrics {
 public sealed class LyricsLinePresenter : Grid {
  readonly TranslateTransform shift = new TranslateTransform();
  string text = "";
  List<LyricWord> words = new List<LyricWord>();
  LyricWordVisualSpan[] wordSpans = new LyricWordVisualSpan[0];
  FontFamily family = new FontFamily("Segoe UI");
  FontWeight weight = FontWeights.Normal;
  bool animateLongLines = true;
  bool strokeEnabled = true;
  bool motionStrokeEnabled = true;
  bool motionWordDriven;
  bool shadowEnabled = true;
  bool alignInkToTop;
  bool isPrimaryTrack;
  bool wordFloatEnabled;
  bool wordGlowEnabled;
  double requestedFontSize = LyricsLayoutMetrics.DefaultFontSize;
  Brush foregroundBrush = new SolidColorBrush(Color.FromRgb(244, 248, 255));
  Brush strokeBrush = new SolidColorBrush(Color.FromArgb(220, 20, 11, 36));
  Color highlightStartColor = Color.FromRgb(0xFF, 0x2A, 0x85);
  Color highlightEndColor = Color.FromRgb(0x00, 0xF0, 0xFF);
  Geometry glyphs;
  double textWidth;
  double drawingHeight;
  double drawingOffsetY;
  double lastMeasureWidth;
  double playbackSeconds;
  double currentProgressX;
  int activeWordIndex = -1;
  double activeWordProgress;
  double wordShiftX;
  double currentFloatOffsetY;

  public LyricsLinePresenter() {
   ClipToBounds = true;
   Focusable = false;
   shift.Changed += (s, e) => InvalidateVisual();
   AutomationProperties.SetName(this, "歌词显示轨道");
  }

  public string Text {
   get { return text; }
   set {
    string updated = value ?? "";
    if (text != updated || words.Count > 0) {
     if (text == updated && words.Count == 0) return;
     text = updated;
     words.Clear();
     RefreshLayout();
    }
   }
  }
  public IList<LyricWord> Words {
   get { return words.AsReadOnly(); }
   set { SetLyricLine(text, value); }
  }
  public bool IsPrimaryTrack {
   get { return isPrimaryTrack; }
   set { if (isPrimaryTrack != value) { isPrimaryTrack = value; RefreshLayout(); } }
  }
  public Color HighlightStartColor {
   get { return highlightStartColor; }
   set { if (highlightStartColor != value) { highlightStartColor = value; InvalidateVisual(); } }
  }
  public Color HighlightEndColor {
   get { return highlightEndColor; }
   set { if (highlightEndColor != value) { highlightEndColor = value; InvalidateVisual(); } }
  }
  public bool WordFloatEnabled {
   get { return wordFloatEnabled; }
   set { if (wordFloatEnabled != value) { wordFloatEnabled = value; RefreshLayout(); } }
  }
  public bool WordGlowEnabled {
   get { return wordGlowEnabled; }
   set { if (wordGlowEnabled != value) { wordGlowEnabled = value; InvalidateVisual(); } }
  }
  public double RequestedFontSize {
   get { return requestedFontSize; }
   set { double updated = LyricsLayoutMetrics.ClampTrackFontSize(value); if (requestedFontSize != updated) { requestedFontSize = updated; RefreshLayout(); } }
  }
  public bool AnimateLongLines {
   get { return animateLongLines; }
   set { if (animateLongLines != value) { animateLongLines = value; RefreshLayout(); } }
  }
  public Brush ForegroundBrush {
   get { return foregroundBrush; }
   set { foregroundBrush = value ?? Brushes.White; InvalidateVisual(); }
  }
  public Brush StrokeBrush {
   get { return strokeBrush; }
   set { strokeBrush = value ?? Brushes.Transparent; InvalidateVisual(); }
  }
  public bool StrokeEnabled {
   get { return strokeEnabled; }
   set { if (strokeEnabled != value) { strokeEnabled = value; RefreshLayout(); } }
  }
  public bool ShadowEnabled {
   get { return shadowEnabled; }
   set { if (shadowEnabled != value) { shadowEnabled = value; RefreshLayout(); } }
  }
  public FontFamily LyricsFontFamily {
   get { return family; }
   set { FontFamily updated = value ?? new FontFamily("Segoe UI"); if (!family.Equals(updated)) { family = updated; RefreshLayout(); } }
  }
  public FontWeight LyricsFontWeight {
   get { return weight; }
   set { if (weight != value) { weight = value; RefreshLayout(); } }
  }
  public LyricsLinePresentation Presentation { get; private set; }
  internal bool AlignInkToTop {
   get { return alignInkToTop; }
   set { if (alignInkToTop != value) { alignInkToTop = value; InvalidateVisual(); } }
  }
  internal bool HasActiveWordTiming { get { return isPrimaryTrack && wordSpans.Length > 0; } }
  internal double CurrentProgressX { get { return currentProgressX; } }
  internal double CurrentShiftX {
   get {
    if (Presentation == null || Presentation.Mode != LyricsLongLineMode.Marquee) return 0;
    return isPrimaryTrack && wordSpans.Length > 0 ? wordShiftX : shift.X;
   }
  }
  internal int ComputedWordSpanCount { get { return wordSpans.Length; } }
  internal double CurrentFloatOffsetY { get { return currentFloatOffsetY; } }

  public void SetLyricLine(string value, IList<LyricWord> lyricWords) {
   string updatedText = value ?? "";
   bool textChanged = text != updatedText;
   bool wordsChanged = !WordsEqual(words, lyricWords);
   if (!textChanged && !wordsChanged) return;
   text = updatedText;
   words = CloneWords(lyricWords);
   RefreshLayout();
  }

  public void SetPlaybackTime(double seconds) {
   playbackSeconds = double.IsNaN(seconds) || double.IsInfinity(seconds) ? 0 : Math.Max(0, seconds);
   UpdatePlaybackState();
   InvalidateVisual();
  }

  void RefreshLayout() { InvalidateMeasure(); InvalidateVisual(); }

  protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi) {
   base.OnDpiChanged(oldDpi, newDpi);
   RefreshLayout();
  }

  protected override Size MeasureOverride(Size availableSize) {
   double width = double.IsInfinity(availableSize.Width) ? 1 : Math.Max(1, availableSize.Width);
   lastMeasureWidth = width;
   var dpi = VisualTreeHelper.GetDpi(this);
   var typeface = new Typeface(family, FontStyles.Normal, weight, FontStretches.Normal);
   Func<string, double, FormattedText> format = (line, size) => LyricsLineLayoutEngine.CreateWpfFormattedText(line, size, typeface, dpi.PixelsPerDip);
   string lineText = text.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ').Replace('\u2028', ' ').Replace('\u2029', ' ');
   var requested = format(lineText.Length == 0 ? " " : lineText, requestedFontSize);
   var measured = requested;
   var previous = Presentation;
   Presentation = LyricsLineLayoutEngine.Layout(lineText, width, requestedFontSize, animateLongLines && SystemParameters.ClientAreaAnimation, (line, size) => {
    measured = size == requestedFontSize ? requested : format(line, size);
    return measured.WidthIncludingTrailingWhitespace;
   });
   if (Presentation.Mode == LyricsLongLineMode.Ellipsis) {
    string trimmed = TrimToWidth(lineText, width, value => format(value, Presentation.FontSize).WidthIncludingTrailingWhitespace);
    measured = format(trimmed, Presentation.FontSize);
   }
   textWidth = measured.WidthIncludingTrailingWhitespace;
   glyphs = measured.BuildGeometry(new Point());
   if (isPrimaryTrack && words != null && words.Count > 0 && Presentation.Mode != LyricsLongLineMode.Ellipsis && lineText.Length > 0) {
    wordSpans = BuildWordSpans(lineText, measured, glyphs, textWidth, words);
   } else {
    wordSpans = new LyricWordVisualSpan[0];
   }
   double extraTopPadding = isPrimaryTrack && wordFloatEnabled && wordSpans.Length > 0
    ? KaraokeSweepMath.ComputeWordFloatPeak(Presentation.FontSize)
    : 0;
   var vertical = LyricsLineLayoutEngine.MeasureVertical(measured, glyphs, strokeEnabled, shadowEnabled, dpi.DpiScaleY, extraTopPadding);
   drawingHeight = vertical.Height;
   drawingOffsetY = vertical.DrawingOffsetY;
   bool nextWordDriven = isPrimaryTrack && wordSpans.Length > 0;
   if (previous == null || previous.Text != Presentation.Text || previous.Mode != Presentation.Mode || previous.Overflow != Presentation.Overflow || previous.FontSize != Presentation.FontSize || motionStrokeEnabled != strokeEnabled || motionWordDriven != nextWordDriven) UpdateMotion();
   UpdatePlaybackState();
   double nominalHeight = Math.Ceiling(requested.Height * dpi.DpiScaleY + 2) / dpi.DpiScaleY + extraTopPadding;
   return new Size(width, Math.Max(drawingHeight, nominalHeight));
  }

  protected override Size ArrangeOverride(Size arrangeBounds) {
   Size arranged = base.ArrangeOverride(arrangeBounds);
   if (isPrimaryTrack && wordSpans.Length > 0 && Presentation != null && Presentation.Mode == LyricsLongLineMode.Marquee) {
    wordShiftX = KaraokeSweepMath.ComputeActiveWordShiftX(currentProgressX, arranged.Width, textWidth, strokeEnabled);
   }
   return arranged;
  }

  void UpdateMotion() {
   motionStrokeEnabled = strokeEnabled;
   motionWordDriven = isPrimaryTrack && wordSpans.Length > 0;
   shift.BeginAnimation(TranslateTransform.XProperty, null);
   shift.X = 0;
   if (Presentation.Mode == LyricsLongLineMode.Marquee && !motionWordDriven) {
    var animation = new DoubleAnimation(0, -(Presentation.Overflow + (strokeEnabled ? 2 : 0)), Presentation.MotionDuration) {
     AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever,
     BeginTime = TimeSpan.FromMilliseconds(450)
    };
    shift.BeginAnimation(TranslateTransform.XProperty, animation, HandoffBehavior.SnapshotAndReplace);
   }
  }

  void UpdatePlaybackState() {
   if (!isPrimaryTrack || wordSpans.Length == 0 || Presentation == null) {
    currentProgressX = 0;
    activeWordIndex = -1;
    activeWordProgress = 0;
    wordShiftX = 0;
    currentFloatOffsetY = 0;
    return;
   }
   int nextActiveIndex;
   double nextActiveProgress;
   double nextProgressX = KaraokeSweepMath.ComputeProgressX(wordSpans, playbackSeconds, textWidth, out nextActiveIndex, out nextActiveProgress);
   currentProgressX = nextProgressX;
   activeWordIndex = nextActiveIndex;
   activeWordProgress = nextActiveProgress;
   if (Presentation.Mode == LyricsLongLineMode.Marquee) {
    double viewportWidth = ActualWidth > 0 ? ActualWidth : lastMeasureWidth;
    wordShiftX = KaraokeSweepMath.ComputeActiveWordShiftX(nextProgressX, viewportWidth, textWidth, strokeEnabled);
   } else {
    wordShiftX = 0;
   }
   currentFloatOffsetY = wordFloatEnabled && activeWordIndex >= 0
    ? KaraokeSweepMath.ComputeWordFloatOffsetY(Presentation.FontSize, activeWordProgress)
    : 0;
  }

  protected override void OnRender(DrawingContext drawingContext) {
   base.OnRender(drawingContext);
   if (Presentation == null || glyphs == null || glyphs.IsEmpty()) return;
   double y = (ActualHeight - drawingHeight) / 2 + drawingOffsetY;
   if (alignInkToTop) {
    double glyphTop = glyphs.Bounds.Top;
    double inkTop = glyphTop - (strokeEnabled ? LyricsLineLayoutEngine.StrokeThickness / 2 : 0);
    if (shadowEnabled) inkTop = Math.Min(inkTop, glyphTop + LyricsLineLayoutEngine.ShadowOffsetY);
    y = 1 / VisualTreeHelper.GetDpi(this).DpiScaleY - inkTop;
   }

   Pen outline = strokeEnabled ? new Pen(strokeBrush, LyricsLineLayoutEngine.StrokeThickness) { LineJoin = PenLineJoin.Round } : null;
   Brush shadowBrush = shadowEnabled ? new SolidColorBrush(Color.FromArgb(205, 0, 0, 0)) : null;

   if (!isPrimaryTrack) {
    double staticX = Presentation.Mode == LyricsLongLineMode.Marquee ? shift.X : Math.Max(0, (ActualWidth - textWidth) / 2);
    RenderStaticLine(drawingContext, staticX, y, foregroundBrush, outline, shadowBrush, false);
    return;
   }

   var playedBrush = new LinearGradientBrush(highlightStartColor, highlightEndColor, new Point(0, 0), new Point(Math.Max(1, textWidth), 0)) {
    MappingMode = BrushMappingMode.Absolute
   };

   if (wordSpans.Length == 0) {
    double lineX = Presentation.Mode == LyricsLongLineMode.Marquee ? shift.X : Math.Max(0, (ActualWidth - textWidth) / 2);
    RenderStaticLine(drawingContext, lineX, y, playedBrush, outline, shadowBrush, wordGlowEnabled);
    return;
   }

   double x = Presentation.Mode == LyricsLongLineMode.Marquee
    ? KaraokeSweepMath.ComputeActiveWordShiftX(currentProgressX, ActualWidth, textWidth, strokeEnabled)
    : Math.Max(0, (ActualWidth - textWidth) / 2);

   LinearGradientBrush opacityMask = null;
   if (currentProgressX > 0.01) {
    double feather = KaraokeSweepMath.ComputeFeatherWidth(Presentation.FontSize);
    double maskStartX = currentProgressX;
    double maskEndX = currentProgressX + feather;
    double brushWidth = Math.Max(1.0, Math.Max(textWidth, maskEndX));
    double stop1 = Math.Min(1.0, maskStartX / brushWidth);
    double stop2 = Math.Min(1.0, maskEndX / brushWidth);
    var stops = new GradientStopCollection();
    stops.Add(new GradientStop(Color.FromArgb(255, 255, 255, 255), 0.0));
    stops.Add(new GradientStop(Color.FromArgb(255, 255, 255, 255), stop1));
    stops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), stop2));
    if (stop2 < 1.0) {
     stops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 1.0));
    }
    opacityMask = new LinearGradientBrush(stops, new Point(0, 0), new Point(brushWidth, 0)) {
     MappingMode = BrushMappingMode.Absolute
    };
   }

   bool floatActive = wordFloatEnabled && activeWordIndex >= 0 && activeWordIndex < wordSpans.Length && Math.Abs(currentFloatOffsetY) > 0.05;
   if (!floatActive) {
    RenderWordSweepSlice(drawingContext, x, y, playedBrush, outline, shadowBrush, opacityMask);
    return;
   }

   LyricWordVisualSpan activeSpan = wordSpans[activeWordIndex];
   double leftBoundary = Math.Max(0, Math.Min(ActualWidth, x + activeSpan.LeftX));
   double rightBoundary = Math.Max(leftBoundary, Math.Min(ActualWidth, x + activeSpan.RightX));

   if (leftBoundary > 0.01) {
    drawingContext.PushClip(new RectangleGeometry(new Rect(0, 0, leftBoundary, ActualHeight)));
    RenderWordSweepSlice(drawingContext, x, y, playedBrush, outline, shadowBrush, opacityMask);
    drawingContext.Pop();
   }
   if (rightBoundary > leftBoundary + 0.01) {
    drawingContext.PushClip(new RectangleGeometry(new Rect(leftBoundary, 0, rightBoundary - leftBoundary, ActualHeight)));
    RenderWordSweepSlice(drawingContext, x, y + currentFloatOffsetY, playedBrush, outline, shadowBrush, opacityMask);
    drawingContext.Pop();
   }
   if (ActualWidth > rightBoundary + 0.01) {
    drawingContext.PushClip(new RectangleGeometry(new Rect(rightBoundary, 0, ActualWidth - rightBoundary, ActualHeight)));
    RenderWordSweepSlice(drawingContext, x, y, playedBrush, outline, shadowBrush, opacityMask);
    drawingContext.Pop();
   }
  }

  void RenderStaticLine(DrawingContext drawingContext, double x, double y, Brush fillBrush, Pen outline, Brush shadowBrush, bool withGlow) {
   drawingContext.PushTransform(new TranslateTransform(x, y));
   if (shadowBrush != null) {
    drawingContext.PushTransform(new TranslateTransform(0, LyricsLineLayoutEngine.ShadowOffsetY));
    drawingContext.DrawGeometry(shadowBrush, null, glyphs);
    drawingContext.Pop();
   }
   if (withGlow) DrawGlowGeometry(drawingContext, glyphs);
   drawingContext.DrawGeometry(fillBrush, outline, glyphs);
   drawingContext.Pop();
  }

  void RenderWordSweepSlice(DrawingContext drawingContext, double x, double y, Brush playedBrush, Pen outline, Brush shadowBrush, LinearGradientBrush opacityMask) {
   drawingContext.PushTransform(new TranslateTransform(x, y));
   if (shadowBrush != null) {
    drawingContext.PushTransform(new TranslateTransform(0, LyricsLineLayoutEngine.ShadowOffsetY));
    drawingContext.DrawGeometry(shadowBrush, null, glyphs);
    drawingContext.Pop();
   }
   drawingContext.DrawGeometry(foregroundBrush, outline, glyphs);
   if (opacityMask != null) {
    drawingContext.PushOpacityMask(opacityMask);
    if (wordGlowEnabled) DrawGlowGeometry(drawingContext, glyphs);
    drawingContext.DrawGeometry(playedBrush, null, glyphs);
    drawingContext.Pop();
   }
   drawingContext.Pop();
  }

  void DrawGlowGeometry(DrawingContext drawingContext, Geometry geometry) {
   Color glowStart = Color.FromArgb(85, highlightStartColor.R, highlightStartColor.G, highlightStartColor.B);
   Color glowEnd = Color.FromArgb(85, highlightEndColor.R, highlightEndColor.G, highlightEndColor.B);
   var glowBrush = new LinearGradientBrush(glowStart, glowEnd, new Point(0, 0), new Point(Math.Max(1, textWidth), 0)) {
    MappingMode = BrushMappingMode.Absolute
   };
   double thickness = Math.Max(3.5, Presentation.FontSize * 0.18);
   Pen glowPen = new Pen(glowBrush, thickness) { LineJoin = PenLineJoin.Round };
   drawingContext.DrawGeometry(null, glowPen, geometry);
  }

  static LyricWordVisualSpan[] BuildWordSpans(string lineText, FormattedText measured, Geometry glyphs, double textWidth, IList<LyricWord> sourceWords) {
   if (string.IsNullOrEmpty(lineText) || measured == null || glyphs == null || glyphs.IsEmpty() || sourceWords == null || sourceWords.Count == 0) {
    return new LyricWordVisualSpan[0];
   }
   int count = sourceWords.Count;
   bool[] hasGeo = new bool[count];
   double[] lefts = new double[count];
   double[] rights = new double[count];
   double[] starts = new double[count];
   double[] ends = new double[count];
   int[] charStarts = new int[count];
   int[] charLengths = new int[count];

   Rect glyphBounds = glyphs.Bounds;
   double glyphLeft = glyphBounds.IsEmpty ? 0 : Math.Max(0, glyphBounds.Left);
   double glyphRight = glyphBounds.IsEmpty ? Math.Max(glyphLeft, textWidth) : Math.Max(glyphLeft, glyphBounds.Right);

   bool anyGeo = false;
   for (int i = 0; i < count; i++) {
    LyricWord word = sourceWords[i];
    if (word == null) {
     starts[i] = i > 0 ? ends[i - 1] : 0;
     ends[i] = starts[i];
     continue;
    }
    starts[i] = Math.Max(0, word.StartSeconds);
    ends[i] = Math.Max(starts[i], word.EndSeconds);
    int charStart = Math.Max(0, Math.Min(lineText.Length, word.StartCharIndex));
    int charLen = Math.Max(0, Math.Min(lineText.Length - charStart, word.Length));
    charStarts[i] = charStart;
    charLengths[i] = charLen;
    if (charLen > 0) {
     Geometry hg = measured.BuildHighlightGeometry(new Point(0, 0), charStart, charLen);
     if (hg != null && !hg.Bounds.IsEmpty) {
      hasGeo[i] = true;
      lefts[i] = Clamp(hg.Bounds.Left, glyphLeft, glyphRight);
      rights[i] = Clamp(Math.Max(lefts[i], hg.Bounds.Right), lefts[i], glyphRight);
      anyGeo = true;
     }
    }
   }

   if (!anyGeo) {
    double step = (glyphRight - glyphLeft) / count;
    for (int i = 0; i < count; i++) {
     lefts[i] = glyphLeft + i * step;
     rights[i] = glyphLeft + (i + 1) * step;
    }
   } else {
    int idx = 0;
    while (idx < count) {
     if (hasGeo[idx]) {
      idx++;
      continue;
     }
     int runStart = idx;
     while (idx < count && !hasGeo[idx]) idx++;
     int runEnd = idx - 1;
     double anchorLeft = runStart > 0 ? rights[runStart - 1] : glyphLeft;
     double anchorRight = idx < count ? lefts[idx] : glyphRight;
     if (anchorRight < anchorLeft) anchorRight = anchorLeft;
     double step = (anchorRight - anchorLeft) / (runEnd - runStart + 1);
     for (int k = runStart; k <= runEnd; k++) {
      lefts[k] = anchorLeft + (k - runStart) * step;
      rights[k] = anchorLeft + (k - runStart + 1) * step;
     }
    }
   }

   double cursor = glyphLeft;
   for (int i = 0; i < count; i++) {
    double l = Clamp(lefts[i], glyphLeft, glyphRight);
    double r = Clamp(rights[i], l, glyphRight);
    l = Math.Max(cursor, l);
    r = Math.Max(l, r);
    lefts[i] = l;
    rights[i] = r;
    cursor = r;
   }
   lefts[0] = glyphLeft;
   if (rights[0] < lefts[0]) rights[0] = lefts[0];
   rights[count - 1] = Math.Max(lefts[count - 1], glyphRight);

   LyricWordVisualSpan[] spans = new LyricWordVisualSpan[count];
   for (int i = 0; i < count; i++) {
    spans[i] = new LyricWordVisualSpan(starts[i], ends[i], lefts[i], rights[i], charStarts[i], charLengths[i]);
   }
   return spans;
  }

  static List<LyricWord> CloneWords(IList<LyricWord> source) {
   var copy = new List<LyricWord>();
   if (source == null) return copy;
   for (int i = 0; i < source.Count; i++) {
    LyricWord w = source[i];
    if (w != null) copy.Add(w.Clone());
   }
   return copy;
  }

  static bool WordsEqual(IList<LyricWord> a, IList<LyricWord> b) {
   int countA = a == null ? 0 : a.Count;
   int countB = b == null ? 0 : b.Count;
   if (countA != countB) return false;
   for (int i = 0; i < countA; i++) {
    LyricWord wa = a[i];
    LyricWord wb = b[i];
    if (wa == null && wb == null) continue;
    if (wa == null || wb == null) return false;
    if (wa.StartSeconds != wb.StartSeconds || wa.EndSeconds != wb.EndSeconds ||
     wa.StartCharIndex != wb.StartCharIndex || wa.Length != wb.Length ||
     wa.Text != wb.Text) {
     return false;
    }
   }
   return true;
  }

  static double Clamp(double value, double minimum, double maximum) {
   if (maximum < minimum) return minimum;
   return Math.Max(minimum, Math.Min(maximum, value));
  }

  static string TrimToWidth(string text, double width, Func<string, double> measure) {
   if (string.IsNullOrEmpty(text)) return "";
   string ellipsis = "…";
   int end = text.Length;
   while (end > 1 && measure(text.Substring(0, end) + ellipsis) > width) end--;
   return end <= 1 ? ellipsis : text.Substring(0, end) + ellipsis;
  }

 }
 public sealed class LyricsOverlayChrome : Grid {
  readonly Border frame;
  readonly Popup toolbarPopup;
  readonly Grid toolbarSurface;
  readonly StackPanel buttonPanel;
  readonly Button settingsButton;
  readonly Button lockButton;
  readonly Button closeButton;
  readonly Button unlockButton;
  readonly List<Button> interactiveButtons = new List<Button>();
  bool locked;
  bool hovered;
  bool resizing;
  bool settingsOpen;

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
    Orientation = Orientation.Horizontal,
    HorizontalAlignment = HorizontalAlignment.Center,
    VerticalAlignment = VerticalAlignment.Top
   };
   settingsButton = MakeButton("⚙", "打开歌词设置", delegate { RaiseEvent(SettingsRequested); });
   lockButton = MakeButton("🔒", "锁定歌词位置和尺寸", delegate { RaiseEvent(ToggleLockRequested); });
   lockButton.FontFamily = new FontFamily("Segoe UI Emoji, Segoe UI Symbol, Segoe UI");
   closeButton = MakeButton("×", "关闭歌词显示", delegate { RaiseEvent(CloseRequested); });
    buttonPanel.Children.Add(settingsButton);
    buttonPanel.Children.Add(lockButton);
    buttonPanel.Children.Add(closeButton);
    interactiveButtons.Add(settingsButton);
    interactiveButtons.Add(lockButton);
    interactiveButtons.Add(closeButton);
    unlockButton = MakeButton("🔓", "解锁歌词位置和尺寸", delegate { RaiseEvent(ToggleLockRequested); });
    unlockButton.FontFamily = new FontFamily("Segoe UI Emoji, Segoe UI Symbol, Segoe UI");
    unlockButton.HorizontalAlignment = HorizontalAlignment.Center;
    unlockButton.VerticalAlignment = VerticalAlignment.Top;
    unlockButton.IsEnabled = false;
    toolbarSurface = new Grid { Background = Brushes.Transparent };
    toolbarSurface.Children.Add(buttonPanel);
    toolbarSurface.Children.Add(unlockButton);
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
    UpdateVisibility();
    AutomationProperties.SetName(this, "歌词悬停控件");
   }

   public event EventHandler SettingsRequested;
   public event EventHandler ToggleLockRequested;
   public event EventHandler CloseRequested;
   public bool IsLocked { get { return locked; } }
   public StackPanel Toolbar { get { return buttonPanel; } }
   public Border Frame { get { return frame; } }
   public Button SettingsButton { get { return settingsButton; } }
   public Button LockButton { get { return lockButton; } }
   public Button UnlockButton { get { return unlockButton; } }
   internal FrameworkElement HoverToolbarSurface { get { return toolbarSurface; } }

   static CustomPopupPlacement[] PlaceToolbar(Size popupSize, Size targetSize, Point offset) {
    double left = (targetSize.Width - popupSize.Width) / 2;
    return new[] {
     new CustomPopupPlacement(new Point(left, -popupSize.Height), PopupPrimaryAxis.Horizontal),
     new CustomPopupPlacement(new Point(left, targetSize.Height), PopupPrimaryAxis.Horizontal)
    };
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
    frame.Visibility = (hovered || resizing || settingsOpen) && !locked ? Visibility.Visible : Visibility.Collapsed;
    buttonPanel.Visibility = showUnlockedControls ? Visibility.Visible : Visibility.Collapsed;
    unlockButton.Visibility = hovered && locked ? Visibility.Visible : Visibility.Collapsed;
    toolbarPopup.IsOpen = showUnlockedControls || (hovered && locked && !resizing);
   }

  Button MakeButton(string glyph, string name, Action action) {
   Button button = new Button {
    Content = glyph, Width = 32, Height = 30, Margin = new Thickness(2), Padding = new Thickness(0),
    FontSize = 14, Focusable = true, ToolTip = name, Style = CreateButtonStyle()
   };
   AutomationProperties.SetName(button, name);
   button.Click += (s, e) => {
    bool unlock = button == unlockButton;
    if ((unlock ? hovered : (hovered || settingsOpen)) && (unlock || !locked) && button.IsEnabled && action != null) action();
   };
   return button;
  }

  Style CreateButtonStyle() {
   Style style = new Style(typeof(Button));
   style.Setters.Add(new Setter(Control.BackgroundProperty, new SolidColorBrush(Color.FromArgb(188, 18, 19, 24))));
   style.Setters.Add(new Setter(Control.ForegroundProperty, new SolidColorBrush(Color.FromRgb(255, 247, 250))));
   style.Setters.Add(new Setter(Control.BorderBrushProperty, new SolidColorBrush(Color.FromArgb(150, 255, 255, 255))));
   style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
   style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Center));
   style.Setters.Add(new Setter(Control.VerticalContentAlignmentProperty, VerticalAlignment.Center));
   ControlTemplate template = new ControlTemplate(typeof(Button));
   FrameworkElementFactory border = new FrameworkElementFactory(typeof(Border));
   border.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
   border.SetBinding(Border.BackgroundProperty, new Binding("Background") { RelativeSource = RelativeSource.TemplatedParent });
   border.SetBinding(Border.BorderBrushProperty, new Binding("BorderBrush") { RelativeSource = RelativeSource.TemplatedParent });
   border.SetBinding(Border.BorderThicknessProperty, new Binding("BorderThickness") { RelativeSource = RelativeSource.TemplatedParent });
   FrameworkElementFactory content = new FrameworkElementFactory(typeof(ContentPresenter));
   content.SetBinding(ContentPresenter.ContentProperty, new Binding("Content") { RelativeSource = RelativeSource.TemplatedParent });
   content.SetBinding(ContentPresenter.ContentTemplateProperty, new Binding("ContentTemplate") { RelativeSource = RelativeSource.TemplatedParent });
   content.SetBinding(ContentPresenter.ContentTemplateSelectorProperty, new Binding("ContentTemplateSelector") { RelativeSource = RelativeSource.TemplatedParent });
   content.SetBinding(ContentPresenter.ContentStringFormatProperty, new Binding("ContentStringFormat") { RelativeSource = RelativeSource.TemplatedParent });
   content.SetBinding(TextElement.ForegroundProperty, new Binding("Foreground") { RelativeSource = RelativeSource.TemplatedParent });
   content.SetBinding(TextElement.FontFamilyProperty, new Binding("FontFamily") { RelativeSource = RelativeSource.TemplatedParent });
   content.SetBinding(TextElement.FontSizeProperty, new Binding("FontSize") { RelativeSource = RelativeSource.TemplatedParent });
   content.SetBinding(TextElement.FontStretchProperty, new Binding("FontStretch") { RelativeSource = RelativeSource.TemplatedParent });
   content.SetBinding(TextElement.FontStyleProperty, new Binding("FontStyle") { RelativeSource = RelativeSource.TemplatedParent });
   content.SetBinding(TextElement.FontWeightProperty, new Binding("FontWeight") { RelativeSource = RelativeSource.TemplatedParent });
   content.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
   content.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
   border.AppendChild(content); template.VisualTree = border; style.Setters.Add(new Setter(Control.TemplateProperty, template));
   Trigger hover = new Trigger { Property = Button.IsMouseOverProperty, Value = true };
   hover.SetValue(Control.BackgroundProperty, new SolidColorBrush(Color.FromArgb(228, 56, 40, 50)));
   hover.SetValue(Control.ForegroundProperty, Brushes.White);
   style.Triggers.Add(hover);
   Trigger focus = new Trigger { Property = Button.IsKeyboardFocusedProperty, Value = true };
   focus.SetValue(Control.BorderBrushProperty, new SolidColorBrush(Color.FromRgb(255, 166, 184)));
   focus.SetValue(Control.BackgroundProperty, new SolidColorBrush(Color.FromArgb(238, 72, 43, 56)));
   focus.SetValue(Control.ForegroundProperty, Brushes.White);
   style.Triggers.Add(focus);
   Trigger disabled = new Trigger { Property = Button.IsEnabledProperty, Value = false };
   disabled.SetValue(Control.BackgroundProperty, new SolidColorBrush(Color.FromArgb(120, 30, 30, 35)));
   disabled.SetValue(Control.ForegroundProperty, new SolidColorBrush(Color.FromRgb(165, 165, 172)));
   disabled.SetValue(Control.BorderBrushProperty, new SolidColorBrush(Color.FromArgb(75, 180, 180, 188)));
   style.Triggers.Add(disabled);
   return style;
  }

  void UpdateButtonStates() {
   for (int i = 0; i < interactiveButtons.Count; i++) interactiveButtons[i].IsEnabled = !locked;
   if (unlockButton != null) unlockButton.IsEnabled = locked;
  }
  void RaiseEvent(EventHandler handler) { if (handler != null) handler(this, EventArgs.Empty); }
 }
}
