using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Windows;

namespace AMLyrics {
 public enum LyricsLongLineMode { Fit, Marquee, Ellipsis }
 public enum LyricsLineCountMode { Double, Single }
 public enum LyricsOrientation { Horizontal, Vertical }

 public sealed class LyricsColorPreset {
  public string Name { get; private set; }
  public string Category { get; private set; }
  public string HighlightStartHex { get; private set; }
  public string HighlightEndHex { get; private set; }
  public string ForegroundHex { get; private set; }
  public string StrokeHex { get; private set; }

  public LyricsColorPreset(string name, string category, string highlightStartHex, string highlightEndHex, string foregroundHex, string strokeHex) {
   Name = name ?? "";
   Category = category ?? "";
   HighlightStartHex = highlightStartHex ?? "";
   HighlightEndHex = highlightEndHex ?? "";
   ForegroundHex = foregroundHex ?? "";
   StrokeHex = strokeHex ?? "";
  }
 }

 public static class LyricsColorPresets {
  public const string DefaultPresetName = "霓虹流光";
  public const string CustomPresetName = "自定义";

  static readonly LyricsColorPreset[] presets = new[] {
   new LyricsColorPreset("霓虹流光", "霓虹混合", "#FF2A85", "#00F0FF", "#F4F8FF", "#140B24"),
   new LyricsColorPreset("霓虹晚霞", "霓虹混合", "#FF4D6D", "#FFB703", "#FFF5F7", "#1C0E18"),
   new LyricsColorPreset("马卡龙甜心", "马卡龙混合", "#FF8FAB", "#72EFDD", "#FFFDF9", "#281C2D"),
   new LyricsColorPreset("马卡龙星云", "马卡龙混合", "#C77DFF", "#80FFDB", "#F8F7FF", "#191825"),
   new LyricsColorPreset("极光青绿", "经典流媒体", "#2ECC71", "#5CE1E6", "#FFF7FA", "#0E1714"),
   new LyricsColorPreset("流金珊瑚", "经典流媒体", "#FF4E50", "#F9D423", "#FFF7FA", "#170F0F"),
   new LyricsColorPreset("经典纯白", "极简纯色", "#FFF7FA", "#FFF7FA", "#B8BAC4", "#0F0F12")
  };

  static readonly ReadOnlyCollection<LyricsColorPreset> allReadOnly = Array.AsReadOnly(presets);
  static readonly ReadOnlyCollection<string> presetNamesReadOnly = BuildPresetNames();

  static ReadOnlyCollection<string> BuildPresetNames() {
   string[] names = new string[presets.Length + 1];
   for (int i = 0; i < presets.Length; i++) names[i] = presets[i].Name;
   names[presets.Length] = CustomPresetName;
   return Array.AsReadOnly(names);
  }

  public static IList<LyricsColorPreset> All { get { return allReadOnly; } }
  public static IList<string> PresetNames { get { return presetNamesReadOnly; } }

  public static LyricsColorPreset FindByName(string name) {
   if (string.IsNullOrWhiteSpace(name)) return null;
   string trimmed = name.Trim();
   for (int i = 0; i < presets.Length; i++) {
    if (string.Equals(presets[i].Name, trimmed, StringComparison.OrdinalIgnoreCase)) return presets[i];
   }
   return null;
  }

  public static string MatchPresetName(string hlStart, string hlEnd, string fg, string stroke) {
   string s = NormalizeHex(hlStart);
   string e = NormalizeHex(hlEnd);
   string f = NormalizeHex(fg);
   string k = NormalizeHex(stroke);
   for (int i = 0; i < presets.Length; i++) {
    LyricsColorPreset preset = presets[i];
    if (string.Equals(preset.HighlightStartHex, s, StringComparison.OrdinalIgnoreCase) &&
     string.Equals(preset.HighlightEndHex, e, StringComparison.OrdinalIgnoreCase) &&
     string.Equals(preset.ForegroundHex, f, StringComparison.OrdinalIgnoreCase) &&
     string.Equals(preset.StrokeHex, k, StringComparison.OrdinalIgnoreCase)) {
     return preset.Name;
    }
   }
   return CustomPresetName;
  }

  static string NormalizeHex(string value) {
   return value == null ? "" : value.Trim();
  }
 }

