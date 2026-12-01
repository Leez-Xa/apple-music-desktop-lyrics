using System;
using System.Collections.Generic;

namespace AMLyrics {
 public sealed class AutoCalibrationSuggestion {
  public string TrackKey = "";
  public string ProviderId = "";
  public double SuggestedAbsoluteOffset;
  public int SampleCount;
 }

 public sealed class LyricsAutoCalibrator {
  const double MaxPlausibleResidualSeconds = 12.0;
  const double MaxConsistentSpreadSeconds = 0.35;
  const double RecheckConsistentSpreadSeconds = 0.30;
  const double RecheckMinDivergenceSeconds = 0.25;
  const double ComparisonEpsilon = 1e-9;
  const double MinBigramSimilarity = 0.72;
  const int MaxBufferedSamples = 5;

  readonly HashSet<string> calibratedKeys = new HashSet<string>(StringComparer.Ordinal);
  readonly List<double> samples = new List<double>();
  string activeSessionKey = "";
  int lastNativeActiveIndex = -1;
  int lastMatchedOnlineIndex = -1;

  public void Reset(string trackKey, string providerId) {
   if (string.IsNullOrWhiteSpace(trackKey)) {
    calibratedKeys.Clear();
    samples.Clear();
    activeSessionKey = "";
    lastNativeActiveIndex = -1;
    lastMatchedOnlineIndex = -1;
    return;
   }

   string key = LyricTiming.ComposeKey(trackKey, providerId);
   calibratedKeys.Remove(key);
   if (string.Equals(activeSessionKey, key, StringComparison.Ordinal)) {
    samples.Clear();
    lastNativeActiveIndex = -1;
    lastMatchedOnlineIndex = -1;
   }
  }

  public AutoCalibrationSuggestion Observe(
   string trackKey,
   string providerId,
   LyricDocument onlineDoc,
   NativeLyricsSnapshot nativeSnap,
   double rawClockPositionSeconds,
   bool wasRecentlySeeked,
   bool userHasExplicitOffset) {
   return Observe(
    trackKey,
    providerId,
    onlineDoc,
    nativeSnap,
    rawClockPositionSeconds,
    wasRecentlySeeked,
    userHasExplicitOffset,
    false,
    0.0);
  }

