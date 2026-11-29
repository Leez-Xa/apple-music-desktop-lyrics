using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace AMLyrics {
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
  public static double ComputeFeatherWidth(double fontSize) {
   return Clamp(fontSize * 0.22, 4.5, 14.0);
  }

  public static double ComputeWordFloatPeak(double fontSize) {
   return Clamp(fontSize * 0.09, 1.8, 4.2);
  }

  public static double ComputeWordFloatOffsetY(double fontSize, double wordProgress) {
   return -ComputeWordFloatPeak(fontSize) * Math.Sin(Clamp(wordProgress, 0, 1) * Math.PI);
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
  public const double MinimumHeight = 64;
  public const double MaximumHeight = 260;
  public const double MaximumThreeTrackHeight = 340;
  public const double DefaultFontSize = 30;
  public const double MinimumFontSize = 20;
  public const double MaximumFontSize = 60;
  public const double MinimumSecondaryFontSize = 14;
  public const double HorizontalPadding = 22;
  public const double TrackGap = 4;
  public const double CompactTrackGap = 2;
  public const double NextLineScale = 0.68;
  public const double SecondaryThreeTrackScale = 0.60;

  public static double ClampWidth(double width) { return Clamp(width, MinimumWidth, MaximumWidth); }
  public static double ClampFontSize(double size) { return Clamp(size, MinimumFontSize, MaximumFontSize); }
  public static double ClampTrackFontSize(double size) { return Clamp(size, MinimumSecondaryFontSize, MaximumFontSize); }
  public static double NextLineFontSize(double currentSize) { return Math.Max(MinimumSecondaryFontSize, ClampFontSize(currentSize) * NextLineScale); }
  public static double SecondaryThreeTrackFontSize(double currentSize) {
   double clamped = ClampFontSize(currentSize);
   double scaled = Math.Max(MinimumSecondaryFontSize, clamped * SecondaryThreeTrackScale);
   return clamped > MinimumSecondaryFontSize ? Math.Min(clamped - 1, scaled) : MinimumSecondaryFontSize;
  }
  public static double ComputeVerticalResizeFontSize(double startFontSize, double startHeight, double deltaY, bool topEdge) {
   double safeStartSize = ClampFontSize(startFontSize);
   if (startHeight <= 0) return safeStartSize;
   double targetHeight = topEdge ? startHeight - deltaY : startHeight + deltaY;
   return ClampFontSize(Math.Round(safeStartSize * (targetHeight / startHeight), 1));
  }

  static double Clamp(double value, double minimum, double maximum) {
   return Math.Max(minimum, Math.Min(maximum, value));
  }
 }
}
