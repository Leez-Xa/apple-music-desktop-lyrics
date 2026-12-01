using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace AMLyrics {
 public sealed class MediaSample {
  public TrackSnapshot Track;
  public bool TimelineReliable;
  public string Status = "Waiting";
  public string Message = "等待 Apple Music";
  public string PlaybackStatus = "";
  public bool CanPlayPause;
  public bool CanPrevious;
  public bool CanNext;
  public DateTime ReceivedAtUtc = DateTime.UtcNow;
  public DateTime TimelineUpdatedUtc = DateTime.MinValue;
  public double RawPositionSeconds;
 }
 public interface IMediaSource : IDisposable { MediaSample Read(); }
 public interface IMediaSourceLifecycle {
  bool IsPolling { get; }
  void StartPolling();
  void StopPolling();
  void ResetSample();
 }
 public static class PlaybackMath {
  public static bool IsFresh(MediaSample sample, DateTime now) {
   return sample != null && (now - sample.ReceivedAtUtc).TotalSeconds <= 3 && (now - sample.ReceivedAtUtc).TotalSeconds >= -1;
  }
  public static double Position(MediaSample sample, DateTime now) {
   if (sample == null || sample.Track == null) return 0;
   var t = sample.Track;
   double elapsed = Math.Max(0, (now - t.CapturedAtUtc).TotalSeconds);
   double p = t.PositionSeconds;
   if (sample.TimelineReliable && IsFresh(sample, now) && t.IsPlaying) p += Math.Min(elapsed, 3) * t.PlaybackRate;
   return Math.Max(0, Math.Min(t.DurationSeconds, p));
  }
  public static int FindLine(IList<LyricLine> lines, double position) {
   int lo = 0, hi = lines.Count - 1, found = -1;
   while (lo <= hi) {
    int mid = lo + (hi - lo) / 2;
    if (lines[mid].TimestampSeconds <= position) { found = mid; lo = mid + 1; }
    else hi = mid - 1;
   }
   return found;
  }
 }
 public sealed class LyricTiming {
  public const double DefaultLeadSeconds = 1.5;
  public const double NativeDefaultLeadSeconds = 1.2;
  public const double MaxRelativeOffsetSeconds = 15.0;
  public const double MinOffsetSeconds = DefaultLeadSeconds - MaxRelativeOffsetSeconds;
  public const double MaxOffsetSeconds = DefaultLeadSeconds + MaxRelativeOffsetSeconds;
  const double GlobalMinOffsetSeconds = -MaxRelativeOffsetSeconds;
  Dictionary<string,double> offsets = new Dictionary<string,double>();
  Dictionary<string,double> autoOffsets = new Dictionary<string,double>();
  public static string ComposeKey(string trackKey, string providerId) {
   string baseKey = trackKey ?? "";
   if (string.IsNullOrWhiteSpace(providerId)) return baseKey;
   return baseKey + "||" + providerId.Trim().ToLowerInvariant();
  }
  public static double GetDefaultLeadSeconds(string providerId) {
   if (!string.IsNullOrWhiteSpace(providerId)) {
    string trimmed = providerId.Trim();
    if (string.Equals(trimmed, "amll", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(trimmed, "apple_cache", StringComparison.OrdinalIgnoreCase)) {
     return NativeDefaultLeadSeconds;
    }
   }
   return DefaultLeadSeconds;
  }
  public double Read(string key) { double value; return key != null && offsets.TryGetValue(key, out value) ? value : DefaultLeadSeconds; }
  public double Read(string trackKey, string providerId) {
   if (trackKey != null) {
    double value;
    string composed = ComposeKey(trackKey, providerId);
    if (offsets.TryGetValue(composed, out value)) return value;
    if (!string.Equals(composed, trackKey, StringComparison.Ordinal) && offsets.TryGetValue(trackKey, out value)) return value;
    if (autoOffsets.TryGetValue(composed, out value)) return value;
   }
   return GetDefaultLeadSeconds(providerId);
  }
  public double ReadRelative(string key) { return Math.Round(Read(key) - DefaultLeadSeconds, 1); }
  public double ReadRelative(string trackKey, string providerId) {
   return Math.Round(Read(trackKey, providerId) - GetDefaultLeadSeconds(providerId), 2);
  }
  public double Adjust(string key, double delta) {
   double previous = Read(key);
   if (string.IsNullOrWhiteSpace(key) || !IsFinite(delta)) return previous;
   double value = Math.Round(ClampOffset(previous + delta), 1);
   if (Math.Abs(value - DefaultLeadSeconds) < 0.001) {
    offsets.Remove(key);
    return DefaultLeadSeconds;
   }
   offsets[key] = value; return value;
  }
  public double Adjust(string trackKey, string providerId, double delta) {
   double previous = Read(trackKey, providerId);
   if (string.IsNullOrWhiteSpace(trackKey) || !IsFinite(delta)) return previous;
   double defaultLead = GetDefaultLeadSeconds(providerId);
   double value = Math.Round(ClampOffsetForProvider(previous + delta, providerId), 2);
   string composed = ComposeKey(trackKey, providerId);
   if (Math.Abs(value - defaultLead) < 0.001) {
    offsets.Remove(composed);
    return defaultLead;
   }
   offsets[composed] = value;
   return value;
  }
  public double SetRelative(string trackKey, string providerId, double relativeSeconds) {
   double previous = Read(trackKey, providerId);
   if (string.IsNullOrWhiteSpace(trackKey) || !IsFinite(relativeSeconds)) return previous;
   double defaultLead = GetDefaultLeadSeconds(providerId);
   return SetAbsolute(trackKey, providerId, defaultLead + relativeSeconds);
  }
  public double SetAbsolute(string trackKey, string providerId, double absoluteSeconds) {
   double previous = Read(trackKey, providerId);
   if (string.IsNullOrWhiteSpace(trackKey) || !IsFinite(absoluteSeconds)) return previous;
   double defaultLead = GetDefaultLeadSeconds(providerId);
   double value = Math.Round(ClampOffsetForProvider(absoluteSeconds, providerId), 2);
   string composed = ComposeKey(trackKey, providerId);
   if (Math.Abs(value - defaultLead) < 0.001) {
    offsets.Remove(composed);
    return defaultLead;
   }
   offsets[composed] = value;
   return value;
  }
  public bool HasExplicitOffset(string trackKey, string providerId) {
   if (string.IsNullOrWhiteSpace(trackKey)) return false;
   string composed = ComposeKey(trackKey, providerId);
   return offsets.ContainsKey(composed) || offsets.ContainsKey(trackKey);
  }
  public bool HasAutoOffset(string trackKey, string providerId) {
   if (string.IsNullOrWhiteSpace(trackKey)) return false;
   return autoOffsets.ContainsKey(ComposeKey(trackKey, providerId));
  }
  public bool TryReadAutoOffset(string trackKey, string providerId, out double value) {
   value = 0;
   if (string.IsNullOrWhiteSpace(trackKey)) return false;
   return autoOffsets.TryGetValue(ComposeKey(trackKey, providerId), out value);
  }
  public double SetAutoOffset(string trackKey, string providerId, double absoluteSeconds) {
   if (string.IsNullOrWhiteSpace(trackKey) || !IsFinite(absoluteSeconds)) {
    return Read(trackKey, providerId);
   }
   double value = Math.Round(ClampOffsetForProvider(absoluteSeconds, providerId), 2);
   autoOffsets[ComposeKey(trackKey, providerId)] = value;
   return value;
  }
  public void Reset(string key) { if (key != null) offsets.Remove(key); }
  public void Reset(string trackKey, string providerId) {
   if (trackKey == null) return;
   string composed = ComposeKey(trackKey, providerId);
   offsets.Remove(composed);
   autoOffsets.Remove(composed);
  }
  public Dictionary<string,double> ReadOffsets() { return new Dictionary<string,double>(offsets); }
  public void LoadOffsets(IDictionary<string,double> values) { offsets = NormalizeOffsets(values); }
  public Dictionary<string,double> ReadAutoOffsets() { return new Dictionary<string,double>(autoOffsets); }
  public void LoadAutoOffsets(IDictionary<string,double> values) { autoOffsets = NormalizeOffsets(values); }
  internal static Dictionary<string,double> NormalizeOffsets(IDictionary<string,double> values) {
   var normalized = new Dictionary<string,double>();
   if (values == null) return normalized;
   foreach (var entry in values) {
    if (!string.IsNullOrWhiteSpace(entry.Key) && IsFinite(entry.Value)) {
     normalized[entry.Key] = ClampOffsetForKey(entry.Key, entry.Value);
    }
   }
   return normalized;
  }
  static bool IsFinite(double value) { return !double.IsNaN(value) && !double.IsInfinity(value); }
  static double ClampOffset(double value) { return Math.Max(MinOffsetSeconds, Math.Min(MaxOffsetSeconds, value)); }
  static double ClampOffsetForProvider(double value, string providerId) {
   double defaultLead = GetDefaultLeadSeconds(providerId);
   return Math.Max(defaultLead - MaxRelativeOffsetSeconds, Math.Min(defaultLead + MaxRelativeOffsetSeconds, value));
  }
  static double ClampOffsetForKey(string key, double value) {
   if (!string.IsNullOrEmpty(key)) {
    int sep = key.LastIndexOf("||", StringComparison.Ordinal);
    if (sep >= 0 && sep + 2 < key.Length) {
     return ClampOffsetForProvider(value, key.Substring(sep + 2));
    }
   }
   return ClampOffset(value);
  }
  public static double Position(MediaSample sample, DateTime now, double offset) {
   // Positive offset means show each lyric earlier; negative allows a delayed first line/prelude.
   return PlaybackMath.Position(sample, now) + ClampOffset(offset);
  }
  public static double PositionFromClock(double clockSeconds, double offset) {
   double safeClock = IsFinite(clockSeconds) ? clockSeconds : 0.0;
   double safeOffset = IsFinite(offset) ? Math.Max(GlobalMinOffsetSeconds, Math.Min(MaxOffsetSeconds, offset)) : 0.0;
   return safeClock + safeOffset;
  }
 }
 public static class LrcParser {
  static readonly Regex Stamp = new Regex(@"\[(\d{1,4}):([0-5]?\d)(?:[\.:](\d{1,3}))?\]", RegexOptions.Compiled);
  static readonly Regex WordStamp = new Regex(@"<(\d{1,4}):([0-5]?\d)(?:[\.:](\d{1,3}))?>", RegexOptions.Compiled);
  static readonly Regex Offset = new Regex(@"\[offset:([+-]?\d+)\]", RegexOptions.IgnoreCase);
  static readonly Regex Metadata = new Regex(@"^\[(ar|al|ti|au|by|re|ve|length|offset):.*\]$", RegexOptions.IgnoreCase);

  sealed class ParsedTimedEntry {
   public LyricLine Line;
   public bool NeedsFinalWordClosure;
  }

  static double ParseStampSeconds(Match match, double offset) {
   double minutes = double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
   double seconds = double.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
   string fraction = match.Groups[3].Value;
   double f = fraction.Length == 0 ? 0 : double.Parse(fraction, CultureInfo.InvariantCulture) / Math.Pow(10, fraction.Length);
   return Math.Max(0, minutes * 60 + seconds + f - offset);
  }

  static ParsedTimedEntry ParseEnhancedLine(double lineTs, string rawBody, string lineText, double offset) {
   MatchCollection wordMatches = WordStamp.Matches(rawBody);
   if (wordMatches.Count == 0 || lineText.Length == 0) {
    return new ParsedTimedEntry { Line = new LyricLine(lineTs, lineText), NeedsFinalWordClosure = false };
   }

   var segments = new List<RawTextSegment>();
   if (wordMatches[0].Index > 0) {
    string prefix = rawBody.Substring(0, wordMatches[0].Index);
    double firstTagTs = ParseStampSeconds(wordMatches[0], offset);
    segments.Add(new RawTextSegment {
     StartSeconds = lineTs,
     EndSeconds = Math.Max(lineTs, firstTagTs),
     Text = prefix,
     IsTimed = true
    });
   }

   bool lastClosedExplicitly = true;
   for (int i = 0; i < wordMatches.Count; i++) {
    Match wm = wordMatches[i];
    double tStart = ParseStampSeconds(wm, offset);
    int segStart = wm.Index + wm.Length;
    int segEnd = (i + 1 < wordMatches.Count) ? wordMatches[i + 1].Index : rawBody.Length;
    string segText = rawBody.Substring(segStart, segEnd - segStart);
    if (segText.Length == 0) continue;

    bool hasNext = (i + 1 < wordMatches.Count);
    double tEnd = hasNext ? Math.Max(tStart, ParseStampSeconds(wordMatches[i + 1], offset)) : tStart;
    segments.Add(new RawTextSegment {
     StartSeconds = tStart,
     EndSeconds = tEnd,
     Text = segText,
     IsTimed = true
    });
    if (!string.IsNullOrWhiteSpace(segText)) {
     lastClosedExplicitly = hasNext;
    }
   }

   string trimmedText;
   List<LyricWord> candidateWords;
   WordLyricsParsers.BuildTrimmedLineAndWords(segments, out trimmedText, out candidateWords);
   var line = new LyricLine(lineTs, lineText);
   if (string.Equals(trimmedText, lineText, StringComparison.Ordinal) && candidateWords.Count > 0) {
    line.Words = candidateWords;
   }
   return new ParsedTimedEntry {
    Line = line,
    NeedsFinalWordClosure = !lastClosedExplicitly && line.Words.Count > 0
   };
  }

  public static LyricDocument Parse(string text, string source) {
   if (text == null) throw new ArgumentNullException("text");
   var document = new LyricDocument { Source = source };
   var plain = new List<string>();
   var rawEntries = new List<ParsedTimedEntry>();
   double offset = 0;
   foreach (Match match in Offset.Matches(text)) { long value; if (long.TryParse(match.Groups[1].Value, out value)) offset = value / 1000.0; }
   foreach (string original in text.Replace("\r", "").Split('\n')) {
    string line = original.Trim().TrimStart('\uFEFF');
    var stamps = new List<Match>();
    int end = 0;
    foreach (Match match in Stamp.Matches(line)) {
     if (match.Index != end) break;
     stamps.Add(match); end = match.Index + match.Length;
    }
    if (stamps.Count == 0) {
     if (line.Length > 0 && !Metadata.IsMatch(line)) {
      string cleaned = WordStamp.Replace(line, "").Trim();
      if (cleaned.Length > 0) plain.Add(cleaned);
     }
     continue;
    }
    string rawBody = line.Substring(end);
    string words = WordStamp.Replace(rawBody, "").Trim();
    if (stamps.Count == 1 && words.Length > 0 && WordStamp.IsMatch(rawBody)) {
     double ts = ParseStampSeconds(stamps[0], offset);
     rawEntries.Add(ParseEnhancedLine(ts, rawBody, words, offset));
    } else {
     foreach (Match stamp in stamps) {
      rawEntries.Add(new ParsedTimedEntry {
       Line = new LyricLine(ParseStampSeconds(stamp, offset), words),
       NeedsFinalWordClosure = false
      });
     }
    }
   }
   if (rawEntries.Count > 0) {
    // Same timestamp may represent a translation/romanization, or an occasional overlapping backing-vocal line in monolingual LRCs.
    var groups = rawEntries.OrderBy(e => e.Line.TimestampSeconds)
     .GroupBy(e => e.Line.TimestampSeconds)
     .Select(g => {
      var parts = g.Select(e => e.Line.Text).Distinct().ToList();
      var nonEmpty = parts.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
      ParsedTimedEntry primary = g.FirstOrDefault(e => parts.Count > 0 && e.Line.Text == parts[0] && e.Line.Words.Count > 0)
       ?? g.FirstOrDefault(e => parts.Count > 0 && e.Line.Text == parts[0])
       ?? g.First();
      return new { Key = g.Key, Parts = parts, NonEmpty = nonEmpty, Primary = primary };
     }).ToList();

    int totalNonEmptyGroups = groups.Count(g => g.NonEmpty.Count >= 1);
    int multiLineGroups = groups.Count(g => g.NonEmpty.Count >= 2);
    bool treatAsMultiTrack =
     (totalNonEmptyGroups <= 4 && multiLineGroups >= 1) ||
     (multiLineGroups >= 3 && (double)multiLineGroups / Math.Max(1, totalNonEmptyGroups) >= 0.25);

    var finalLines = new List<LyricLine>(groups.Count);
    for (int i = 0; i < groups.Count; i++) {
     var g = groups[i];
     string joinedText = treatAsMultiTrack
      ? string.Join("\n", g.Parts)
      : (g.Parts.Count > 1 ? string.Join(" / ", g.NonEmpty) : string.Join("\n", g.Parts));
     var item = new LyricLine(g.Key, joinedText);
     if (treatAsMultiTrack) {
      if (g.NonEmpty.Count == 2) item.Translation = g.NonEmpty[1];
      else if (g.NonEmpty.Count >= 3) { item.Romanization = g.NonEmpty[1]; item.Translation = g.NonEmpty[2]; }
     }
     bool preserveWords = (treatAsMultiTrack || g.NonEmpty.Count <= 1) &&
      g.Primary != null &&
      g.Primary.Line.Words.Count > 0 &&
      joinedText.StartsWith(g.Primary.Line.Text, StringComparison.Ordinal);
     if (preserveWords) {
      var candidateWords = new List<LyricWord>(g.Primary.Line.Words.Count);
      for (int w = 0; w < g.Primary.Line.Words.Count; w++) {
       candidateWords.Add(g.Primary.Line.Words[w].Clone());
      }
      if (g.Primary.NeedsFinalWordClosure && candidateWords.Count > 0) {
       LyricWord lastWord = candidateWords[candidateWords.Count - 1];
       double closeAt = (i + 1 < groups.Count)
        ? Math.Min(groups[i + 1].Key, lastWord.StartSeconds + 1.2)
        : (lastWord.StartSeconds + 1.2);
       lastWord.EndSeconds = Math.Max(lastWord.StartSeconds, closeAt);
      }
      item.Words = WordLyricsParsers.ValidateAndNormalizeWords(item.Text, candidateWords);
     }
     finalLines.Add(item);
    }
    document.Lines = finalLines;
    document.IsSynchronized = true;
   } else {
    document.Lines = plain.Select(s => new LyricLine(0, s)).ToList();
    document.IsSynchronized = false;
   }
   return document;
  }
 }
 public sealed class LocalLyricsProvider : ILyricsProvider {
  readonly Dictionary<string, LyricDocument> documents = new Dictionary<string, LyricDocument>();
  public void Assign(string key, LyricDocument document) { lock (documents) documents[key] = document; }
  public Task<LyricDocument> GetAsync(TrackSnapshot track, CancellationToken token) {
   token.ThrowIfCancellationRequested();
   LyricDocument document;
   lock (documents) documents.TryGetValue(track.Key, out document);
   return Task.FromResult(document);
  }
  public static async Task<LyricDocument> ReadFileAsync(string path, CancellationToken token) {
   return await Task.Run(() => {
    token.ThrowIfCancellationRequested();
    var info = new FileInfo(path);
    if (info.Length > 2 * 1024 * 1024) throw new InvalidDataException("歌词文件超过 2 MB，请选择较小文件。");
    // Strict UTF-8 avoids silently corrupting Chinese legacy-encoded files.
    string text;
    using (var reader = new StreamReader(path, new UTF8Encoding(false, true), true)) text = reader.ReadToEnd();
    token.ThrowIfCancellationRequested();
    LyricDocument document = UnifiedLyricsFormatDetector.Parse(text, "本地 · " + Path.GetFileName(path), Path.GetExtension(path));
    if (document != null) document.ProviderId = "local";
    return document;
   }, token).ConfigureAwait(false);
  }
 }
 // Provider order is explicit. A user-selected local override precedes authorized automatic lookup.
 public sealed class LyricsProviders : ILyricsProvider {
  readonly ILyricsProvider[] providers;
  public LyricsProviders(params ILyricsProvider[] providers) { this.providers = providers; }
  public async Task<LyricDocument> GetAsync(TrackSnapshot track, CancellationToken token) {
   foreach (var provider in providers) {
    token.ThrowIfCancellationRequested();
    var document = await provider.GetAsync(track, token).ConfigureAwait(false);
    token.ThrowIfCancellationRequested();
    if (document != null && document.Lines.Count > 0) return document;
   }
   return null;
  }
 }
 public sealed class LyricState {
  public string Key = "";
  public LyricDocument Document;
  public bool Loading;
  public string Error = "";
 }
 public sealed class LyricSession : IDisposable {
  readonly object gate = new object();
  readonly ILyricsProvider provider;
  CancellationTokenSource request;
  int generation;
  LyricState state = new LyricState();
  public LyricSession(ILyricsProvider provider) { this.provider = provider; }
  public LyricState Read() { lock (gate) return state; }
  public void Clear() {
   lock (gate) { generation++; if (request != null) request.Cancel(); state = new LyricState(); }
  }
  public void ReplaceDocument(string trackKey, LyricDocument document) {
   lock (gate) {
    generation++;
    if (request != null) request.Cancel();
    state = new LyricState { Key = trackKey ?? "", Document = document };
   }
  }
  public async Task SelectAsync(TrackSnapshot track) {
   CancellationTokenSource current;
   int version;
   lock (gate) {
    generation++; version = generation;
    if (request != null) request.Cancel();
    current = new CancellationTokenSource(); request = current;
    state = new LyricState { Key = track.Key, Loading = true };
   }
   try {
    var document = await provider.GetAsync(track, current.Token).ConfigureAwait(false);
    lock (gate) {
     if (generation == version && !current.IsCancellationRequested)
      state = new LyricState { Key = track.Key, Document = document };
    }
   } catch (OperationCanceledException) {
   } catch (Exception ex) {
    lock (gate) if (generation == version) state = new LyricState { Key = track.Key, Error = ex.Message };
   } finally {
    lock (gate) { if (request == current) request = null; current.Dispose(); }
   }
  }
  public void Dispose() { Clear(); }
 }
}
