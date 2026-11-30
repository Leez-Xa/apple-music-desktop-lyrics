using System;
using System.Collections.Generic;

namespace AMLyrics {
 public static class LyricsRetimer {
  const double MinLineSimilarity = 0.72;
  const double InlierToleranceSeconds = 1.5;
  const double MaxAllowedOffsetSeconds = 30.0;
  const double MinDriftSpanSeconds = 30.0;
  const double MinPairSpanForSlopeSeconds = 15.0;
  const double MinSignificantDrift = 0.001;
  const double MaxBoundedDrift = 0.015;
  const int MaxDpLines = 320;

  sealed class NormLine {
   public double TimestampSeconds;
   public string NormalizedText;
  }

  sealed class AlignedPair {
   public double NativeTs;
   public double ThirdTs;
   public double Delta;
  }

  public static LyricDocument RetimeToNative(LyricDocument nativeDoc, LyricDocument thirdPartyDoc) {
   double offset;
   double drift;
   return RetimeToNative(nativeDoc, thirdPartyDoc, out offset, out drift);
  }

  public static LyricDocument RetimeToNative(
   LyricDocument nativeDoc,
   LyricDocument thirdPartyDoc,
   out double appliedOffsetSeconds,
   out double appliedDriftPerSecond) {

   appliedOffsetSeconds = 0.0;
   appliedDriftPerSecond = 0.0;

   if (nativeDoc == null || thirdPartyDoc == null ||
       !nativeDoc.IsSynchronized || !thirdPartyDoc.IsSynchronized ||
       nativeDoc.Lines == null || thirdPartyDoc.Lines == null ||
       nativeDoc.Lines.Count == 0 || thirdPartyDoc.Lines.Count == 0) {
    return null;
   }

   List<NormLine> nativeLines = ExtractNormalizedLines(nativeDoc.Lines);
   List<NormLine> thirdLines = ExtractNormalizedLines(thirdPartyDoc.Lines);
   if (nativeLines.Count == 0 || thirdLines.Count == 0) return null;

   List<AlignedPair> aligned = AlignMonotonically(nativeLines, thirdLines);
   int minRequired = Math.Min(3, Math.Min(nativeLines.Count, thirdLines.Count));
   if (minRequired < 1) minRequired = 1;
   if (aligned.Count < minRequired) return null;

   var allDeltas = new List<double>(aligned.Count);
   for (int i = 0; i < aligned.Count; i++) {
    allDeltas.Add(aligned[i].Delta);
   }
   double coarseMedian = ComputeMedian(allDeltas);

   var inliers = new List<AlignedPair>(aligned.Count);
   for (int i = 0; i < aligned.Count; i++) {
    if (Math.Abs(aligned[i].Delta - coarseMedian) <= InlierToleranceSeconds) {
     inliers.Add(aligned[i]);
    }
   }
   if (inliers.Count < minRequired) {
    inliers = aligned;
   }

   double tPivot = 0.0;
   double drift = 0.0;
   if (inliers.Count >= 5) {
    double minT = inliers[0].ThirdTs;
    double maxT = inliers[inliers.Count - 1].ThirdTs;
    if (maxT - minT >= MinDriftSpanSeconds) {
     var slopes = new List<double>();
     for (int i = 0; i < inliers.Count; i++) {
      for (int j = i + 1; j < inliers.Count; j++) {
       double dt = inliers[j].ThirdTs - inliers[i].ThirdTs;
       if (dt >= MinPairSpanForSlopeSeconds) {
        slopes.Add((inliers[j].Delta - inliers[i].Delta) / dt);
       }
      }
     }
     if (slopes.Count >= 3) {
      double candidateSlope = ComputeMedian(slopes);
      if (Math.Abs(candidateSlope) >= MinSignificantDrift && Math.Abs(candidateSlope) <= MaxBoundedDrift) {
       drift = candidateSlope;
      }
     }
    }
   }

   var inlierTimes = new List<double>(inliers.Count);
   for (int i = 0; i < inliers.Count; i++) inlierTimes.Add(inliers[i].ThirdTs);
   tPivot = ComputeMedian(inlierTimes);

   var adjustedDeltas = new List<double>(inliers.Count);
   for (int i = 0; i < inliers.Count; i++) {
    adjustedDeltas.Add(inliers[i].Delta - drift * (inliers[i].ThirdTs - tPivot));
   }
   double baseOffset = ComputeMedian(adjustedDeltas);

   if (double.IsNaN(baseOffset) || double.IsInfinity(baseOffset) || Math.Abs(baseOffset) > MaxAllowedOffsetSeconds) {
    return null;
   }

   appliedOffsetSeconds = baseOffset;
   appliedDriftPerSecond = drift;

   return BuildRetimedClone(thirdPartyDoc, baseOffset, drift, tPivot);
  }

