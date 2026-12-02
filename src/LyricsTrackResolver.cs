using System;
using System.Collections.Generic;
using System.Linq;

namespace AMLyrics {
 public sealed class ResolvedLyricTracks {
  public string Primary = "";
  public string Secondary = "";
  public string Tertiary = "";
  public bool ShowSecondary = true;
  public bool ShowTertiary;
  public bool HasTranslation;
  public bool HasRomanization;
  public string BackgroundVocals = "";
  public string AgentId = "";
  public bool IsSecondaryAgent;
  public bool HasDuetAgents;
 }

 public static class LyricsTrackResolver {
  public static void ExtractParts(LyricLine line, out string primary, out string romanization, out string translation) {
   if (line == null) {
    primary = "";
    romanization = "";
    translation = "";
    return;
   }

   romanization = (line.Romanization ?? "").Trim();
   translation = (line.Translation ?? "").Trim();
   string rawText = line.Text ?? "";

   if (rawText.IndexOf('\n') >= 0) {
    List<string> parts = rawText
     .Split('\n')
     .Select(p => p.Trim())
     .Where(p => !string.IsNullOrEmpty(p))
     .ToList();

    if (parts.Count == 0) {
     primary = "";
    } else {
     primary = parts[0];
     if (translation.Length == 0 && romanization.Length == 0) {
      if (parts.Count == 2) {
       translation = parts[1];
      } else if (parts.Count >= 3) {
       romanization = parts[1];
       translation = parts[2];
      }
     }
    }
   } else {
    primary = rawText.Trim();
   }
  }

  public static ResolvedLyricTracks Resolve(LyricDocument doc, int index, bool showTranslation, bool showRomanization) {
   return Resolve(doc, index, showTranslation, showRomanization, LyricsLineCountMode.Double, true);
  }

  public static string FormatTrackDisplay(string title, string artist) {
   string cleanTitle = (title ?? "").Trim();
   string cleanArtist = (artist ?? "").Trim();
   if (cleanTitle.Length > 0 && cleanArtist.Length > 0) return cleanTitle + " - " + cleanArtist;
   return cleanTitle.Length > 0 ? cleanTitle : cleanArtist;
  }

  public static ResolvedLyricTracks Resolve(
   LyricDocument doc,
   int index,
   bool showTranslation,
   bool showRomanization,
   LyricsLineCountMode lineCountMode,
   bool backgroundVocalsEnabled = true,
   string preludeText = null) {
   return ResolveLines(
    doc == null ? null : doc.Lines,
    index,
    showTranslation,
    showRomanization,
    lineCountMode,
    backgroundVocalsEnabled,
    doc != null && doc.HasDuetAgents,
    preludeText);
  }

  public static ResolvedLyricTracks ResolveLines(IList<LyricLine> lines, int index, bool showTranslation, bool showRomanization) {
   return ResolveLines(lines, index, showTranslation, showRomanization, LyricsLineCountMode.Double, true, false, null);
  }

  public static ResolvedLyricTracks ResolveLines(
   IList<LyricLine> lines,
   int index,
   bool showTranslation,
   bool showRomanization,
   LyricsLineCountMode lineCountMode,
   bool backgroundVocalsEnabled = true,
   bool hasDuetAgents = false,
   string preludeText = null) {
   var result = new ResolvedLyricTracks();
   bool singleMode = lineCountMode == LyricsLineCountMode.Single;
   result.ShowSecondary = !singleMode;
   if (lines == null || lines.Count == 0) {
    result.HasDuetAgents = hasDuetAgents;
    return result;
   }

   bool hasTranslation = false;
   bool hasRomanization = false;
   bool detectedDuet = hasDuetAgents;
   string firstAgentId = null;
   for (int i = 0; i < lines.Count; i++) {
    LyricLine item = lines[i];
    if (item == null) continue;
    string p, r, t;
    ExtractParts(item, out p, out r, out t);
    if (t.Length > 0) hasTranslation = true;
    if (r.Length > 0) hasRomanization = true;
    if (!detectedDuet) {
     if (item.IsSecondaryAgent) {
      detectedDuet = true;
     } else if (!string.IsNullOrWhiteSpace(item.AgentId)) {
      string id = item.AgentId.Trim();
      if (firstAgentId == null) firstAgentId = id;
      else if (!string.Equals(firstAgentId, id, StringComparison.OrdinalIgnoreCase)) detectedDuet = true;
     }
    }
   }

   result.HasTranslation = hasTranslation;
   result.HasRomanization = hasRomanization;
   result.HasDuetAgents = detectedDuet;

   string orig = "";
   string rom = "";
   string trans = "";
   if (index < 0) {
    orig = string.IsNullOrWhiteSpace(preludeText) ? "前奏" : preludeText.Trim();
   } else if (index >= 0 && index < lines.Count) {
    LyricLine active = lines[index];
    ExtractParts(active, out orig, out rom, out trans);
    if (orig.Length == 0) orig = "间奏";
    if (active != null) {
     result.AgentId = (active.AgentId ?? "").Trim();
     result.IsSecondaryAgent = active.IsSecondaryAgent;
     result.BackgroundVocals = backgroundVocalsEnabled ? (active.BackgroundVocals ?? "").Trim() : "";
    }
   }

   string nextOrig = "";
   if (!singleMode && index + 1 >= 0 && index + 1 < lines.Count) {
    string nextRom, nextTrans;
    ExtractParts(lines[index + 1], out nextOrig, out nextRom, out nextTrans);
   }

   if (!showTranslation && !showRomanization) {
    result.Primary = orig;
    result.Secondary = singleMode ? "" : nextOrig;
    result.Tertiary = "";
    result.ShowSecondary = !singleMode;
    result.ShowTertiary = false;
   } else if (showTranslation && !showRomanization) {
    result.Primary = orig;
    result.Secondary = trans.Length > 0 ? trans : (singleMode ? "" : nextOrig);
    result.Tertiary = "";
    result.ShowSecondary = !singleMode || trans.Length > 0;
    result.ShowTertiary = false;
   } else if (!showTranslation && showRomanization) {
    result.Primary = orig;
    result.Secondary = rom.Length > 0 ? rom : (singleMode ? "" : nextOrig);
    result.Tertiary = "";
    result.ShowSecondary = !singleMode || rom.Length > 0;
    result.ShowTertiary = false;
   } else {
    if (rom.Length > 0 && trans.Length > 0) {
     result.Primary = orig;
     result.Secondary = rom;
     result.Tertiary = trans;
     result.ShowSecondary = true;
     result.ShowTertiary = true;
    } else if (trans.Length > 0) {
     result.Primary = orig;
     result.Secondary = trans;
     result.Tertiary = "";
     result.ShowSecondary = true;
     result.ShowTertiary = false;
    } else if (rom.Length > 0) {
     result.Primary = orig;
     result.Secondary = rom;
     result.Tertiary = "";
     result.ShowSecondary = true;
     result.ShowTertiary = false;
    } else {
     result.Primary = orig;
     result.Secondary = singleMode ? "" : nextOrig;
     result.Tertiary = "";
     result.ShowSecondary = !singleMode;
     result.ShowTertiary = false;
    }
   }

   return result;
  }
 }
}