  public AutoCalibrationSuggestion Observe(
   string trackKey,
   string providerId,
   LyricDocument onlineDoc,
   NativeLyricsSnapshot nativeSnap,
   double rawClockPositionSeconds,
   bool wasRecentlySeeked,
   bool userHasExplicitOffset,
   bool hasRememberedAutoOffset,
   double rememberedAutoOffset) {

   if (string.IsNullOrWhiteSpace(trackKey)) return null;
   if (userHasExplicitOffset || wasRecentlySeeked) return null;
   if (double.IsNaN(rawClockPositionSeconds) || double.IsInfinity(rawClockPositionSeconds)) return null;
   if (hasRememberedAutoOffset && (double.IsNaN(rememberedAutoOffset) || double.IsInfinity(rememberedAutoOffset))) return null;
   if (onlineDoc == null || !onlineDoc.IsSynchronized || onlineDoc.Lines == null || onlineDoc.Lines.Count == 0) return null;
   if (nativeSnap == null || nativeSnap.Availability != NativeLyricsAvailability.Available || nativeSnap.Entries == null || nativeSnap.Entries.Count == 0) return null;

   string trimmedProvider = (providerId ?? "").Trim();
   if (string.Equals(trimmedProvider, "local", StringComparison.OrdinalIgnoreCase) ||
       string.Equals(trimmedProvider, "amll", StringComparison.OrdinalIgnoreCase) ||
       string.Equals(trimmedProvider, "apple_cache", StringComparison.OrdinalIgnoreCase)) {
    return null;
   }

   string sessionKey = LyricTiming.ComposeKey(trackKey, trimmedProvider);
   if (calibratedKeys.Contains(sessionKey)) return null;

   if (!string.Equals(activeSessionKey, sessionKey, StringComparison.Ordinal)) {
    activeSessionKey = sessionKey;
    samples.Clear();
    lastNativeActiveIndex = -1;
    lastMatchedOnlineIndex = -1;
   }

   int currentNativeIndex = nativeSnap.ActiveIndex;
   if (currentNativeIndex < 0 || currentNativeIndex >= nativeSnap.Entries.Count) return null;

   if (lastNativeActiveIndex < 0) {
    lastNativeActiveIndex = currentNativeIndex;
    return null;
   }

   if (currentNativeIndex == lastNativeActiveIndex) return null;

   bool isStrictForwardOne = (currentNativeIndex == lastNativeActiveIndex + 1);
   lastNativeActiveIndex = currentNativeIndex;
   if (!isStrictForwardOne) return null;

   NativeLyricEntry nativeEntry = nativeSnap.Entries[currentNativeIndex];
   if (nativeEntry == null || nativeEntry.IsInstrumental) return null;

   string cleanNative = NativeLyricsParser.CleanNativeText(nativeEntry.Text);
   string normNative = LyricsMetadata.Normalize(cleanNative);
   if (string.IsNullOrEmpty(normNative)) return null;

   int matchedIndex = FindMatchingOnlineLine(onlineDoc.Lines, normNative, rawClockPositionSeconds, lastMatchedOnlineIndex);
   if (matchedIndex < 0) return null;

   lastMatchedOnlineIndex = matchedIndex;
   LyricLine matchedLine = onlineDoc.Lines[matchedIndex];
   double delta = matchedLine.TimestampSeconds - rawClockPositionSeconds;
   if (double.IsNaN(delta) || double.IsInfinity(delta) || Math.Abs(delta) > MaxPlausibleResidualSeconds) {
    return null;
   }

   samples.Add(delta);
   while (samples.Count > MaxBufferedSamples) {
    samples.RemoveAt(0);
   }

   if (hasRememberedAutoOffset) {
    double recheckMedian;
    if (!TryComputeRecheckOffset(samples, out recheckMedian)) {
     return null;
    }

    double candidate = RoundTo05(recheckMedian);
    if (Math.Abs(candidate - rememberedAutoOffset) < RecheckMinDivergenceSeconds - ComparisonEpsilon) {
     return null;
    }

    calibratedKeys.Add(sessionKey);
    return new AutoCalibrationSuggestion {
     TrackKey = trackKey,
     ProviderId = trimmedProvider,
     SuggestedAbsoluteOffset = candidate,
     SampleCount = samples.Count
    };
   }

   double suggested;
   if (!TryComputeConsistentOffset(samples, out suggested)) {
    return null;
   }

   calibratedKeys.Add(sessionKey);
   return new AutoCalibrationSuggestion {
    TrackKey = trackKey,
    ProviderId = trimmedProvider,
    SuggestedAbsoluteOffset = RoundTo05(suggested),
    SampleCount = samples.Count
   };
  }

  static int FindMatchingOnlineLine(IList<LyricLine> lines, string normNative, double rawClockPositionSeconds, int lastMatchedIndex) {
   int count = lines.Count;
   int bestIndex = -1;
   double bestDistance = double.MaxValue;

   // First search forward near lastMatchedIndex when available
   if (lastMatchedIndex >= 0 && lastMatchedIndex + 1 < count) {
    int windowEnd = Math.Min(count - 1, lastMatchedIndex + 8);
    for (int i = lastMatchedIndex + 1; i <= windowEnd; i++) {
     if (OnlineLineMatches(lines[i], normNative)) {
      double dist = Math.Abs(lines[i].TimestampSeconds - rawClockPositionSeconds);
      if (dist <= MaxPlausibleResidualSeconds && dist < bestDistance) {
       bestDistance = dist;
       bestIndex = i;
      }
     }
    }
    if (bestIndex >= 0) return bestIndex;
   }

   // Fallback: search around expected timestamp position across document
   for (int i = 0; i < count; i++) {
    LyricLine line = lines[i];
    if (line == null) continue;
    double dist = Math.Abs(line.TimestampSeconds - rawClockPositionSeconds);
    if (dist > MaxPlausibleResidualSeconds) continue;
    if (OnlineLineMatches(line, normNative)) {
     if (dist < bestDistance) {
      bestDistance = dist;
      bestIndex = i;
     }
    }
   }

   return bestIndex;
  }