 public sealed class LyricsDisplaySettings {
  public const double MinimumFontSize = LyricsLayoutMetrics.MinimumFontSize;
  public const double MaximumFontSize = LyricsLayoutMetrics.MaximumFontSize;
  public const double MinimumVerticalHeight = 260;
  public const double MaximumVerticalHeight = 960;
  public const double DefaultVerticalHeight = 460;
  public double FontSize = 30;
  public string ColorPresetName = LyricsColorPresets.DefaultPresetName;
  public string HighlightStartHex = "#FF2A85";
  public string HighlightEndHex = "#00F0FF";
  public string ForegroundHex = "#F4F8FF";
  public string FontFamilyName = "Segoe UI";
  public string FontWeightName = "常规";
  public string StrokeHex = "#140B24";
  public double BackgroundOpacity;
  public bool StrokeEnabled = true;
  public bool ShadowEnabled = true;
  public bool AnimateLongLines = true;
  public bool WordFloatEnabled = false;
  public bool WordGlowEnabled = false;
  public int AnimationFps = 120;
  public bool ShowTranslation;
  public bool ShowRomanization;
  public LyricsLineCountMode LineCountMode = LyricsLineCountMode.Double;
  public LyricsOrientation Orientation = LyricsOrientation.Horizontal;
  public bool AdaptiveWidthEnabled = true;
  public bool AutoFadeOnPauseEnabled = true;
  public bool DuetAlignmentEnabled = true;
  public bool BackgroundVocalsEnabled = true;
  public double VerticalHeight = DefaultVerticalHeight;
  public int[] CustomColors = new int[0];

  public static int[] NormalizeCustomColors(int[] colors) {
   if (colors == null || colors.Length == 0) return new int[0];
   int[] normalized = new int[16];
   bool hasNonWhite = false;
   for (int i = 0; i < 16; i++) {
    int c = i < colors.Length ? (colors[i] & 0x00FFFFFF) : 0x00FFFFFF;
    normalized[i] = c;
    if (c != 0x00FFFFFF) hasNonWhite = true;
   }
   return hasNonWhite ? normalized : new int[0];
  }

  public static bool CustomColorsEqual(int[] a, int[] b) {
   int[] na = NormalizeCustomColors(a);
   int[] nb = NormalizeCustomColors(b);
   if (na.Length != nb.Length) return false;
   for (int i = 0; i < na.Length; i++) {
    if (na[i] != nb[i]) return false;
   }
   return true;
  }

  public LyricsDisplaySettings Clone() {
   return new LyricsDisplaySettings {
    FontSize = FontSize,
    ColorPresetName = ColorPresetName,
    HighlightStartHex = HighlightStartHex,
    HighlightEndHex = HighlightEndHex,
    ForegroundHex = ForegroundHex,
    FontFamilyName = FontFamilyName,
    FontWeightName = FontWeightName,
    StrokeHex = StrokeHex,
    BackgroundOpacity = BackgroundOpacity,
    StrokeEnabled = StrokeEnabled,
    ShadowEnabled = ShadowEnabled,
    AnimateLongLines = AnimateLongLines,
    WordFloatEnabled = WordFloatEnabled,
    WordGlowEnabled = WordGlowEnabled,
    AnimationFps = AnimationFps,
    ShowTranslation = ShowTranslation,
    ShowRomanization = ShowRomanization,
    LineCountMode = LineCountMode,
    Orientation = Orientation,
    AdaptiveWidthEnabled = AdaptiveWidthEnabled,
    AutoFadeOnPauseEnabled = AutoFadeOnPauseEnabled,
    DuetAlignmentEnabled = DuetAlignmentEnabled,
    BackgroundVocalsEnabled = BackgroundVocalsEnabled,
    VerticalHeight = VerticalHeight,
    CustomColors = NormalizeCustomColors(CustomColors)
   };
  }

  public void Normalize() {
   FontSize = Clamp(FontSize, MinimumFontSize, MaximumFontSize);
   BackgroundOpacity = Clamp(BackgroundOpacity, 0, 1);
   VerticalHeight = double.IsNaN(VerticalHeight) || double.IsInfinity(VerticalHeight)
    ? DefaultVerticalHeight
    : Clamp(VerticalHeight, MinimumVerticalHeight, MaximumVerticalHeight);
   if (LineCountMode != LyricsLineCountMode.Single && LineCountMode != LyricsLineCountMode.Double) {
    LineCountMode = LyricsLineCountMode.Double;
   }
   if (Orientation != LyricsOrientation.Horizontal && Orientation != LyricsOrientation.Vertical) {
    Orientation = LyricsOrientation.Horizontal;
   }
   if (string.IsNullOrWhiteSpace(HighlightStartHex)) HighlightStartHex = "#FF2A85";
   if (string.IsNullOrWhiteSpace(HighlightEndHex)) HighlightEndHex = "#00F0FF";
   if (string.IsNullOrWhiteSpace(ForegroundHex)) ForegroundHex = "#F4F8FF";
   if (string.IsNullOrWhiteSpace(FontFamilyName)) FontFamilyName = "Segoe UI";
   FontWeightName = NormalizeFontWeightName(FontWeightName);
   if (string.IsNullOrWhiteSpace(StrokeHex)) StrokeHex = "#140B24";
   AnimationFps = (AnimationFps > 0 && AnimationFps <= 60) ? 60 : 120;
   CustomColors = NormalizeCustomColors(CustomColors);

   string matched = LyricsColorPresets.MatchPresetName(HighlightStartHex, HighlightEndHex, ForegroundHex, StrokeHex);
   if (string.IsNullOrWhiteSpace(ColorPresetName)) {
    ColorPresetName = matched;
   } else {
    LyricsColorPreset preset = LyricsColorPresets.FindByName(ColorPresetName);
    if (preset == null || !string.Equals(preset.Name, matched, StringComparison.OrdinalIgnoreCase)) {
     ColorPresetName = matched;
    } else {
     ColorPresetName = preset.Name;
    }
   }
  }

