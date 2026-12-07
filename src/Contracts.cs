using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
namespace AMLyrics {
 public sealed class TrackSnapshot {
  public string Title = "";
  public string Artist = "";
  public string Album = "";
  public string SourceAppId = "";
  public double PositionSeconds;
  public double DurationSeconds;
  public double PlaybackRate = 1;
  public DateTime CapturedAtUtc = DateTime.UtcNow;
  public bool IsPlaying;
  public bool IsAppleMusic;
  public string Key { get { return SourceAppId + "|" + Title + "|" + Artist + "|" + Album; } }
 }
 public sealed class LyricWord {
  public double StartSeconds;
  public double EndSeconds;
  public string Text = "";
  public int StartCharIndex;
  public int Length;
  public LyricWord(double startSeconds, double endSeconds, string text, int startCharIndex = 0, int length = 0) {
   double start = double.IsNaN(startSeconds) || double.IsInfinity(startSeconds) ? 0 : Math.Max(0, startSeconds);
   double end = double.IsNaN(endSeconds) || double.IsInfinity(endSeconds) ? start : Math.Max(start, endSeconds);
   StartSeconds = start;
   EndSeconds = end;
   Text = text ?? "";
   StartCharIndex = Math.Max(0, startCharIndex);
   Length = Math.Max(0, length);
  }
  public LyricWord Clone() {
   return new LyricWord(StartSeconds, EndSeconds, Text, StartCharIndex, Length);
  }
 }
 public sealed class LyricLine {
  public double TimestampSeconds;
  public double EndSeconds;
  public string Text;
  public string Translation = "";
  public string Romanization = "";
  public string AgentId = "";
  public bool IsSecondaryAgent;
  public string BackgroundVocals = "";
  public List<LyricWord> Words = new List<LyricWord>();
  public bool HasWordTiming { get { return Words != null && Words.Count > 0; } }
  public LyricLine(double seconds, string text) { TimestampSeconds = seconds; Text = text ?? ""; }
  public LyricLine(double seconds, string text, string translation, string romanization) {
   TimestampSeconds = seconds;
   Text = text ?? "";
   Translation = translation ?? "";
   Romanization = romanization ?? "";
  }
  public LyricLine CloneWith(string text = null, string translation = null, string romanization = null, IList<LyricWord> words = null) {
   var copy = new LyricLine(
    TimestampSeconds,
    text != null ? text : Text,
    translation != null ? translation : Translation,
    romanization != null ? romanization : Romanization);
   copy.EndSeconds = EndSeconds;
   copy.AgentId = AgentId ?? "";
   copy.IsSecondaryAgent = IsSecondaryAgent;
   copy.BackgroundVocals = BackgroundVocals ?? "";
   IList<LyricWord> sourceWords = words != null ? words : (IList<LyricWord>)Words;
   if (sourceWords != null) {
    for (int i = 0; i < sourceWords.Count; i++) {
     if (sourceWords[i] != null) copy.Words.Add(sourceWords[i].Clone());
    }
   }
   return copy;
  }
 }
 public sealed class LyricDocument {
  public List<LyricLine> Lines = new List<LyricLine>();
  public string Source = "";
  public string ProviderId = "";
  public bool IsSynchronized;
  public bool HasDuetAgents;
  public bool IsNativeAppleCache;
  public bool AppliedSimplifiedReplacement;
  public bool RetimedFromNative;
  public double DocumentDurationSeconds;
  public bool IsWordSynchronized {
   get {
    if (!IsSynchronized || Lines == null) return false;
    for (int i = 0; i < Lines.Count; i++) {
     if (Lines[i] != null && Lines[i].HasWordTiming) return true;
    }
    return false;
   }
  }
 }
 public interface ILyricsProvider {
  Task<LyricDocument> GetAsync(TrackSnapshot track, CancellationToken cancellationToken);
 }
 public interface IMediaPlaybackController {
  bool SendMediaCommand(string command);
 }
}