  static bool OnlineLineMatches(LyricLine line, string normNative) {
   if (line == null) return false;
   string orig, rom, trans;
   LyricsTrackResolver.ExtractParts(line, out orig, out rom, out trans);
   string normOnline = LyricsMetadata.Normalize(orig);
   return LinesMatch(normOnline, normNative);
  }

  static bool TryComputeConsistentOffset(List<double> buffer, out double offset) {
   offset = 0.0;
   if (buffer == null || buffer.Count < 2) return false;

   var sorted = new List<double>(buffer);
   sorted.Sort();
   int n = sorted.Count;
   double fullSpread = sorted[n - 1] - sorted[0];
   if (fullSpread <= MaxConsistentSpreadSeconds) {
    offset = (n % 2 == 1) ? sorted[n / 2] : (sorted[n / 2 - 1] + sorted[n / 2]) / 2.0;
    return true;
   }

   if (n >= 3) {
    // Check last 3 samples: if the 2 closest are within threshold, accept the median
    var recent = new List<double>(3);
    recent.Add(buffer[buffer.Count - 3]);
    recent.Add(buffer[buffer.Count - 2]);
    recent.Add(buffer[buffer.Count - 1]);
    recent.Sort();
    double d01 = recent[1] - recent[0];
    double d12 = recent[2] - recent[1];
    if (Math.Min(d01, d12) <= MaxConsistentSpreadSeconds) {
     offset = recent[1];
     return true;
    }
   }

   return false;
  }

  static bool TryComputeRecheckOffset(List<double> buffer, out double median) {
   median = 0.0;
   if (buffer == null || buffer.Count < 3) return false;

   var recent = new List<double>(3);
   recent.Add(buffer[buffer.Count - 3]);
   recent.Add(buffer[buffer.Count - 2]);
   recent.Add(buffer[buffer.Count - 1]);
   recent.Sort();

   double spread = recent[2] - recent[0];
   if (spread > RecheckConsistentSpreadSeconds + ComparisonEpsilon) {
    return false;
   }

   median = recent[1];
   return true;
  }

  static double RoundTo05(double value) {
   double rounded = Math.Round(value * 20.0, MidpointRounding.AwayFromZero) / 20.0;
   return Math.Abs(rounded) < 0.0001 ? 0.0 : rounded;
  }

  static bool LinesMatch(string normA, string normB) {
   if (string.IsNullOrEmpty(normA) || string.IsNullOrEmpty(normB)) return false;
   if (string.Equals(normA, normB, StringComparison.Ordinal)) return true;
   if (normA.Length >= 4 && normB.Length >= 4) {
    int minLen = Math.Min(normA.Length, normB.Length);
    int maxLen = Math.Max(normA.Length, normB.Length);
    if ((double)minLen / maxLen >= 0.75 &&
        (normA.IndexOf(normB, StringComparison.Ordinal) >= 0 ||
         normB.IndexOf(normA, StringComparison.Ordinal) >= 0)) {
     return true;
    }
    if (BigramDiceSimilarity(normA, normB) >= MinBigramSimilarity) return true;
   }
   return false;
  }

  static double BigramDiceSimilarity(string a, string b) {
   int lenA = a.Length - 1;
   int lenB = b.Length - 1;
   if (lenA <= 0 || lenB <= 0) return 0.0;

   var counts = new Dictionary<string, int>(StringComparer.Ordinal);
   for (int i = 0; i < lenA; i++) {
    string bg = a.Substring(i, 2);
    int c;
    counts.TryGetValue(bg, out c);
    counts[bg] = c + 1;
   }

   int intersection = 0;
   for (int i = 0; i < lenB; i++) {
    string bg = b.Substring(i, 2);
    int c;
    if (counts.TryGetValue(bg, out c) && c > 0) {
     intersection++;
     counts[bg] = c - 1;
    }
   }

   return (2.0 * intersection) / (lenA + lenB);
  }
 }
}