  static LyricDocument BuildRetimedClone(LyricDocument source, double baseOffset, double drift, double tPivot) {
   var clone = new LyricDocument {
    Source = source.Source ?? "",
    ProviderId = source.ProviderId ?? "",
    IsSynchronized = source.IsSynchronized,
    HasDuetAgents = source.HasDuetAgents,
    IsNativeAppleCache = false,
    AppliedSimplifiedReplacement = source.AppliedSimplifiedReplacement,
    RetimedFromNative = true,
    DocumentDurationSeconds = source.DocumentDurationSeconds
   };

   for (int i = 0; i < source.Lines.Count; i++) {
    LyricLine line = source.Lines[i];
    if (line == null) continue;

    double lineShift = baseOffset + drift * (line.TimestampSeconds - tPivot);
    double newStart = Math.Max(0.0, line.TimestampSeconds + lineShift);
    double newEnd = line.EndSeconds > 0.0
     ? Math.Max(newStart, line.EndSeconds + lineShift)
     : 0.0;

    var newLine = new LyricLine(newStart, line.Text, line.Translation, line.Romanization) {
     EndSeconds = newEnd,
     AgentId = line.AgentId ?? "",
     IsSecondaryAgent = line.IsSecondaryAgent,
     BackgroundVocals = line.BackgroundVocals ?? ""
    };

    if (line.Words != null && line.Words.Count > 0) {
     for (int w = 0; w < line.Words.Count; w++) {
      LyricWord word = line.Words[w];
      if (word == null) continue;
      double wordShift = baseOffset + drift * (word.StartSeconds - tPivot);
      double ws = Math.Max(0.0, word.StartSeconds + wordShift);
      double we = Math.Max(ws, word.EndSeconds + wordShift);
      newLine.Words.Add(new LyricWord(ws, we, word.Text, word.StartCharIndex, word.Length));
     }
    }

    clone.Lines.Add(newLine);
   }

   return clone;
  }

  static List<NormLine> ExtractNormalizedLines(IList<LyricLine> lines) {
   var result = new List<NormLine>();
   if (lines == null) return result;
   for (int i = 0; i < lines.Count && result.Count < MaxDpLines; i++) {
    LyricLine line = lines[i];
    if (line == null) continue;
    string primary, rom, trans;
    LyricsTrackResolver.ExtractParts(line, out primary, out rom, out trans);
    string norm = LyricsMetadata.Normalize(primary);
    if (norm.Length == 0) continue;
    result.Add(new NormLine {
     TimestampSeconds = line.TimestampSeconds,
     NormalizedText = norm
    });
   }
   return result;
  }

  static List<AlignedPair> AlignMonotonically(List<NormLine> nativeLines, List<NormLine> thirdLines) {
   int n = nativeLines.Count;
   int m = thirdLines.Count;

   var dp = new double[n + 1, m + 1];
   var choice = new byte[n + 1, m + 1]; // 1 = skip native, 2 = skip third, 3 = match

   for (int i = 1; i <= n; i++) {
    NormLine nl = nativeLines[i - 1];
    for (int j = 1; j <= m; j++) {
     double best = dp[i - 1, j];
     byte bestChoice = 1;

     if (dp[i, j - 1] > best) {
      best = dp[i, j - 1];
      bestChoice = 2;
     }

     NormLine tl = thirdLines[j - 1];
     double sim = ComputeNormalizedSimilarity(nl.NormalizedText, tl.NormalizedText);
     if (sim >= MinLineSimilarity) {
      // Slight tie-breaker favoring closer timestamps when chorus lines repeat.
      double timePenalty = Math.Min(0.15, Math.Abs(nl.TimestampSeconds - tl.TimestampSeconds) * 0.002);
      double matchScore = dp[i - 1, j - 1] + sim - timePenalty;
      if (matchScore > best) {
       best = matchScore;
       bestChoice = 3;
      }
     }

     dp[i, j] = best;
     choice[i, j] = bestChoice;
    }
   }

   var pairs = new List<AlignedPair>();
   int ci = n;
   int cj = m;
   while (ci > 0 && cj > 0) {
    byte c = choice[ci, cj];
    if (c == 3) {
     NormLine nl = nativeLines[ci - 1];
     NormLine tl = thirdLines[cj - 1];
     pairs.Add(new AlignedPair {
      NativeTs = nl.TimestampSeconds,
      ThirdTs = tl.TimestampSeconds,
      Delta = nl.TimestampSeconds - tl.TimestampSeconds
     });
     ci--;
     cj--;
    } else if (c == 1) {
     ci--;
    } else {
     cj--;
    }
   }

   pairs.Reverse();
   return pairs;
  }

  internal static double ComputeNormalizedSimilarity(string a, string b) {
   if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return 0.0;
   if (string.Equals(a, b, StringComparison.Ordinal)) return 1.0;

   int la = a.Length;
   int lb = b.Length;
   int maxLen = Math.Max(la, lb);
   int minLen = Math.Min(la, lb);
   if (minLen * 10 < maxLen * 6) return 0.0;

   int dist = ComputeLevenshteinDistance(a, b);
   return 1.0 - ((double)dist / maxLen);
  }

  static int ComputeLevenshteinDistance(string a, string b) {
   int n = a.Length;
   int m = b.Length;
   var prev = new int[m + 1];
   var curr = new int[m + 1];

   for (int j = 0; j <= m; j++) prev[j] = j;

   for (int i = 1; i <= n; i++) {
    curr[0] = i;
    char ca = a[i - 1];
    for (int j = 1; j <= m; j++) {
     int cost = ca == b[j - 1] ? 0 : 1;
     int del = prev[j] + 1;
     int ins = curr[j - 1] + 1;
     int sub = prev[j - 1] + cost;
     int best = del < ins ? del : ins;
     if (sub < best) best = sub;
     curr[j] = best;
    }
    int[] tmp = prev;
    prev = curr;
    curr = tmp;
   }
   return prev[m];
  }

  static double ComputeMedian(List<double> values) {
   if (values == null || values.Count == 0) return 0.0;
   values.Sort();
   int mid = values.Count / 2;
   if ((values.Count % 2) == 1) return values[mid];
   return (values[mid - 1] + values[mid]) * 0.5;
  }
 }
}