  static string NormalizeFontWeightName(string value) {
   string trimmed = string.IsNullOrWhiteSpace(value) ? "" : value.Trim();
   if (trimmed == "细体") return "细体";
   if (trimmed == "粗体" || trimmed == "半粗") return "粗体";
   return "常规";
  }

  static double Clamp(double value, double minimum, double maximum) {
   return Math.Max(minimum, Math.Min(maximum, value));
  }
 }

 public sealed class LyricsWindowPreferences {
  public const double MinimumWidth = LyricsLayoutMetrics.MinimumWidth;
  public const double MaximumWidth = LyricsLayoutMetrics.MaximumWidth;
  public const double DefaultWidth = LyricsLayoutMetrics.DefaultWidth;
  public bool Enabled;
  public bool Locked;
  public double Width = DefaultWidth;
  public double Left = double.NaN;
  public double Top = double.NaN;
  public double SettingsWindowLeft = double.NaN;
  public double SettingsWindowTop = double.NaN;
  public string ScreenDeviceName = "";
  public LyricsDisplaySettings Display = new LyricsDisplaySettings();
  public Dictionary<string,double> TimingOffsets = new Dictionary<string,double>();
  public Dictionary<string,double> AutoTimingOffsets = new Dictionary<string,double>();
  public Dictionary<string,int> PreferredLrclibIds = new Dictionary<string,int>();
  public Dictionary<string,string> PreferredSources = new Dictionary<string,string>();

  public LyricsWindowPreferences Clone() {
   return new LyricsWindowPreferences {
    Enabled = Enabled, Locked = Locked, Width = Width, Left = Left, Top = Top,
    SettingsWindowLeft = SettingsWindowLeft, SettingsWindowTop = SettingsWindowTop,
    ScreenDeviceName = ScreenDeviceName ?? "",
    Display = Display == null ? new LyricsDisplaySettings() : Display.Clone(),
    TimingOffsets = TimingOffsets == null ? new Dictionary<string,double>() : new Dictionary<string,double>(TimingOffsets),
    AutoTimingOffsets = AutoTimingOffsets == null ? new Dictionary<string,double>() : new Dictionary<string,double>(AutoTimingOffsets),
    PreferredLrclibIds = NormalizePreferredLrclibIds(PreferredLrclibIds),
    PreferredSources = NormalizePreferredSources(PreferredSources)
   };
  }

  public void Normalize() {
   Width = Math.Max(MinimumWidth, Math.Min(MaximumWidth, Width));
   if (Display == null) Display = new LyricsDisplaySettings();
   Display.Normalize();
   TimingOffsets = LyricTiming.NormalizeOffsets(TimingOffsets);
   AutoTimingOffsets = LyricTiming.NormalizeOffsets(AutoTimingOffsets);
   PreferredLrclibIds = NormalizePreferredLrclibIds(PreferredLrclibIds);
   PreferredSources = NormalizePreferredSources(PreferredSources);
  }

  public static Dictionary<string,int> NormalizePreferredLrclibIds(IDictionary<string,int> values) {
   var normalized = new Dictionary<string,int>();
   if (values == null) return normalized;
   foreach (var entry in values) {
    if (!string.IsNullOrWhiteSpace(entry.Key) && entry.Value > 0) {
     normalized[entry.Key] = entry.Value;
    }
   }
   return normalized;
  }

  public static Dictionary<string,string> NormalizePreferredSources(IDictionary<string,string> values) {
   var normalized = new Dictionary<string,string>();
   if (values == null) return normalized;
   foreach (var entry in values) {
    if (!string.IsNullOrWhiteSpace(entry.Key) && !string.IsNullOrWhiteSpace(entry.Value)) {
     normalized[entry.Key] = entry.Value.Trim();
    }
   }
   return normalized;
  }
 }

 public static class LyricsWindowGeometry {
  public static Rect KeepVisible(Rect desired, Rect workArea, double margin) {
   double width = Math.Min(desired.Width, workArea.Width);
   double height = Math.Min(desired.Height, workArea.Height);
   double left = Clamp(desired.Left, workArea.Left + margin, workArea.Right - width - margin);
   double top = Clamp(desired.Top, workArea.Top + margin, workArea.Bottom - height - margin);
   return new Rect(left, top, width, height);
  }

  static double Clamp(double value, double minimum, double maximum) {
   if (maximum < minimum) return minimum;
   return Math.Max(minimum, Math.Min(maximum, value));
  }
 }
}
