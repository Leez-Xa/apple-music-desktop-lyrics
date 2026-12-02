using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace AMLyrics {
 public enum LyricsHorizontalAnchor { Center, Left, Right }

 public struct LyricWordVisualSpan {
  public double StartSeconds;
  public double EndSeconds;
  public double LeftX;
  public double RightX;
  public int StartCharIndex;
  public int Length;

  public LyricWordVisualSpan(double startSeconds, double endSeconds, double leftX, double rightX, int startCharIndex, int length) {
   StartSeconds = startSeconds;
   EndSeconds = endSeconds;
   LeftX = leftX;
   RightX = rightX;
   StartCharIndex = startCharIndex;
   Length = length;
  }
 }

 public static class KaraokeSweepMath {
  public const double MaxTimedMarqueeDurationSeconds = 9.0;

  public static double ComputeFeatherWidth(double fontSize) {
   return Clamp(fontSize * 0.22, 4.5, 14.0);
  }

  public static double ComputeWordFloatPeak(double fontSize) {
   return Clamp(fontSize * 0.09, 1.8, 4.2);
  }

  public static double ComputeWordFloatOffsetY(double fontSize, double wordProgress) {
   return -ComputeWordFloatPeak(fontSize) * Math.Sin(Clamp(wordProgress, 0, 1) * Math.PI);
  }

  public static double EaseOutCubic(double t) {
   double clamped = Clamp(t, 0, 1);
   double inv = 1.0 - clamped;
   return 1.0 - inv * inv * inv;
  }

  public static double ComputeWordSwellEnvelope(double wordProgress) {
   double p = Clamp(wordProgress, 0, 1);
   if (p <= 0.35) {
    return EaseOutCubic(p / 0.35);
   }
   double u = (p - 0.35) / 0.65;
   return 0.5 * (1.0 + Math.Cos(u * Math.PI));
  }

  public static double ComputeWordSwellPeakLift(double fontSize) {
   return Clamp(fontSize * 0.05, 1.2, 2.0);
  }

  public static double ComputeWordSwellScale(double wordProgress) {
   return 1.0 + 0.05 * ComputeWordSwellEnvelope(wordProgress);
  }

  public static double ComputeWordSwellOffsetY(double fontSize, double wordProgress) {
   return -ComputeWordSwellPeakLift(fontSize) * ComputeWordSwellEnvelope(wordProgress);
  }

  public static double ComputeProgressX(IList<LyricWordVisualSpan> spans, double playbackSeconds, double textWidth, out int activeWordIndex, out double activeWordProgress) {
   activeWordIndex = -1;
   activeWordProgress = 0;
   double safeWidth = Math.Max(0, textWidth);
   if (spans == null || spans.Count == 0 || double.IsNaN(playbackSeconds) || double.IsInfinity(playbackSeconds)) return 0;
   if (playbackSeconds <= spans[0].StartSeconds) return 0;
   int lastIndex = spans.Count - 1;
   if (playbackSeconds >= spans[lastIndex].EndSeconds) return safeWidth;

   for (int i = 0; i < spans.Count; i++) {
    LyricWordVisualSpan span = spans[i];
    if (playbackSeconds >= span.StartSeconds && playbackSeconds < span.EndSeconds) {
     double duration = Math.Max(0.001, span.EndSeconds - span.StartSeconds);
     double ratio = Clamp((playbackSeconds - span.StartSeconds) / duration, 0, 1);
     activeWordIndex = i;
     activeWordProgress = ratio;
     double left = Clamp(span.LeftX, 0, safeWidth);
     double right = Clamp(Math.Max(left, span.RightX), 0, safeWidth);
     return left + ratio * (right - left);
    }
    if (i < lastIndex && playbackSeconds >= span.EndSeconds && playbackSeconds < spans[i + 1].StartSeconds) {
     return Clamp(span.RightX, 0, safeWidth);
    }
   }

   for (int i = lastIndex; i >= 0; i--) {
    if (playbackSeconds >= spans[i].EndSeconds) return Clamp(spans[i].RightX, 0, safeWidth);
   }
   return 0;
  }

  public static double ComputeActiveWordShiftX(double progressX, double viewportWidth, double textWidth, bool strokeEnabled) {
   if (viewportWidth <= 0 || textWidth <= viewportWidth) return 0;
   double maxShift = Math.Max(0, textWidth - viewportWidth + (strokeEnabled ? 2.0 : 0.0));
   double shift = Clamp(progressX - viewportWidth / 2.0, 0, maxShift);
   return shift <= 0 ? 0 : -shift;
  }

  public static double ComputeTimedLineScrollShift(double playbackSeconds, double lineStartSeconds, double lineEndSeconds, double viewportSpan, double contentSpan, bool strokeEnabled) {
   if (!IsFinite(viewportSpan) || !IsFinite(contentSpan) || viewportSpan <= 0.0 || contentSpan <= viewportSpan) return 0.0;
   double maxShift = Math.Max(0.0, contentSpan - viewportSpan + (strokeEnabled ? 2.0 : 0.0));
   if (maxShift <= 0.0) return 0.0;
   if (!IsFinite(playbackSeconds) || !IsFinite(lineStartSeconds) || !IsFinite(lineEndSeconds) || lineEndSeconds <= lineStartSeconds) return 0.0;

   double effectiveDuration = Math.Min(lineEndSeconds - lineStartSeconds, MaxTimedMarqueeDurationSeconds);
   if (effectiveDuration < 0.05) return 0.0;

   double elapsed = playbackSeconds - lineStartSeconds;
   if (elapsed <= 0.0) return 0.0;
   if (elapsed >= effectiveDuration) return -maxShift;

   double headHold = Clamp(effectiveDuration * 0.10, 0.12, 0.80);
   double tailHold = Clamp(effectiveDuration * 0.12, 0.15, 1.00);
   double holdSum = headHold + tailHold;
   double maxHoldSum = effectiveDuration * 0.30;
   if (holdSum > maxHoldSum && holdSum > 0.0) {
    double scale = maxHoldSum / holdSum;
    headHold *= scale;
    tailHold *= scale;
   }

   double travel = Math.Max(0.05, effectiveDuration - headHold - tailHold);
   if (elapsed <= headHold) return 0.0;
   if (elapsed >= effectiveDuration - tailHold) return -maxShift;

   double progress = Clamp((elapsed - headHold) / travel, 0.0, 1.0);
   return progress <= 0.0 ? 0.0 : -progress * maxShift;
  }

  static bool IsFinite(double value) {
   return !double.IsNaN(value) && !double.IsInfinity(value);
  }

  static double Clamp(double value, double minimum, double maximum) {
   if (maximum < minimum) return minimum;
   return Math.Max(minimum, Math.Min(maximum, value));
  }
 }

 public sealed class LyricsLinePresentation {
  public readonly string Text;
  public readonly double FontSize;
  public readonly LyricsLongLineMode Mode;
  public readonly double Overflow;
  public readonly TimeSpan MotionDuration;

  public LyricsLinePresentation(string text, double fontSize, LyricsLongLineMode mode, double overflow, TimeSpan motionDuration) {
   Text = text ?? ""; FontSize = fontSize; Mode = mode;
   Overflow = overflow; MotionDuration = motionDuration;
  }
 }

 internal struct LyricsLineVerticalMetrics {
  public readonly double Height;
  public readonly double DrawingOffsetY;

  public LyricsLineVerticalMetrics(double height, double drawingOffsetY) {
   Height = height;
   DrawingOffsetY = drawingOffsetY;
  }
 }

 public static class LyricsLineLayoutEngine {
  internal const double StrokeThickness = 1.35;
  internal const double ShadowOffsetY = 1.0;

  public static LyricsLinePresentation Layout(string text, double availableWidth, double requestedFontSize, bool animate, Func<string, double, double> measure) {
   if (measure == null) throw new ArgumentNullException("measure");
   text = text ?? "";
   availableWidth = Math.Max(1, availableWidth);
   double fontSize = LyricsLayoutMetrics.ClampTrackFontSize(requestedFontSize);
   if (text.Length == 0) return new LyricsLinePresentation(text, fontSize, LyricsLongLineMode.Fit, 0, TimeSpan.Zero);

   double measured = Math.Max(0, measure(text, fontSize));
   if (measured <= availableWidth) return new LyricsLinePresentation(text, fontSize, LyricsLongLineMode.Fit, 0, TimeSpan.Zero);

   double overflow = Math.Max(0, measured - availableWidth);
   if (!animate) return new LyricsLinePresentation(text, fontSize, LyricsLongLineMode.Ellipsis, overflow, TimeSpan.Zero);
   double seconds = Math.Max(2.5, Math.Min(12.0, overflow / 35.0 + 2.5));
   return new LyricsLinePresentation(text, fontSize, LyricsLongLineMode.Marquee, overflow, TimeSpan.FromSeconds(seconds));
  }

  internal static FormattedText CreateWpfFormattedText(string text, double fontSize, Typeface typeface, double pixelsPerDip) {
   return new FormattedText(text ?? "", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, fontSize, Brushes.White, pixelsPerDip);
  }

  internal static LyricsLineVerticalMetrics MeasureVertical(FormattedText formatted, Geometry glyphs, bool strokeEnabled, bool shadowEnabled, double dpiScaleY) {
   return MeasureVertical(formatted, glyphs, strokeEnabled, shadowEnabled, dpiScaleY, 0);
  }

  internal static LyricsLineVerticalMetrics MeasureVertical(FormattedText formatted, Geometry glyphs, bool strokeEnabled, bool shadowEnabled, double dpiScaleY, double extraTopPadding) {
   double top = 0;
   double bottom = formatted.Height;
   Rect glyphBounds = glyphs.Bounds;
   if (!glyphBounds.IsEmpty) {
    double strokeRadius = strokeEnabled ? StrokeThickness / 2 : 0;
    top = Math.Min(top, glyphBounds.Top - strokeRadius);
    bottom = Math.Max(bottom, glyphBounds.Bottom + strokeRadius);
    if (shadowEnabled) {
     top = Math.Min(top, glyphBounds.Top + ShadowOffsetY);
     bottom = Math.Max(bottom, glyphBounds.Bottom + ShadowOffsetY);
    }
   }
   if (extraTopPadding > 0) {
    top -= extraTopPadding;
   }

   double topPixels = Math.Floor(top * dpiScaleY) - 1;
   double bottomPixels = Math.Ceiling(bottom * dpiScaleY) + 1;
   return new LyricsLineVerticalMetrics((bottomPixels - topPixels) / dpiScaleY, -topPixels / dpiScaleY);
  }

  static double Clamp(double value, double minimum, double maximum) {
   return Math.Max(minimum, Math.Min(maximum, value));
  }
 }

 public static class LyricsLayoutMetrics {
  public const double MinimumWidth = 420;
  public const double MaximumWidth = 1400;
  public const double DefaultWidth = 760;
  public const double MinimumAdaptiveWidth = 260;
  public const double MinimumHeight = 64;
  public const double MaximumHeight = 260;
  public const double MaximumThreeTrackHeight = 340;
  public const double MinimumVerticalHeight = LyricsDisplaySettings.MinimumVerticalHeight;
  public const double MaximumVerticalHeight = LyricsDisplaySettings.MaximumVerticalHeight;
  public const double DefaultVerticalHeight = LyricsDisplaySettings.DefaultVerticalHeight;
  public const double DefaultFontSize = 30;
  public const double MinimumFontSize = 20;
  public const double MaximumFontSize = 60;
  public const double MinimumSecondaryFontSize = 14;
  public const double HorizontalPadding = 22;
  public const double VerticalPadding = 16;
  public const double TrackGap = 4;
  public const double CompactTrackGap = 2;
  public const double VerticalColumnGap = 8;
  public const double NextLineScale = 0.68;
  public const double SecondaryThreeTrackScale = 0.60;
  public const double BackgroundVocalsScale = 0.68;

  public static double ClampWidth(double width) { return Clamp(width, MinimumWidth, MaximumWidth); }
  public static double ClampVerticalHeight(double height) { return Clamp(height, MinimumVerticalHeight, MaximumVerticalHeight); }
  public static double ClampFontSize(double size) { return Clamp(size, MinimumFontSize, MaximumFontSize); }
  public static double ClampTrackFontSize(double size) { return Clamp(size, MinimumSecondaryFontSize, MaximumFontSize); }
  public static double NextLineFontSize(double currentSize) { return Math.Max(MinimumSecondaryFontSize, ClampFontSize(currentSize) * NextLineScale); }
  public static double SecondaryThreeTrackFontSize(double currentSize) {
   double clamped = ClampFontSize(currentSize);
   double scaled = Math.Max(MinimumSecondaryFontSize, clamped * SecondaryThreeTrackScale);
   return clamped > MinimumSecondaryFontSize ? Math.Min(clamped - 1, scaled) : MinimumSecondaryFontSize;
  }
  public static double BackgroundVocalsFontSize(double primarySize) {
   return Math.Max(11.0, Math.Round(ClampTrackFontSize(primarySize) * BackgroundVocalsScale, 1));
  }
  public static double ComputeVerticalResizeFontSize(double startFontSize, double startHeight, double deltaY, bool topEdge) {
   double safeStartSize = ClampFontSize(startFontSize);
   if (startHeight <= 0) return safeStartSize;
   double targetHeight = topEdge ? startHeight - deltaY : startHeight + deltaY;
   return ClampFontSize(Math.Round(safeStartSize * (targetHeight / startHeight), 1));
  }
  public static double ComputeVerticalModeHeightResize(double startHeight, double deltaY, bool topEdge) {
   double safeStart = ClampVerticalHeight(startHeight);
   double target = topEdge ? safeStart - deltaY : safeStart + deltaY;
   return ClampVerticalHeight(Math.Round(target));
  }
  public static double ComputeVerticalModeHorizontalFontResize(double startFontSize, double startWidth, double deltaX, bool leftEdge) {
   double safeStart = ClampFontSize(startFontSize);
   if (startWidth <= 0) return safeStart;
   double targetWidth = leftEdge ? startWidth - deltaX : startWidth + deltaX;
   return ClampFontSize(Math.Round(safeStart * (targetWidth / startWidth), 1));
  }
  public static double ComputeVerticalColumnWidth(double fontSize, bool strokeEnabled) {
   double clamped = ClampTrackFontSize(fontSize);
   return Math.Ceiling(clamped * 1.45 + (strokeEnabled ? 4.0 : 2.0));
  }
  public static LyricsHorizontalAnchor ResolveHorizontalAnchor(bool duetAlignmentEnabled, bool hasDuetAgents, bool isSecondaryAgent) {
   if (!duetAlignmentEnabled || !hasDuetAgents) return LyricsHorizontalAnchor.Center;
   return isSecondaryAgent ? LyricsHorizontalAnchor.Right : LyricsHorizontalAnchor.Left;
  }
  public static double ComputeAdaptiveWidth(double desiredContentWidth, double userMaxWidth, double horizontalPadding) {
   double maxW = ClampWidth(userMaxWidth);
   double minW = Math.Min(MinimumAdaptiveWidth, maxW);
   double target = Math.Max(0, desiredContentWidth) + horizontalPadding * 2.0 + 16.0;
   return Clamp(target, minW, maxW);
  }
  public static double StepAdaptiveWidth(double currentWidth, double targetWidth, double dtSeconds) {
   if (double.IsNaN(currentWidth) || double.IsInfinity(currentWidth)) return targetWidth;
   if (Math.Abs(targetWidth - currentWidth) < 0.5) return targetWidth;
   double safeDt = Clamp(dtSeconds, 0.005, 0.25);
   double alpha = 1.0 - Math.Exp(-safeDt * 10.0);
   return currentWidth + (targetWidth - currentWidth) * alpha;
  }

  static double Clamp(double value, double minimum, double maximum) {
   return Math.Max(minimum, Math.Min(maximum, value));
  }
 }

 public sealed class VerticalTextRun {
  public readonly string Text;
  public readonly int StartCharIndex;
  public readonly int Length;
  public readonly bool IsRotated;

  public VerticalTextRun(string text, int startCharIndex, int length, bool isRotated) {
   Text = text ?? "";
   StartCharIndex = startCharIndex;
   Length = length;
   IsRotated = isRotated;
  }
 }

 public static class VerticalTextLayoutEngine {
  public static bool IsLatinOrDigit(char c) {
   return (c >= 'A' && c <= 'Z') ||
    (c >= 'a' && c <= 'z') ||
    (c >= '0' && c <= '9') ||
    (c >= '\u00C0' && c <= '\u024F');
  }

  public static bool IsRotatedPunctuation(char c) {
   return c == '-' || c == '—' || c == '–' || c == '…' || c == '~' ||
    c == '(' || c == ')' || c == '[' || c == ']' ||
    c == '（' || c == '）' || c == '「' || c == '」' || c == '『' || c == '』' ||
    c == '《' || c == '》' || c == '【' || c == '】';
  }

  static bool IsLatinJoiner(char c) {
   return c == ' ' || c == '\'' || c == '\u2019' || c == '-' || c == '.' || c == ',' || c == '!' || c == '?' || c == ':' || c == '/';
  }

  public static List<VerticalTextRun> SegmentRuns(string text) {
   var runs = new List<VerticalTextRun>();
   if (string.IsNullOrEmpty(text)) return runs;

   int i = 0;
   int len = text.Length;
   while (i < len) {
    char c = text[i];
    if (IsLatinOrDigit(c)) {
     int start = i;
     int lastLatinEnd = i + 1;
     i++;
     while (i < len) {
      if (IsLatinOrDigit(text[i])) {
       i++;
       lastLatinEnd = i;
      } else if (IsLatinJoiner(text[i])) {
       int lookahead = i + 1;
       while (lookahead < len && text[lookahead] == ' ') lookahead++;
       if (lookahead < len && IsLatinOrDigit(text[lookahead])) {
        i = lookahead;
       } else if (text[i] == '\'' || text[i] == '\u2019' || text[i] == '!' || text[i] == '?' || text[i] == '.' || text[i] == ',') {
        i++;
        lastLatinEnd = i;
        break;
       } else {
        break;
       }
      } else {
       break;
      }
     }
     runs.Add(new VerticalTextRun(text.Substring(start, lastLatinEnd - start), start, lastLatinEnd - start, true));
     i = lastLatinEnd;
    } else if (IsRotatedPunctuation(c)) {
     runs.Add(new VerticalTextRun(text.Substring(i, 1), i, 1, true));
     i++;
    } else if (char.IsHighSurrogate(c) && i + 1 < len && char.IsLowSurrogate(text[i + 1])) {
     runs.Add(new VerticalTextRun(text.Substring(i, 2), i, 2, false));
     i += 2;
    } else {
     runs.Add(new VerticalTextRun(text.Substring(i, 1), i, 1, false));
     i++;
    }
   }

   return runs;
  }
 }

 public sealed class LyricsTrackPresenter : Grid {
  readonly TranslateTransform shift = new TranslateTransform();
  string text = "";
  string backgroundVocals = "";
  List<LyricWord> words = new List<LyricWord>();
  LyricWordVisualSpan[] wordSpans = new LyricWordVisualSpan[0];
  FontFamily family = new FontFamily("Segoe UI");
  FontWeight weight = FontWeights.Normal;
  LyricsOrientation orientation = LyricsOrientation.Horizontal;
  LyricsHorizontalAnchor horizontalAnchor = LyricsHorizontalAnchor.Center;
  bool animateLongLines = true;
  bool strokeEnabled = true;
  bool motionStrokeEnabled = true;
  bool motionWordDriven;
  bool motionTimedLineDriven;
  bool motionPrimaryTrack;
  LyricsOrientation motionOrientation = LyricsOrientation.Horizontal;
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
  Geometry bgGlyphs;
  double textWidth;
  double bgTextWidth;
  double bgDrawingHeight;
  double bgDrawingOffsetY;
  double desiredContentWidth;
  double drawingHeight;
  double drawingOffsetY;
  double verticalContentHeight;
  double verticalColumnWidth;
  int verticalRunCount;
  double lastMeasureWidth;
  double lastMeasureHeight;
  double playbackSeconds;
  double currentProgressX;
  int activeWordIndex = -1;
  double activeWordProgress;
  double wordShiftX;
  double wordShiftY;
  double lineStartSeconds = double.NaN;
  double lineEndSeconds = double.NaN;
  bool hasTimedLineWindow;
  double timedLineShiftX;
  double timedLineShiftY;
  double currentFloatOffsetY;
  double currentSwellScale = 1.0;

  public LyricsTrackPresenter() {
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
  public string BackgroundVocals {
   get { return backgroundVocals; }
   set {
    string updated = (value ?? "").Trim();
    if (backgroundVocals != updated) {
     backgroundVocals = updated;
     RefreshLayout();
    }
   }
  }
  public IList<LyricWord> Words {
   get { return words.AsReadOnly(); }
   set { SetLyricLine(text, value); }
  }
  public LyricsOrientation Orientation {
   get { return orientation; }
   set { if (orientation != value) { orientation = value; RefreshLayout(); } }
  }
  public LyricsHorizontalAnchor HorizontalAnchor {
   get { return horizontalAnchor; }
   set { if (horizontalAnchor != value) { horizontalAnchor = value; InvalidateVisual(); } }
  }
  public bool IsPrimaryTrack {
   get { return isPrimaryTrack; }
   set {
    if (isPrimaryTrack != value) {
     isPrimaryTrack = value;
     hasTimedLineWindow = ComputeHasTimedLineWindow(lineStartSeconds, lineEndSeconds);
     RefreshLayout();
    }
   }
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
  internal bool HasTimedLineScroll {
   get { return isPrimaryTrack && wordSpans.Length == 0 && hasTimedLineWindow && Presentation != null && Presentation.Mode == LyricsLongLineMode.Marquee; }
  }
  internal bool NeedsHighRefreshRender {
   get { return HasActiveWordTiming || HasTimedLineScroll; }
  }
  internal double CurrentProgressX { get { return currentProgressX; } }
  internal double DesiredContentWidth { get { return desiredContentWidth; } }
  internal double VerticalContentHeight { get { return verticalContentHeight; } }
  internal int VerticalRunCount { get { return verticalRunCount; } }
  internal double CurrentShiftX {
   get {
    if (orientation != LyricsOrientation.Horizontal || Presentation == null || Presentation.Mode != LyricsLongLineMode.Marquee) return 0;
    if (isPrimaryTrack && wordSpans.Length > 0) return wordShiftX;
    if (isPrimaryTrack && hasTimedLineWindow) return timedLineShiftX;
    return shift.X;
   }
  }
  internal double CurrentShiftY {
   get {
    if (orientation != LyricsOrientation.Vertical || Presentation == null || Presentation.Mode != LyricsLongLineMode.Marquee) return 0;
    if (isPrimaryTrack && wordSpans.Length > 0) return wordShiftY;
    if (isPrimaryTrack && hasTimedLineWindow) return timedLineShiftY;
    return shift.Y;
   }
  }
  internal int ComputedWordSpanCount { get { return wordSpans.Length; } }
  internal double CurrentFloatOffsetY { get { return currentFloatOffsetY; } }
  internal double CurrentSwellScale { get { return currentSwellScale; } }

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

  public void SetLineTimeWindow(double startSeconds, double endSeconds) {
   bool nextHasWindow = ComputeHasTimedLineWindow(startSeconds, endSeconds);
   bool startSame = (double.IsNaN(lineStartSeconds) && double.IsNaN(startSeconds)) || lineStartSeconds == startSeconds;
   bool endSame = (double.IsNaN(lineEndSeconds) && double.IsNaN(endSeconds)) || lineEndSeconds == endSeconds;
   if (startSame && endSame && hasTimedLineWindow == nextHasWindow) return;

   lineStartSeconds = startSeconds;
   lineEndSeconds = endSeconds;
   hasTimedLineWindow = nextHasWindow;

   bool nextTimedLineDriven = isPrimaryTrack && wordSpans.Length == 0 && hasTimedLineWindow;
   if (motionTimedLineDriven != nextTimedLineDriven) {
    UpdateMotion();
   }
   UpdatePlaybackState();
   InvalidateVisual();
  }

  public void ClearLineTimeWindow() {
   if (double.IsNaN(lineStartSeconds) && double.IsNaN(lineEndSeconds) && !hasTimedLineWindow && timedLineShiftX == 0 && timedLineShiftY == 0) {
    return;
   }
   lineStartSeconds = double.NaN;
   lineEndSeconds = double.NaN;
   hasTimedLineWindow = false;
   if (motionTimedLineDriven) {
    UpdateMotion();
   }
   UpdatePlaybackState();
   InvalidateVisual();
  }

  bool ComputeHasTimedLineWindow(double startSeconds, double endSeconds) {
   return isPrimaryTrack &&
          !double.IsNaN(startSeconds) && !double.IsInfinity(startSeconds) &&
          !double.IsNaN(endSeconds) && !double.IsInfinity(endSeconds) &&
          endSeconds > startSeconds;
  }

  void RefreshLayout() { InvalidateMeasure(); InvalidateVisual(); }

  protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi) {
   base.OnDpiChanged(oldDpi, newDpi);
   RefreshLayout();
  }

  protected override Size MeasureOverride(Size availableSize) {
   if (orientation == LyricsOrientation.Vertical) {
    return MeasureVerticalMode(availableSize);
   }
   return MeasureHorizontalMode(availableSize);
  }

  bool freezeGeometryForResize;
  double lastMeasuredHorizontalHeight;

  public bool FreezeGeometryForResize {
   get { return freezeGeometryForResize; }
   set {
    if (freezeGeometryForResize == value) return;
    freezeGeometryForResize = value;
    if (!value) RefreshLayout();
   }
  }

  Size MeasureHorizontalMode(Size availableSize) {
   double width = double.IsInfinity(availableSize.Width) ? 1 : Math.Max(1, availableSize.Width);
   lastMeasureWidth = width;
   if (freezeGeometryForResize && glyphs != null && lastMeasuredHorizontalHeight > 0) {
    return new Size(width, lastMeasuredHorizontalHeight);
   }
   verticalContentHeight = 0;
   verticalRunCount = 0;
   var dpi = VisualTreeHelper.GetDpi(this);
   var typeface = new Typeface(family, FontStyles.Normal, weight, FontStretches.Normal);
   Func<string, double, FormattedText> format = (line, size) => LyricsLineLayoutEngine.CreateWpfFormattedText(line, size, typeface, dpi.PixelsPerDip);
   string lineText = SanitizeSingleLine(text);
   var requested = format(lineText.Length == 0 ? " " : lineText, requestedFontSize);
   double naturalLineWidth = lineText.Length == 0 ? 0 : requested.WidthIncludingTrailingWhitespace;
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
    ? KaraokeSweepMath.ComputeWordSwellPeakLift(Presentation.FontSize) + Presentation.FontSize * 0.04
    : 0;
   var vertical = LyricsLineLayoutEngine.MeasureVertical(measured, glyphs, strokeEnabled, shadowEnabled, dpi.DpiScaleY, extraTopPadding);
   drawingHeight = vertical.Height;
   drawingOffsetY = vertical.DrawingOffsetY;

   bgGlyphs = null;
   bgTextWidth = 0;
   bgDrawingHeight = 0;
   bgDrawingOffsetY = 0;
   double bgNaturalWidth = 0;
   if (isPrimaryTrack && !string.IsNullOrWhiteSpace(backgroundVocals)) {
    string bgText = SanitizeSingleLine(backgroundVocals);
    double bgSize = LyricsLayoutMetrics.BackgroundVocalsFontSize(Presentation.FontSize);
    var bgFormatted = format(bgText, bgSize);
    bgNaturalWidth = bgFormatted.WidthIncludingTrailingWhitespace;
    if (bgNaturalWidth > width) {
     string trimmedBg = TrimToWidth(bgText, width, value => format(value, bgSize).WidthIncludingTrailingWhitespace);
     bgFormatted = format(trimmedBg, bgSize);
    }
    bgTextWidth = bgFormatted.WidthIncludingTrailingWhitespace;
    bgGlyphs = bgFormatted.BuildGeometry(new Point());
    var bgVertical = LyricsLineLayoutEngine.MeasureVertical(bgFormatted, bgGlyphs, strokeEnabled, shadowEnabled, dpi.DpiScaleY, 0);
    bgDrawingHeight = bgVertical.Height;
    bgDrawingOffsetY = bgVertical.DrawingOffsetY;
   }

   desiredContentWidth = Math.Max(naturalLineWidth, bgNaturalWidth);
   bool nextWordDriven = isPrimaryTrack && wordSpans.Length > 0;
   bool nextTimedLineDriven = isPrimaryTrack && wordSpans.Length == 0 && hasTimedLineWindow;
   if (previous == null || previous.Text != Presentation.Text || previous.Mode != Presentation.Mode || previous.Overflow != Presentation.Overflow || previous.FontSize != Presentation.FontSize || motionStrokeEnabled != strokeEnabled || motionWordDriven != nextWordDriven || motionTimedLineDriven != nextTimedLineDriven || motionPrimaryTrack != isPrimaryTrack || motionOrientation != orientation) UpdateMotion();
   UpdatePlaybackState();
   double nominalHeight = Math.Ceiling(requested.Height * dpi.DpiScaleY + 2) / dpi.DpiScaleY + extraTopPadding;
   double primaryTotalHeight = Math.Max(drawingHeight, nominalHeight);
   double totalHeight = bgGlyphs != null && !bgGlyphs.IsEmpty()
    ? primaryTotalHeight + LyricsLayoutMetrics.CompactTrackGap + bgDrawingHeight
    : primaryTotalHeight;
   lastMeasuredHorizontalHeight = totalHeight;
   return new Size(width, totalHeight);
  }

  Size MeasureVerticalMode(Size availableSize) {
   double viewportHeight = double.IsInfinity(availableSize.Height) || availableSize.Height <= 0
    ? LyricsDisplaySettings.DefaultVerticalHeight
    : Math.Max(1, availableSize.Height);
   lastMeasureHeight = viewportHeight;
   var dpi = VisualTreeHelper.GetDpi(this);
   var typeface = new Typeface(family, FontStyles.Normal, weight, FontStretches.Normal);
   double fontSize = LyricsLayoutMetrics.ClampTrackFontSize(requestedFontSize);
   verticalColumnWidth = LyricsLayoutMetrics.ComputeVerticalColumnWidth(fontSize, strokeEnabled);
   lastMeasureWidth = verticalColumnWidth;
   desiredContentWidth = verticalColumnWidth;
   bgGlyphs = null;
   bgTextWidth = 0;
   bgDrawingHeight = 0;
   bgDrawingOffsetY = 0;

   string lineText = SanitizeSingleLine(text);
   List<VerticalTextRun> runs = VerticalTextLayoutEngine.SegmentRuns(lineText);
   verticalRunCount = runs.Count;
   var previous = Presentation;

   var measuredRuns = BuildVerticalRunMetrics(runs, fontSize, typeface, dpi.PixelsPerDip, verticalColumnWidth);
   double fullHeight = measuredRuns.TotalHeight;

   bool allowAnimate = animateLongLines && SystemParameters.ClientAreaAnimation;
   LyricsLongLineMode mode = LyricsLongLineMode.Fit;
   double overflow = 0;
   TimeSpan motionDuration = TimeSpan.Zero;
   if (fullHeight > viewportHeight) {
    overflow = Math.Max(0, fullHeight - viewportHeight);
    if (!allowAnimate) {
     mode = LyricsLongLineMode.Ellipsis;
     measuredRuns = BuildTruncatedVerticalRuns(runs, fontSize, typeface, dpi.PixelsPerDip, verticalColumnWidth, viewportHeight);
     fullHeight = measuredRuns.TotalHeight;
    } else {
     mode = LyricsLongLineMode.Marquee;
     double seconds = Math.Max(2.5, Math.Min(12.0, overflow / 35.0 + 2.5));
     motionDuration = TimeSpan.FromSeconds(seconds);
    }
   }

   Presentation = new LyricsLinePresentation(lineText, fontSize, mode, overflow, motionDuration);
   verticalContentHeight = fullHeight;
   textWidth = fullHeight;
   glyphs = measuredRuns.CombinedGeometry;
   drawingHeight = fullHeight;
   drawingOffsetY = 0;

   if (isPrimaryTrack && words != null && words.Count > 0 && mode != LyricsLongLineMode.Ellipsis && lineText.Length > 0) {
    wordSpans = BuildVerticalWordSpans(measuredRuns, fullHeight, words);
   } else {
    wordSpans = new LyricWordVisualSpan[0];
   }

   bool nextWordDriven = isPrimaryTrack && wordSpans.Length > 0;
   bool nextTimedLineDriven = isPrimaryTrack && wordSpans.Length == 0 && hasTimedLineWindow;
   if (previous == null || previous.Text != Presentation.Text || previous.Mode != Presentation.Mode || previous.Overflow != Presentation.Overflow || previous.FontSize != Presentation.FontSize || motionStrokeEnabled != strokeEnabled || motionWordDriven != nextWordDriven || motionTimedLineDriven != nextTimedLineDriven || motionPrimaryTrack != isPrimaryTrack || motionOrientation != orientation) UpdateMotion();
   UpdatePlaybackState();
   return new Size(verticalColumnWidth, viewportHeight);
  }

  sealed class VerticalRunLayoutItem {
   public VerticalTextRun Run;
   public double TopY;
   public double BottomY;
  }

  sealed class VerticalMeasuredResult {
   public Geometry CombinedGeometry;
   public double TotalHeight;
   public List<VerticalRunLayoutItem> Items = new List<VerticalRunLayoutItem>();
  }

  static VerticalMeasuredResult BuildVerticalRunMetrics(List<VerticalTextRun> runs, double fontSize, Typeface typeface, double pixelsPerDip, double columnWidth) {
   var result = new VerticalMeasuredResult();
   var group = new GeometryGroup();
   double cursorY = 4.0;
   double centerX = columnWidth / 2.0;

   for (int i = 0; i < runs.Count; i++) {
    VerticalTextRun run = runs[i];
    if (string.IsNullOrEmpty(run.Text)) continue;
    double runFontSize = run.IsRotated ? Math.Max(11.0, fontSize * 0.90) : fontSize;
    FormattedText ft = LyricsLineLayoutEngine.CreateWpfFormattedText(run.Text, runFontSize, typeface, pixelsPerDip);
    Geometry g = ft.BuildGeometry(new Point(0, 0));
    double topY = cursorY;
    double advance;
    if (run.IsRotated) {
     double runW = Math.Max(runFontSize * 0.4, ft.WidthIncludingTrailingWhitespace);
     double runH = ft.Height;
     if (g != null && !g.IsEmpty()) {
      var tg = new TransformGroup();
      tg.Children.Add(new RotateTransform(90.0));
      tg.Children.Add(new TranslateTransform(centerX + runH * 0.5, topY));
      g.Transform = tg;
      group.Children.Add(g);
     }
     advance = runW + fontSize * 0.14;
    } else {
     double charW = ft.WidthIncludingTrailingWhitespace;
     double charH = Math.Max(fontSize * 1.04, ft.Height * 0.92);
     if (run.Text == " " || run.Text == "\u3000") {
      advance = fontSize * 0.55;
     } else {
      if (g != null && !g.IsEmpty()) {
       double drawX = (columnWidth - charW) / 2.0;
       double drawY = topY + (charH - ft.Height) / 2.0;
       g.Transform = new TranslateTransform(drawX, drawY);
       group.Children.Add(g);
      }
      advance = charH;
     }
    }
    cursorY += advance;
    result.Items.Add(new VerticalRunLayoutItem { Run = run, TopY = topY, BottomY = cursorY });
   }

   if (group.CanFreeze) group.Freeze();
   result.CombinedGeometry = group;
   result.TotalHeight = Math.Max(0, cursorY + 4.0);
   return result;
  }

  static VerticalMeasuredResult BuildTruncatedVerticalRuns(List<VerticalTextRun> runs, double fontSize, Typeface typeface, double pixelsPerDip, double columnWidth, double maxHeight) {
   double ellipsisReserve = Math.Max(fontSize * 1.15, 22.0);
   double budget = Math.Max(fontSize, maxHeight - ellipsisReserve);
   var trimmed = new List<VerticalTextRun>();
   var probe = BuildVerticalRunMetrics(runs, fontSize, typeface, pixelsPerDip, columnWidth);
   for (int i = 0; i < probe.Items.Count; i++) {
    if (probe.Items[i].BottomY <= budget) {
     trimmed.Add(probe.Items[i].Run);
    } else {
     break;
    }
   }
   trimmed.Add(new VerticalTextRun("⋮", 0, 1, false));
   return BuildVerticalRunMetrics(trimmed, fontSize, typeface, pixelsPerDip, columnWidth);
  }

  static LyricWordVisualSpan[] BuildVerticalWordSpans(VerticalMeasuredResult measured, double totalHeight, IList<LyricWord> sourceWords) {
   if (measured == null || measured.Items.Count == 0 || sourceWords == null || sourceWords.Count == 0) {
    return new LyricWordVisualSpan[0];
   }
   int count = sourceWords.Count;
   var spans = new LyricWordVisualSpan[count];
   double cursor = 0;
   for (int i = 0; i < count; i++) {
    LyricWord word = sourceWords[i];
    if (word == null) {
     double prevEnd = i > 0 ? spans[i - 1].EndSeconds : 0;
     spans[i] = new LyricWordVisualSpan(prevEnd, prevEnd, cursor, cursor, 0, 0);
     continue;
    }
    int wStart = word.StartCharIndex;
    int wEnd = word.StartCharIndex + Math.Max(1, word.Length);
    double top = double.MaxValue;
    double bottom = double.MinValue;
    for (int r = 0; r < measured.Items.Count; r++) {
     VerticalRunLayoutItem item = measured.Items[r];
     int rStart = item.Run.StartCharIndex;
     int rEnd = rStart + Math.Max(1, item.Run.Length);
     if (rEnd <= wStart || rStart >= wEnd) continue;
     if (item.Run.Length > 1 && (wStart > rStart || wEnd < rEnd)) {
      int overlapStart = Math.Max(wStart, rStart);
      int overlapEnd = Math.Min(wEnd, rEnd);
      double fracStart = (double)(overlapStart - rStart) / item.Run.Length;
      double fracEnd = (double)(overlapEnd - rStart) / item.Run.Length;
      double spanH = item.BottomY - item.TopY;
      top = Math.Min(top, item.TopY + fracStart * spanH);
      bottom = Math.Max(bottom, item.TopY + fracEnd * spanH);
     } else {
      top = Math.Min(top, item.TopY);
      bottom = Math.Max(bottom, item.BottomY);
     }
    }
    if (top > bottom) {
     top = cursor;
     bottom = cursor;
    }
    top = Math.Max(cursor, Clamp(top, 0, totalHeight));
    bottom = Math.Max(top, Clamp(bottom, top, totalHeight));
    cursor = bottom;
    spans[i] = new LyricWordVisualSpan(word.StartSeconds, word.EndSeconds, top, bottom, word.StartCharIndex, word.Length);
   }
   if (count > 0) {
    spans[count - 1].RightX = Math.Max(spans[count - 1].LeftX, totalHeight);
   }
   return spans;
  }

  protected override Size ArrangeOverride(Size arrangeBounds) {
   Size arranged = base.ArrangeOverride(arrangeBounds);
   if (isPrimaryTrack && Presentation != null && Presentation.Mode == LyricsLongLineMode.Marquee) {
    if (wordSpans.Length > 0) {
     if (orientation == LyricsOrientation.Vertical) {
      wordShiftY = KaraokeSweepMath.ComputeActiveWordShiftX(currentProgressX, arranged.Height, verticalContentHeight, strokeEnabled);
     } else {
      wordShiftX = KaraokeSweepMath.ComputeActiveWordShiftX(currentProgressX, arranged.Width, textWidth, strokeEnabled);
     }
     timedLineShiftX = 0;
     timedLineShiftY = 0;
    } else if (hasTimedLineWindow) {
     if (orientation == LyricsOrientation.Vertical) {
      timedLineShiftY = KaraokeSweepMath.ComputeTimedLineScrollShift(playbackSeconds, lineStartSeconds, lineEndSeconds, arranged.Height, verticalContentHeight, strokeEnabled);
      timedLineShiftX = 0;
     } else {
      timedLineShiftX = KaraokeSweepMath.ComputeTimedLineScrollShift(playbackSeconds, lineStartSeconds, lineEndSeconds, arranged.Width, textWidth, strokeEnabled);
      timedLineShiftY = 0;
     }
    } else {
     timedLineShiftX = 0;
     timedLineShiftY = 0;
    }
   } else {
    timedLineShiftX = 0;
    timedLineShiftY = 0;
   }
   return arranged;
  }

  void UpdateMotion() {
   motionStrokeEnabled = strokeEnabled;
   motionWordDriven = isPrimaryTrack && wordSpans.Length > 0;
   motionTimedLineDriven = isPrimaryTrack && wordSpans.Length == 0 && hasTimedLineWindow;
   motionPrimaryTrack = isPrimaryTrack;
   motionOrientation = orientation;
   shift.BeginAnimation(TranslateTransform.XProperty, null);
   shift.BeginAnimation(TranslateTransform.YProperty, null);
   shift.X = 0;
   shift.Y = 0;
   if (Presentation != null && Presentation.Mode == LyricsLongLineMode.Marquee && isPrimaryTrack && !motionWordDriven && !motionTimedLineDriven) {
    var animation = new DoubleAnimation(0, -(Presentation.Overflow + (strokeEnabled ? 2 : 0)), Presentation.MotionDuration) {
     AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever,
     BeginTime = TimeSpan.FromMilliseconds(450)
    };
    if (orientation == LyricsOrientation.Vertical) {
     shift.BeginAnimation(TranslateTransform.YProperty, animation, HandoffBehavior.SnapshotAndReplace);
    } else {
     shift.BeginAnimation(TranslateTransform.XProperty, animation, HandoffBehavior.SnapshotAndReplace);
    }
   }
  }

  void UpdatePlaybackState() {
   if (!isPrimaryTrack || Presentation == null) {
    currentProgressX = 0;
    activeWordIndex = -1;
    activeWordProgress = 0;
    wordShiftX = 0;
    wordShiftY = 0;
    timedLineShiftX = 0;
    timedLineShiftY = 0;
    currentFloatOffsetY = 0;
    currentSwellScale = 1.0;
    return;
   }
   if (wordSpans.Length == 0) {
    currentProgressX = 0;
    activeWordIndex = -1;
    activeWordProgress = 0;
    wordShiftX = 0;
    wordShiftY = 0;
    currentFloatOffsetY = 0;
    currentSwellScale = 1.0;
    if (hasTimedLineWindow && Presentation.Mode == LyricsLongLineMode.Marquee) {
     if (orientation == LyricsOrientation.Vertical) {
      double viewportH = ActualHeight > 0 ? ActualHeight : lastMeasureHeight;
      timedLineShiftY = KaraokeSweepMath.ComputeTimedLineScrollShift(playbackSeconds, lineStartSeconds, lineEndSeconds, viewportH, verticalContentHeight, strokeEnabled);
      timedLineShiftX = 0;
     } else {
      double viewportW = ActualWidth > 0 ? ActualWidth : lastMeasureWidth;
      timedLineShiftX = KaraokeSweepMath.ComputeTimedLineScrollShift(playbackSeconds, lineStartSeconds, lineEndSeconds, viewportW, textWidth, strokeEnabled);
      timedLineShiftY = 0;
     }
    } else {
     timedLineShiftX = 0;
     timedLineShiftY = 0;
    }
    return;
   }
   timedLineShiftX = 0;
   timedLineShiftY = 0;
   int nextActiveIndex;
   double nextActiveProgress;
   double totalSpan = orientation == LyricsOrientation.Vertical ? verticalContentHeight : textWidth;
   double nextProgress = KaraokeSweepMath.ComputeProgressX(wordSpans, playbackSeconds, totalSpan, out nextActiveIndex, out nextActiveProgress);
   currentProgressX = nextProgress;
   activeWordIndex = nextActiveIndex;
   activeWordProgress = nextActiveProgress;
   if (Presentation.Mode == LyricsLongLineMode.Marquee) {
    if (orientation == LyricsOrientation.Vertical) {
     double viewportH = ActualHeight > 0 ? ActualHeight : lastMeasureHeight;
     wordShiftY = KaraokeSweepMath.ComputeActiveWordShiftX(nextProgress, viewportH, verticalContentHeight, strokeEnabled);
     wordShiftX = 0;
    } else {
     double viewportW = ActualWidth > 0 ? ActualWidth : lastMeasureWidth;
     wordShiftX = KaraokeSweepMath.ComputeActiveWordShiftX(nextProgress, viewportW, textWidth, strokeEnabled);
     wordShiftY = 0;
    }
   } else {
    wordShiftX = 0;
    wordShiftY = 0;
   }
   if (wordFloatEnabled && activeWordIndex >= 0 && orientation == LyricsOrientation.Horizontal) {
    currentFloatOffsetY = KaraokeSweepMath.ComputeWordSwellOffsetY(Presentation.FontSize, activeWordProgress);
    currentSwellScale = KaraokeSweepMath.ComputeWordSwellScale(activeWordProgress);
   } else {
    currentFloatOffsetY = 0;
    currentSwellScale = 1.0;
   }
  }

  double ResolveHorizontalX(double contentWidth) {
   if (horizontalAnchor == LyricsHorizontalAnchor.Left) return 0;
   if (horizontalAnchor == LyricsHorizontalAnchor.Right) return Math.Max(0, ActualWidth - contentWidth);
   return Math.Max(0, (ActualWidth - contentWidth) / 2.0);
  }

  protected override void OnRender(DrawingContext drawingContext) {
   base.OnRender(drawingContext);
   if (Presentation == null || glyphs == null || glyphs.IsEmpty()) return;
   if (orientation == LyricsOrientation.Vertical) {
    RenderVerticalMode(drawingContext);
    return;
   }
   RenderHorizontalMode(drawingContext);
  }

  void RenderHorizontalMode(DrawingContext drawingContext) {
   double primarySlotHeight = bgGlyphs != null && !bgGlyphs.IsEmpty()
    ? Math.Max(drawingHeight, ActualHeight - bgDrawingHeight - LyricsLayoutMetrics.CompactTrackGap)
    : ActualHeight;
   double y = (primarySlotHeight - drawingHeight) / 2.0 + drawingOffsetY;
   var dpi = VisualTreeHelper.GetDpi(this);
   double dpiScaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;
   if (alignInkToTop) {
    double glyphTop = glyphs.Bounds.Top;
    double inkTop = glyphTop - (strokeEnabled ? LyricsLineLayoutEngine.StrokeThickness / 2 : 0);
    if (shadowEnabled) inkTop = Math.Min(inkTop, glyphTop + LyricsLineLayoutEngine.ShadowOffsetY);
    y = 1.0 / dpiScaleY - inkTop;
   }

   Pen outline = strokeEnabled ? new Pen(strokeBrush, LyricsLineLayoutEngine.StrokeThickness) { LineJoin = PenLineJoin.Round } : null;
   Brush shadowBrush = shadowEnabled ? new SolidColorBrush(Color.FromArgb(205, 0, 0, 0)) : null;

   if (!isPrimaryTrack) {
    double staticX = Presentation.Mode == LyricsLongLineMode.Marquee ? shift.X : ResolveHorizontalX(textWidth);
    RenderStaticLine(drawingContext, staticX, y, foregroundBrush, outline, shadowBrush, false);
    return;
   }

   var playedBrush = new LinearGradientBrush(highlightStartColor, highlightEndColor, new Point(0, 0), new Point(Math.Max(1, textWidth), 0)) {
    MappingMode = BrushMappingMode.Absolute
   };

   if (wordSpans.Length == 0) {
    double lineX = Presentation.Mode == LyricsLongLineMode.Marquee
     ? (hasTimedLineWindow ? timedLineShiftX : shift.X)
     : ResolveHorizontalX(textWidth);
    RenderStaticLine(drawingContext, lineX, y, playedBrush, outline, shadowBrush, wordGlowEnabled);
   } else {
    double x = Presentation.Mode == LyricsLongLineMode.Marquee
     ? KaraokeSweepMath.ComputeActiveWordShiftX(currentProgressX, ActualWidth, textWidth, strokeEnabled)
     : ResolveHorizontalX(textWidth);

    LinearGradientBrush opacityMask = BuildHorizontalOpacityMask();
    bool swellActive = wordFloatEnabled && activeWordIndex >= 0 && activeWordIndex < wordSpans.Length &&
     (Math.Abs(currentFloatOffsetY) > 0.02 || Math.Abs(currentSwellScale - 1.0) > 0.001);
    if (!swellActive) {
     RenderWordSweepSlice(drawingContext, x, y, playedBrush, outline, shadowBrush, opacityMask);
    } else {
     LyricWordVisualSpan activeSpan = wordSpans[activeWordIndex];
     double leftBoundary = Math.Max(0, Math.Min(ActualWidth, x + activeSpan.LeftX));
     double rightBoundary = Math.Max(leftBoundary, Math.Min(ActualWidth, x + activeSpan.RightX));
     double snappedOffsetY = Math.Round(currentFloatOffsetY * dpiScaleY) / dpiScaleY;
     double wordCenterX = (activeSpan.LeftX + activeSpan.RightX) / 2.0;
     Rect gb = glyphs.Bounds;
     double wordCenterY = gb.IsEmpty ? Presentation.FontSize * 0.5 : (gb.Top + gb.Bottom) / 2.0;

     if (leftBoundary > 0.01) {
      drawingContext.PushClip(new RectangleGeometry(new Rect(0, 0, leftBoundary, primarySlotHeight)));
      RenderWordSweepSlice(drawingContext, x, y, playedBrush, outline, shadowBrush, opacityMask);
      drawingContext.Pop();
     }
     if (rightBoundary > leftBoundary + 0.01) {
      drawingContext.PushClip(new RectangleGeometry(new Rect(leftBoundary, 0, rightBoundary - leftBoundary, primarySlotHeight)));
      drawingContext.PushTransform(new TranslateTransform(x, y + snappedOffsetY));
      drawingContext.PushTransform(new ScaleTransform(currentSwellScale, currentSwellScale, wordCenterX, wordCenterY));
      RenderWordSweepGeometryLocal(drawingContext, playedBrush, outline, shadowBrush, opacityMask);
      drawingContext.Pop();
      drawingContext.Pop();
      drawingContext.Pop();
     }
     if (ActualWidth > rightBoundary + 0.01) {
      drawingContext.PushClip(new RectangleGeometry(new Rect(rightBoundary, 0, ActualWidth - rightBoundary, primarySlotHeight)));
      RenderWordSweepSlice(drawingContext, x, y, playedBrush, outline, shadowBrush, opacityMask);
      drawingContext.Pop();
     }
    }
   }

   if (bgGlyphs != null && !bgGlyphs.IsEmpty()) {
    double bgX = ResolveHorizontalX(bgTextWidth);
    double bgY = primarySlotHeight + LyricsLayoutMetrics.CompactTrackGap + bgDrawingOffsetY;
    Color fgColor = foregroundBrush is SolidColorBrush ? ((SolidColorBrush)foregroundBrush).Color : Color.FromRgb(244, 248, 255);
    var bgBrush = new SolidColorBrush(Color.FromArgb(158, fgColor.R, fgColor.G, fgColor.B));
    Pen bgOutline = strokeEnabled ? new Pen(strokeBrush, Math.Max(0.8, LyricsLineLayoutEngine.StrokeThickness * 0.72)) { LineJoin = PenLineJoin.Round } : null;
    Brush bgShadow = shadowEnabled ? new SolidColorBrush(Color.FromArgb(135, 0, 0, 0)) : null;
    drawingContext.PushTransform(new TranslateTransform(bgX, bgY));
    if (bgShadow != null) {
     drawingContext.PushTransform(new TranslateTransform(0, LyricsLineLayoutEngine.ShadowOffsetY));
     drawingContext.DrawGeometry(bgShadow, null, bgGlyphs);
     drawingContext.Pop();
    }
    drawingContext.DrawGeometry(bgBrush, bgOutline, bgGlyphs);
    drawingContext.Pop();
   }
  }

  void RenderVerticalMode(DrawingContext drawingContext) {
   double y;
   if (Presentation.Mode == LyricsLongLineMode.Marquee) {
    if (isPrimaryTrack && wordSpans.Length > 0) {
     y = KaraokeSweepMath.ComputeActiveWordShiftX(currentProgressX, ActualHeight, verticalContentHeight, strokeEnabled);
    } else if (isPrimaryTrack && hasTimedLineWindow) {
     y = timedLineShiftY;
    } else {
     y = shift.Y;
    }
   } else if (Presentation.Mode == LyricsLongLineMode.Ellipsis) {
    y = 0;
   } else {
    y = Math.Max(0, (ActualHeight - verticalContentHeight) / 2.0);
   }

   Pen outline = strokeEnabled ? new Pen(strokeBrush, LyricsLineLayoutEngine.StrokeThickness) { LineJoin = PenLineJoin.Round } : null;
   Brush shadowBrush = shadowEnabled ? new SolidColorBrush(Color.FromArgb(205, 0, 0, 0)) : null;

   if (!isPrimaryTrack) {
    RenderStaticLine(drawingContext, 0, y, foregroundBrush, outline, shadowBrush, false);
    return;
   }

   var playedBrush = new LinearGradientBrush(highlightStartColor, highlightEndColor, new Point(0, 0), new Point(0, Math.Max(1, verticalContentHeight))) {
    MappingMode = BrushMappingMode.Absolute
   };

   if (wordSpans.Length == 0) {
    RenderStaticLine(drawingContext, 0, y, playedBrush, outline, shadowBrush, wordGlowEnabled);
    return;
   }

   LinearGradientBrush opacityMask = BuildVerticalOpacityMask();
   RenderWordSweepSlice(drawingContext, 0, y, playedBrush, outline, shadowBrush, opacityMask);
  }

  LinearGradientBrush BuildHorizontalOpacityMask() {
   if (currentProgressX <= 0.01) return null;
   double feather = KaraokeSweepMath.ComputeFeatherWidth(Presentation.FontSize);
   double maskStart = currentProgressX;
   double maskEnd = currentProgressX + feather;
   double brushSpan = Math.Max(1.0, Math.Max(textWidth, maskEnd));
   double stop1 = Math.Min(1.0, maskStart / brushSpan);
   double stop2 = Math.Min(1.0, maskEnd / brushSpan);
   var stops = new GradientStopCollection();
   stops.Add(new GradientStop(Color.FromArgb(255, 255, 255, 255), 0.0));
   stops.Add(new GradientStop(Color.FromArgb(255, 255, 255, 255), stop1));
   stops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), stop2));
   if (stop2 < 1.0) stops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 1.0));
   return new LinearGradientBrush(stops, new Point(0, 0), new Point(brushSpan, 0)) {
    MappingMode = BrushMappingMode.Absolute
   };
  }

  LinearGradientBrush BuildVerticalOpacityMask() {
   if (currentProgressX <= 0.01) return null;
   double feather = KaraokeSweepMath.ComputeFeatherWidth(Presentation.FontSize);
   double maskStart = currentProgressX;
   double maskEnd = currentProgressX + feather;
   double brushSpan = Math.Max(1.0, Math.Max(verticalContentHeight, maskEnd));
   double stop1 = Math.Min(1.0, maskStart / brushSpan);
   double stop2 = Math.Min(1.0, maskEnd / brushSpan);
   var stops = new GradientStopCollection();
   stops.Add(new GradientStop(Color.FromArgb(255, 255, 255, 255), 0.0));
   stops.Add(new GradientStop(Color.FromArgb(255, 255, 255, 255), stop1));
   stops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), stop2));
   if (stop2 < 1.0) stops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 1.0));
   return new LinearGradientBrush(stops, new Point(0, 0), new Point(0, brushSpan)) {
    MappingMode = BrushMappingMode.Absolute
   };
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
   RenderWordSweepGeometryLocal(drawingContext, playedBrush, outline, shadowBrush, opacityMask);
   drawingContext.Pop();
  }

  void RenderWordSweepGeometryLocal(DrawingContext drawingContext, Brush playedBrush, Pen outline, Brush shadowBrush, LinearGradientBrush opacityMask) {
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
  }

  void DrawGlowGeometry(DrawingContext drawingContext, Geometry geometry) {
   Color glowStart = Color.FromArgb(85, highlightStartColor.R, highlightStartColor.G, highlightStartColor.B);
   Color glowEnd = Color.FromArgb(85, highlightEndColor.R, highlightEndColor.G, highlightEndColor.B);
   Point endPoint = orientation == LyricsOrientation.Vertical
    ? new Point(0, Math.Max(1, verticalContentHeight))
    : new Point(Math.Max(1, textWidth), 0);
   var glowBrush = new LinearGradientBrush(glowStart, glowEnd, new Point(0, 0), endPoint) {
    MappingMode = BrushMappingMode.Absolute
   };
   double thickness = Math.Max(3.5, Presentation.FontSize * 0.18);
   Pen glowPen = new Pen(glowBrush, thickness) { LineJoin = PenLineJoin.Round };
   drawingContext.DrawGeometry(null, glowPen, geometry);
  }

  static string SanitizeSingleLine(string raw) {
   return (raw ?? "").Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ').Replace('\u2028', ' ').Replace('\u2029', ' ');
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
    if (source[i] != null) copy.Add(source[i].Clone());
   }
   return copy;
  }

  static bool WordsEqual(IList<LyricWord> a, IList<LyricWord> b) {
   int aCount = a == null ? 0 : a.Count;
   int bCount = b == null ? 0 : b.Count;
   if (aCount != bCount) return false;
   for (int i = 0; i < aCount; i++) {
    LyricWord wa = a[i];
    LyricWord wb = b[i];
    if (wa == null && wb == null) continue;
    if (wa == null || wb == null) return false;
    if (Math.Abs(wa.StartSeconds - wb.StartSeconds) > 0.0001 ||
     Math.Abs(wa.EndSeconds - wb.EndSeconds) > 0.0001 ||
     wa.StartCharIndex != wb.StartCharIndex ||
     wa.Length != wb.Length ||
     !string.Equals(wa.Text, wb.Text, StringComparison.Ordinal)) {
     return false;
    }
   }
   return true;
  }

  static string TrimToWidth(string value, double maxWidth, Func<string, double> measure) {
   const string ellipsis = "…";
   if (string.IsNullOrEmpty(value)) return "";
   if (measure(ellipsis) > maxWidth) return "";
   int low = 0, high = value.Length;
   while (low < high) {
    int middle = (low + high + 1) / 2;
    if (measure(value.Substring(0, middle).TrimEnd() + ellipsis) <= maxWidth) low = middle;
    else high = middle - 1;
   }
   return value.Substring(0, low).TrimEnd() + ellipsis;
  }

  static double Clamp(double value, double minimum, double maximum) {
   if (maximum < minimum) return minimum;
   return Math.Max(minimum, Math.Min(maximum, value));
  }
 }
}
