using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Xml;

namespace AMLyrics {
 public interface IOnlineLyricsSource : IDisposable {
  string ProviderId { get; }
  string DisplayName { get; }
  Task<LyricDocument> FetchBestAsync(TrackSnapshot track, CancellationToken cancellationToken);
 }

 public sealed class OnlineMatchCandidate {
  public string Title = "";
  public string Artist = "";
  public string Album = "";
  public double DurationSeconds;
  public bool IsInstrumental;
  public LyricDocument Document;
 }

 public static class OnlineMatchScorer {
  static readonly Regex TrailingParenRegex = new Regex(@"\s*[（(\[【][^()（）\[\]【】]{1,50}[)）\]】]\s*$");
  static readonly Regex TrailingDashSuffixRegex = new Regex(
   @"\s*[-–—]\s*(?:Single|EP|Radio\s+Edit|Explicit|Clean|Deluxe(?:\s+Edition)?|Bonus\s+Track(?:\s+Version)?|Remaster(?:ed)?(?:\s+\d{4})?|\d{4}\s+Remaster(?:ed)?|Original(?:\s+Mix|\s+Version)?|From\s+.+)$",
   RegexOptions.IgnoreCase);
  static readonly Regex LiveTagRegex = new Regex(@"(?:\blive\b|\bunplugged\b|现场|演唱會|演唱会)", RegexOptions.IgnoreCase);
  static readonly Regex RemixTagRegex = new Regex(@"(?:\bremix\b|\bdj\s*(?:ver|version|edit|mix)?\b|dj版|电音版)", RegexOptions.IgnoreCase);
  static readonly Regex InstrumentalTagRegex = new Regex(@"(?:\binstrumental\b|\bkaraoke\b|\boff\s*vocal\b|伴奏|纯音乐|純音樂)", RegexOptions.IgnoreCase);
  static readonly Regex AcousticTagRegex = new Regex(@"(?:\bacoustic\b|木吉他版)", RegexOptions.IgnoreCase);
  static readonly Regex ArtistSplitRegex = new Regex(
   @"(?:\s*(?:&|＆|,|，|/|、|;|；|×)\s*|\s+(?:feat\.?|ft\.?|featuring|with|x)\s+)",
   RegexOptions.IgnoreCase);

  public static string StripTrailingParenthetical(string value) {
   if (string.IsNullOrWhiteSpace(value)) return "";
   string current = value.Trim();
   for (int i = 0; i < 3; i++) {
    string next = TrailingParenRegex.Replace(current, "").Trim();
    if (next.Length == 0 || string.Equals(next, current, StringComparison.Ordinal)) break;
    current = next;
   }
   return current;
  }

  static bool HasDistinctTag(string text, Regex tagRegex) {
   return !string.IsNullOrEmpty(text) && tagRegex.IsMatch(text);
  }

  static bool HasDistinctVersionConflict(string candTitle, string targetTitle) {
   string c = LyricsMetadata.ChineseScript(candTitle ?? "", false);
   string t = LyricsMetadata.ChineseScript(targetTitle ?? "", false);
   if (HasDistinctTag(c, LiveTagRegex) != HasDistinctTag(t, LiveTagRegex)) return true;
   if (HasDistinctTag(c, RemixTagRegex) != HasDistinctTag(t, RemixTagRegex)) return true;
   if (HasDistinctTag(c, InstrumentalTagRegex) != HasDistinctTag(t, InstrumentalTagRegex)) return true;
   if (HasDistinctTag(c, AcousticTagRegex) != HasDistinctTag(t, AcousticTagRegex)) return true;
   return false;
  }

  public static string StripVersionSuffixes(string value) {
   if (string.IsNullOrWhiteSpace(value)) return "";
   string current = LyricsMetadata.ChineseScript(value.Trim(), false);
   for (int i = 0; i < 4; i++) {
    string before = current;

    Match dashMatch = TrailingDashSuffixRegex.Match(current);
    if (dashMatch.Success) {
     string candidate = current.Substring(0, dashMatch.Index).Trim();
     if (candidate.Length > 0) current = candidate;
    }

    Match parenMatch = TrailingParenRegex.Match(current);
    if (parenMatch.Success) {
     string suffix = parenMatch.Value;
     bool isDistinct = HasDistinctTag(suffix, LiveTagRegex) ||
                       HasDistinctTag(suffix, RemixTagRegex) ||
                       HasDistinctTag(suffix, InstrumentalTagRegex) ||
                       HasDistinctTag(suffix, AcousticTagRegex);
     if (!isDistinct) {
      string candidate = current.Substring(0, parenMatch.Index).Trim();
      if (candidate.Length > 0) current = candidate;
     }
    }

    if (string.Equals(current, before, StringComparison.Ordinal)) break;
   }
   return current;
  }

  static List<string> ExtractArtistTokens(string artist) {
   var tokens = new List<string>();
   if (string.IsNullOrWhiteSpace(artist)) return tokens;
   string sc = LyricsMetadata.ChineseScript(artist, false);
   string[] parts = ArtistSplitRegex.Split(sc);
   var seen = new HashSet<string>(StringComparer.Ordinal);
   for (int i = 0; i < parts.Length; i++) {
    string norm = LyricsMetadata.NormalizeArtist(parts[i]);
    if (norm.Length > 0 && seen.Add(norm)) {
     tokens.Add(norm);
    }
   }
   return tokens;
  }

  public static bool IsArtistMatch(string candArtist, string targetArtist) {
   string normTargetArtist = LyricsMetadata.NormalizeArtist(targetArtist);
   string normCandArtist = LyricsMetadata.NormalizeArtist(candArtist);
   if (normTargetArtist.Length == 0 || normCandArtist.Length == 0) {
    return false;
   }
   if (string.Equals(normCandArtist, normTargetArtist, StringComparison.Ordinal) ||
       string.Equals(LyricsMetadata.Normalize(candArtist), LyricsMetadata.Normalize(targetArtist), StringComparison.Ordinal)) {
    return true;
   }

   List<string> targetTokens = ExtractArtistTokens(targetArtist);
   List<string> candTokens = ExtractArtistTokens(candArtist);
   if (targetTokens.Count == 0 || candTokens.Count == 0) {
    return false;
   }

   var candSet = new HashSet<string>(candTokens, StringComparer.Ordinal);
   if (candSet.Contains(targetTokens[0])) {
    return true;
   }

   int intersection = 0;
   for (int i = 0; i < targetTokens.Count; i++) {
    if (candSet.Contains(targetTokens[i])) intersection++;
   }

   if (intersection > 0 && (intersection * 2 >= targetTokens.Count || intersection * 2 >= candTokens.Count)) {
    return true;
   }

   return false;
  }

  public static bool IsTrackMatch(
   string candTitle,
   string candArtist,
   double candDurationSeconds,
   LyricsMetadata target,
   out bool exactTitleMatch) {

   int matchTier;
   return IsTrackMatch(candTitle, candArtist, candDurationSeconds, target, false, out exactTitleMatch, out matchTier);
  }

  public static bool IsTrackMatch(
   string candTitle,
   string candArtist,
   double candDurationSeconds,
   LyricsMetadata target,
   bool allowMissingDuration,
   out bool exactTitleMatch,
   out int matchTier) {

   exactTitleMatch = false;
   matchTier = 2;
   if (target == null || string.IsNullOrWhiteSpace(target.Title) || string.IsNullOrWhiteSpace(target.Artist)) {
    return false;
   }

   bool hasTargetDuration = !double.IsNaN(target.Duration) && !double.IsInfinity(target.Duration) && target.Duration > 0;
   bool hasCandDuration = !double.IsNaN(candDurationSeconds) && !double.IsInfinity(candDurationSeconds) && candDurationSeconds > 0;
   if (!hasTargetDuration || !hasCandDuration) {
    if (!allowMissingDuration) return false;
    matchTier = 2;
   } else {
    double durationDelta = Math.Abs(candDurationSeconds - target.Duration);
    if (durationDelta <= 3.0) {
     matchTier = 1;
    } else if (durationDelta <= 6.0) {
     matchTier = 2;
    } else {
     return false;
    }
   }

   if (!IsArtistMatch(candArtist, target.Artist)) {
    return false;
   }

   string normTargetTitle = LyricsMetadata.Normalize(target.Title);
   string normCandTitle = LyricsMetadata.Normalize(candTitle);
   if (normTargetTitle.Length == 0 || normCandTitle.Length == 0) {
    return false;
   }
   if (string.Equals(normCandTitle, normTargetTitle, StringComparison.Ordinal)) {
    exactTitleMatch = true;
    return true;
   }

   if (HasDistinctVersionConflict(candTitle, target.Title)) {
    return false;
   }

   string strippedTarget = LyricsMetadata.Normalize(StripVersionSuffixes(target.Title));
   string strippedCand = LyricsMetadata.Normalize(StripVersionSuffixes(candTitle));
   if (strippedTarget.Length > 0 && strippedCand.Length > 0 && string.Equals(strippedCand, strippedTarget, StringComparison.Ordinal)) {
    exactTitleMatch = false;
    return true;
   }

   return false;
  }

  sealed class ScoredEntry {
   public OnlineMatchCandidate Candidate;
   public int MatchTier;
   public bool IsWordSynced;
   public bool IsSynced;
   public bool HasAux;
   public bool ExactTitle;
   public bool AlbumMatch;
   public double DurationDelta;
   public int NonEmptyLines;
  }

  static int CountNonEmptyLines(LyricDocument doc) {
   if (doc == null || doc.Lines == null) return 0;
   int count = 0;
   for (int i = 0; i < doc.Lines.Count; i++) {
    LyricLine line = doc.Lines[i];
    if (line != null && !string.IsNullOrWhiteSpace(line.Text)) count++;
   }
   return count;
  }

  static bool HasAuxTracks(LyricDocument doc) {
   if (doc == null || doc.Lines == null) return false;
   for (int i = 0; i < doc.Lines.Count; i++) {
    LyricLine line = doc.Lines[i];
    if (line == null) continue;
    if (!string.IsNullOrWhiteSpace(line.Translation) || !string.IsNullOrWhiteSpace(line.Romanization)) {
     return true;
    }
   }
   return false;
  }

  public static LyricDocument SelectBest(IEnumerable<OnlineMatchCandidate> candidates, LyricsMetadata target) {
   return SelectBest(candidates, target, false);
  }

  public static LyricDocument SelectBest(IEnumerable<OnlineMatchCandidate> candidates, LyricsMetadata target, bool allowMissingDuration) {
   if (candidates == null || target == null) return null;
   string normTargetAlbum = LyricsMetadata.Normalize(target.Album);
   var entries = new List<ScoredEntry>();

   foreach (OnlineMatchCandidate c in candidates) {
    if (c == null || c.IsInstrumental || c.Document == null || c.Document.Lines == null || c.Document.Lines.Count == 0) {
     continue;
    }
    bool exactTitle;
    int matchTier;
    if (!IsTrackMatch(c.Title, c.Artist, c.DurationSeconds, target, allowMissingDuration, out exactTitle, out matchTier)) {
     continue;
    }
    int nonEmptyLines = CountNonEmptyLines(c.Document);
    if (nonEmptyLines == 0) {
     continue;
    }

    bool isSynced = c.Document.IsSynchronized;
    bool isWordSynced = isSynced && c.Document.IsWordSynchronized;
    bool albumMatch = normTargetAlbum.Length > 0 && string.Equals(LyricsMetadata.Normalize(c.Album), normTargetAlbum, StringComparison.Ordinal);
    double durDelta = (c.DurationSeconds > 0 && target.Duration > 0) ? Math.Abs(c.DurationSeconds - target.Duration) : double.MaxValue;

    entries.Add(new ScoredEntry {
     Candidate = c,
     MatchTier = matchTier,
     IsWordSynced = isWordSynced,
     IsSynced = isSynced,
     HasAux = HasAuxTracks(c.Document),
     ExactTitle = exactTitle,
     AlbumMatch = albumMatch,
     DurationDelta = durDelta,
     NonEmptyLines = nonEmptyLines
    });
   }

   if (entries.Count == 0) return null;

   int bestSyncedLines = 0;
   for (int i = 0; i < entries.Count; i++) {
    if (entries[i].IsSynced && entries[i].NonEmptyLines > bestSyncedLines) {
     bestSyncedLines = entries[i].NonEmptyLines;
    }
   }

   int minSyncedLines = bestSyncedLines >= 4 ? Math.Max(4, bestSyncedLines / 4) : 1;
   var filtered = new List<ScoredEntry>();
   for (int i = 0; i < entries.Count; i++) {
    ScoredEntry e = entries[i];
    if (bestSyncedLines > 0) {
     if (!e.IsSynced || e.NonEmptyLines < minSyncedLines) continue;
    }
    filtered.Add(e);
   }

   if (filtered.Count == 0) return null;

   ScoredEntry best = filtered
    .OrderBy(e => e.MatchTier)
    .ThenByDescending(e => e.IsWordSynced)
    .ThenByDescending(e => e.IsSynced)
    .ThenByDescending(e => e.HasAux)
    .ThenByDescending(e => e.ExactTitle)
    .ThenByDescending(e => e.AlbumMatch)
    .ThenBy(e => e.DurationDelta)
    .ThenByDescending(e => e.NonEmptyLines)
    .First();

   return best.Candidate.Document;
  }
 }

 internal static class OnlineJsonHelper {
  public static Dictionary<string, object> DeserializeDict(string json) {
   if (string.IsNullOrWhiteSpace(json)) return null;
   var serializer = new JavaScriptSerializer { MaxJsonLength = 4 * 1024 * 1024 };
   return serializer.DeserializeObject(json) as Dictionary<string, object>;
  }

  public static Dictionary<string, object> GetDict(Dictionary<string, object> dict, string key) {
   if (dict == null) return null;
   object val;
   return dict.TryGetValue(key, out val) ? val as Dictionary<string, object> : null;
  }

  public static object[] GetArray(Dictionary<string, object> dict, string key) {
   if (dict == null) return null;
   object val;
   if (!dict.TryGetValue(key, out val)) return null;
   var arr = val as object[];
   if (arr != null) return arr;
   var list = val as System.Collections.ArrayList;
   return list != null ? list.ToArray() : null;
  }

  public static string GetString(Dictionary<string, object> dict, string key) {
   if (dict == null) return "";
   object val;
   if (!dict.TryGetValue(key, out val) || val == null) return "";
   return Convert.ToString(val, CultureInfo.InvariantCulture) ?? "";
  }

  public static long GetLong(Dictionary<string, object> dict, string key) {
   if (dict == null) return 0;
   object val;
   if (!dict.TryGetValue(key, out val) || val == null) return 0;
   try {
    return Convert.ToInt64(val, CultureInfo.InvariantCulture);
   } catch (Exception) {
    return 0;
   }
  }

  public static double GetDouble(Dictionary<string, object> dict, string key) {
   if (dict == null) return 0;
   object val;
   if (!dict.TryGetValue(key, out val) || val == null) return 0;
   try {
    return Convert.ToDouble(val, CultureInfo.InvariantCulture);
   } catch (Exception) {
    return 0;
   }
  }

  public static bool GetBool(Dictionary<string, object> dict, string key) {
   if (dict == null) return false;
   object val;
   if (!dict.TryGetValue(key, out val) || val == null) return false;
   try {
    return Convert.ToBoolean(val, CultureInfo.InvariantCulture);
   } catch (Exception) {
    return false;
   }
  }
 }

 public sealed class QqMusicLyricsProvider : IOnlineLyricsSource {
  sealed class QqSongHit {
   public long SongId;
   public string SongMid = "";
   public string Title = "";
   public string Artist = "";
   public string Album = "";
   public double DurationSeconds;
   public bool ExactTitle;
   public bool AlbumMatch;
   public int MatchTier;
  }

  readonly HttpClient client;

  public string ProviderId { get { return "qq"; } }
  public string DisplayName { get { return "QQ 音乐"; } }

  public QqMusicLyricsProvider()
   : this(new HttpClientHandler {
    AllowAutoRedirect = false,
    UseCookies = false,
    UseDefaultCredentials = false,
    AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
   }, true) {
  }

  public QqMusicLyricsProvider(HttpMessageHandler handler)
   : this(handler, true) {
  }

  internal QqMusicLyricsProvider(HttpMessageHandler handler, bool disposeHandler) {
   ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
   client = new HttpClient(handler, disposeHandler) {
    Timeout = TimeSpan.FromSeconds(10),
    MaxResponseContentBufferSize = 4 * 1024 * 1024
   };
   client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36");
  }

  async Task<string> GetStringAsync(string url, string referer, CancellationToken token) {
   using (var req = new HttpRequestMessage(HttpMethod.Get, url)) {
    if (!string.IsNullOrEmpty(referer)) {
     req.Headers.Referrer = new Uri(referer);
    }
    using (HttpResponseMessage resp = await client.SendAsync(req, token).ConfigureAwait(false)) {
     if (resp.StatusCode == HttpStatusCode.NotFound) return null;
     if (!resp.IsSuccessStatusCode) return null;
     return await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
    }
   }
  }

  async Task<string> PostJsonAsync(string url, string jsonBody, string referer, CancellationToken token) {
   using (var req = new HttpRequestMessage(HttpMethod.Post, url)) {
    if (!string.IsNullOrEmpty(referer)) {
     req.Headers.Referrer = new Uri(referer);
    }
    req.Content = new StringContent(jsonBody ?? "{}", Encoding.UTF8, "application/json");
    using (HttpResponseMessage resp = await client.SendAsync(req, token).ConfigureAwait(false)) {
     if (resp.StatusCode == HttpStatusCode.NotFound) return null;
     if (!resp.IsSuccessStatusCode) return null;
     return await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
    }
   }
  }

  static List<QqSongHit> ParseSongHitsFromJson(string json, LyricsMetadata metadata) {
   if (string.IsNullOrWhiteSpace(json)) return new List<QqSongHit>();

   // Strip JSONP wrapper if QQ returns callback(...)
   string trimmed = json.Trim();
   if (!trimmed.StartsWith("{", StringComparison.Ordinal)) {
    int firstBrace = trimmed.IndexOf('{');
    int lastBrace = trimmed.LastIndexOf('}');
    if (firstBrace >= 0 && lastBrace > firstBrace) {
     trimmed = trimmed.Substring(firstBrace, lastBrace - firstBrace + 1);
    }
   }

   Dictionary<string, object> root;
   try {
    root = OnlineJsonHelper.DeserializeDict(trimmed);
   } catch (Exception) {
    return new List<QqSongHit>();
   }
   if (root == null) return new List<QqSongHit>();

   object[] list = null;
   Dictionary<string, object> req0 = OnlineJsonHelper.GetDict(root, "req_0");
   if (req0 != null) {
    Dictionary<string, object> req0Data = OnlineJsonHelper.GetDict(req0, "data");
    Dictionary<string, object> body = OnlineJsonHelper.GetDict(req0Data, "body");
    Dictionary<string, object> songObj = OnlineJsonHelper.GetDict(body, "song");
    if (songObj != null) list = OnlineJsonHelper.GetArray(songObj, "list");
   }
   if (list == null) {
    Dictionary<string, object> data = OnlineJsonHelper.GetDict(root, "data");
    if (data != null) {
     Dictionary<string, object> songObj = OnlineJsonHelper.GetDict(data, "song");
     if (songObj != null) list = OnlineJsonHelper.GetArray(songObj, "list");
    }
   }
   if (list == null) {
    Dictionary<string, object> req = OnlineJsonHelper.GetDict(root, "req");
    Dictionary<string, object> reqData = OnlineJsonHelper.GetDict(req, "data");
    Dictionary<string, object> body = OnlineJsonHelper.GetDict(reqData, "body");
    Dictionary<string, object> songObj = OnlineJsonHelper.GetDict(body, "song");
    if (songObj != null) list = OnlineJsonHelper.GetArray(songObj, "list");
   }
   if (list == null || list.Length == 0) return new List<QqSongHit>();

   string normTargetAlbum = LyricsMetadata.Normalize(metadata.Album);
   var hits = new List<QqSongHit>();
   for (int i = 0; i < list.Length; i++) {
    var item = list[i] as Dictionary<string, object>;
    if (item == null) continue;
    string title = OnlineJsonHelper.GetString(item, "songname");
    if (title.Length == 0) title = OnlineJsonHelper.GetString(item, "name");
    if (title.Length == 0) title = OnlineJsonHelper.GetString(item, "title");

    var singerNames = new List<string>();
    object[] singers = OnlineJsonHelper.GetArray(item, "singer");
    if (singers != null) {
     for (int s = 0; s < singers.Length; s++) {
      var sDict = singers[s] as Dictionary<string, object>;
      string sName = OnlineJsonHelper.GetString(sDict, "name");
      if (sName.Length > 0) singerNames.Add(sName);
     }
    }
    string artist = string.Join(" / ", singerNames);

    string album = OnlineJsonHelper.GetString(item, "albumname");
    if (album.Length == 0) {
     Dictionary<string, object> albumObj = OnlineJsonHelper.GetDict(item, "album");
     album = OnlineJsonHelper.GetString(albumObj, "name");
    }

    double duration = OnlineJsonHelper.GetDouble(item, "interval");
    if (duration <= 0) {
     double altDur = OnlineJsonHelper.GetDouble(item, "duration");
     duration = altDur > 1000 ? altDur / 1000.0 : altDur;
    }

    bool exactTitle;
    int matchTier;
    if (!OnlineMatchScorer.IsTrackMatch(title, artist, duration, metadata, false, out exactTitle, out matchTier)) {
     continue;
    }

    long songId = OnlineJsonHelper.GetLong(item, "songid");
    if (songId <= 0) songId = OnlineJsonHelper.GetLong(item, "id");
    string songMid = OnlineJsonHelper.GetString(item, "songmid");
    if (songMid.Length == 0) songMid = OnlineJsonHelper.GetString(item, "mid");
    if (songId <= 0 && songMid.Length == 0) continue;

    bool albumMatch = normTargetAlbum.Length > 0 && string.Equals(LyricsMetadata.Normalize(album), normTargetAlbum, StringComparison.Ordinal);
    hits.Add(new QqSongHit {
     SongId = songId,
     SongMid = songMid,
     Title = title,
     Artist = artist,
     Album = album,
     DurationSeconds = duration,
     ExactTitle = exactTitle,
     AlbumMatch = albumMatch,
     MatchTier = matchTier
    });
   }

   return hits
    .OrderBy(h => h.MatchTier)
    .ThenByDescending(h => h.ExactTitle)
    .ThenByDescending(h => h.AlbumMatch)
    .ThenBy(h => Math.Abs(h.DurationSeconds - metadata.Duration))
    .Take(3)
    .ToList();
  }

  async Task<List<QqSongHit>> SearchSongsAsync(LyricsMetadata metadata, string queryTitle, string queryArtist, CancellationToken token) {
   string q = (queryTitle + " " + queryArtist).Trim();

   // Primary: QQ Music desktop musicu.fcg search API
   try {
    var payload = new Dictionary<string, object> {
     { "comm", new Dictionary<string, object> { { "ct", "19" }, { "cv", "1859" }, { "uin", "0" } } },
     { "req_0", new Dictionary<string, object> {
      { "method", "DoSearchForQQMusicDesktop" },
      { "module", "music.search.SearchCgiService" },
      { "param", new Dictionary<string, object> {
       { "grp", 1 },
       { "num_per_page", 10 },
       { "page_num", 1 },
       { "query", q },
       { "search_type", 0 }
      } }
     } }
    };
    string body = new JavaScriptSerializer().Serialize(payload);
    string musicuJson = await PostJsonAsync("https://u.y.qq.com/cgi-bin/musicu.fcg", body, "https://y.qq.com/", token).ConfigureAwait(false);
    List<QqSongHit> musicuHits = ParseSongHitsFromJson(musicuJson, metadata);
    if (musicuHits.Count > 0) {
     return musicuHits;
    }
   } catch (OperationCanceledException) {
    throw;
   } catch (Exception) {
   }

   // Fallback: legacy client_search_cp endpoint
   string url = "https://c.y.qq.com/soso/fcgi-bin/client_search_cp?ct=24&qqmusic_ver=1298&remoteplace=txt.yqq.song&searchid=0&aggr=1&cr=1&catZhida=1&lossless=0&flag_qc=0&p=1&n=8&w=" +
    Uri.EscapeDataString(q) + "&format=json";
   string json = await GetStringAsync(url, "https://y.qq.com/", token).ConfigureAwait(false);
   return ParseSongHitsFromJson(json, metadata);
  }

  static void ExtractQrcXmlFields(string payload, out string mainContent, out string transContent, out string romaContent) {
   mainContent = "";
   transContent = "";
   romaContent = "";
   if (string.IsNullOrWhiteSpace(payload)) return;

   string trimmed = payload.Trim();
   if (trimmed.StartsWith("{", StringComparison.Ordinal)) {
    Dictionary<string, object> dict = OnlineJsonHelper.DeserializeDict(trimmed);
    if (dict != null) {
     mainContent = TryDecodeBase64IfNeeded(OnlineJsonHelper.GetString(dict, "lyric"));
     transContent = TryDecodeBase64IfNeeded(OnlineJsonHelper.GetString(dict, "trans"));
     romaContent = TryDecodeBase64IfNeeded(OnlineJsonHelper.GetString(dict, "roma"));
    }
    return;
   }

   try {
    var xmlDoc = new XmlDocument { XmlResolver = null };
    var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
    using (var sr = new StringReader(trimmed))
    using (var xr = XmlReader.Create(sr, settings)) {
     xmlDoc.Load(xr);
    }
    mainContent = ReadXmlTagText(xmlDoc, "content");
    transContent = ReadXmlTagText(xmlDoc, "contentts");
    romaContent = ReadXmlTagText(xmlDoc, "contentroma");
    return;
   } catch (XmlException) {
   }

   mainContent = ExtractTagRegex(trimmed, "content");
   transContent = ExtractTagRegex(trimmed, "contentts");
   romaContent = ExtractTagRegex(trimmed, "contentroma");
  }

  static string ReadXmlTagText(XmlDocument xmlDoc, string tagName) {
   XmlNodeList nodes = xmlDoc.GetElementsByTagName(tagName);
   if (nodes != null && nodes.Count > 0 && nodes[0] != null) {
    return (nodes[0].InnerText ?? "").Trim();
   }
   return "";
  }

  static string ExtractTagRegex(string xml, string tagName) {
   Match m = Regex.Match(xml, "<" + tagName + @"(?:\s[^>]*)?>\s*(?:<!\[CDATA\[([\s\S]*?)\]\]>|([\s\S]*?))\s*</" + tagName + ">", RegexOptions.IgnoreCase);
   if (!m.Success) return "";
   string cdata = m.Groups[1].Value;
   string inner = m.Groups[2].Value;
   return (!string.IsNullOrEmpty(cdata) ? cdata : inner).Trim();
  }

  static string TryDecodeBase64IfNeeded(string raw) {
   if (string.IsNullOrWhiteSpace(raw)) return "";
   string trimmed = raw.Trim();
   if (trimmed.IndexOf('[') >= 0 || trimmed.IndexOf('<') >= 0 || QrcParser.LooksLikeHexPayload(trimmed)) {
    return trimmed;
   }
   if ((trimmed.Length % 4) == 0) {
    try {
     byte[] bytes = Convert.FromBase64String(trimmed);
     string decoded = Encoding.UTF8.GetString(bytes);
     if (!string.IsNullOrWhiteSpace(decoded) && (decoded.IndexOf('[') >= 0 || decoded.IndexOf('<') >= 0 || decoded.IndexOf('\n') >= 0)) {
      return decoded;
     }
    } catch (FormatException) {
    }
   }
   return trimmed;
  }

  async Task<LyricDocument> FetchSongLyricsAsync(QqSongHit hit, CancellationToken token) {
   LyricDocument qrcDoc = null;
   if (hit.SongId > 0) {
    string qrcUrl = "https://c.y.qq.com/qqmusic/fcgi-bin/lyric_download.fcg?version=15&miniversion=82&lrctype=4&musicid=" +
     hit.SongId.ToString(CultureInfo.InvariantCulture);
    string qrcResp = await GetStringAsync(qrcUrl, "https://y.qq.com/", token).ConfigureAwait(false);
    if (!string.IsNullOrWhiteSpace(qrcResp)) {
     string qrcMain, qrcTrans, qrcRoma;
     ExtractQrcXmlFields(qrcResp, out qrcMain, out qrcTrans, out qrcRoma);
     if (!string.IsNullOrWhiteSpace(qrcMain)) {
      try {
       qrcDoc = QrcParser.Parse(qrcMain, "", qrcTrans, qrcRoma);
      } catch (Exception ex) {
       if (ex is OperationCanceledException) throw;
       qrcDoc = null;
      }
     }
    }
   }

   if (qrcDoc != null && qrcDoc.IsSynchronized && qrcDoc.IsWordSynchronized) {
    qrcDoc.ProviderId = ProviderId;
    return qrcDoc;
   }

   LyricDocument lrcDoc = null;
   if (!string.IsNullOrEmpty(hit.SongMid)) {
    string lrcUrl = "https://c.y.qq.com/lyric/fcgi-bin/fcg_query_lyric_new.fcg?songmid=" +
     Uri.EscapeDataString(hit.SongMid) + "&format=json&nobase64=1";
    string lrcResp = await GetStringAsync(lrcUrl, "https://y.qq.com/", token).ConfigureAwait(false);
    if (!string.IsNullOrWhiteSpace(lrcResp)) {
     Dictionary<string, object> dict = OnlineJsonHelper.DeserializeDict(lrcResp);
     if (dict != null) {
      string mainLrc = TryDecodeBase64IfNeeded(OnlineJsonHelper.GetString(dict, "lyric"));
      string transLrc = TryDecodeBase64IfNeeded(OnlineJsonHelper.GetString(dict, "trans"));
      if (!string.IsNullOrWhiteSpace(mainLrc)) {
       lrcDoc = LrcParser.Parse(mainLrc, "");
       if (!string.IsNullOrWhiteSpace(transLrc)) {
        WordLyricsParsers.MergeAuxiliaryLines(lrcDoc, LrcParser.Parse(transLrc, ""), null, 0.35);
       }
      }
     }
    }
   }

   if (qrcDoc != null && qrcDoc.IsSynchronized && qrcDoc.Lines.Count > 0) {
    qrcDoc.ProviderId = ProviderId;
    return qrcDoc;
   }
   if (lrcDoc != null && lrcDoc.Lines.Count > 0) {
    lrcDoc.ProviderId = ProviderId;
    return lrcDoc;
   }
   return qrcDoc;
  }

  public async Task<LyricDocument> FetchBestAsync(TrackSnapshot track, CancellationToken cancellationToken) {
   cancellationToken.ThrowIfCancellationRequested();
   if (track == null) return null;
   LyricsMetadata metadata = LyricsMetadata.FromTrack(track);
   if (metadata.Title.Length == 0 || metadata.Artist.Length == 0 || metadata.Duration <= 0) return null;

   List<QqSongHit> hits = await SearchSongsAsync(metadata, metadata.Title, metadata.Artist, cancellationToken).ConfigureAwait(false);
   if (hits.Count == 0) {
    string tradTitle = LyricsMetadata.ChineseScript(metadata.Title, true);
    string tradArtist = LyricsMetadata.ChineseScript(metadata.Artist, true);
    if (!string.Equals(tradTitle, metadata.Title, StringComparison.Ordinal) ||
        !string.Equals(tradArtist, metadata.Artist, StringComparison.Ordinal)) {
     hits = await SearchSongsAsync(metadata, tradTitle, tradArtist, cancellationToken).ConfigureAwait(false);
    }
   }
   if (hits.Count == 0) return null;

   var fetchTasks = new Task<LyricDocument>[hits.Count];
   for (int i = 0; i < hits.Count; i++) {
    fetchTasks[i] = FetchSongLyricsAsync(hits[i], cancellationToken);
   }
   LyricDocument[] docs = await Task.WhenAll(fetchTasks).ConfigureAwait(false);
   var candidates = new List<OnlineMatchCandidate>();
   for (int i = 0; i < hits.Count; i++) {
    LyricDocument doc = docs[i];
    if (doc != null && doc.Lines != null && doc.Lines.Count > 0) {
     candidates.Add(new OnlineMatchCandidate {
      Title = hits[i].Title,
      Artist = hits[i].Artist,
      Album = hits[i].Album,
      DurationSeconds = hits[i].DurationSeconds,
      Document = doc
     });
    }
   }

   LyricDocument best = OnlineMatchScorer.SelectBest(candidates, metadata);
   if (best != null) best.ProviderId = ProviderId;
   return best;
  }

  public void Dispose() {
   client.Dispose();
  }
 }

 public sealed class NetEaseLyricsProvider : IOnlineLyricsSource {
  sealed class NetEaseSongHit {
   public long Id;
   public string Title = "";
   public string Artist = "";
   public string Album = "";
   public double DurationSeconds;
   public bool ExactTitle;
   public bool AlbumMatch;
   public int MatchTier;
  }

  readonly HttpClient client;

  public string ProviderId { get { return "netease"; } }
  public string DisplayName { get { return "网易云音乐"; } }

  public NetEaseLyricsProvider()
   : this(new HttpClientHandler {
    AllowAutoRedirect = false,
    UseCookies = false,
    UseDefaultCredentials = false,
    AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
   }, true) {
  }

  public NetEaseLyricsProvider(HttpMessageHandler handler)
   : this(handler, true) {
  }

  internal NetEaseLyricsProvider(HttpMessageHandler handler, bool disposeHandler) {
   ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
   client = new HttpClient(handler, disposeHandler) {
    Timeout = TimeSpan.FromSeconds(10),
    MaxResponseContentBufferSize = 4 * 1024 * 1024
   };
   client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36");
  }

  async Task<string> GetStringAsync(string url, CancellationToken token) {
   using (var req = new HttpRequestMessage(HttpMethod.Get, url)) {
    req.Headers.Referrer = new Uri("https://music.163.com/");
    req.Headers.TryAddWithoutValidation("Cookie", "os=pc; appver=2.9.7");
    using (HttpResponseMessage resp = await client.SendAsync(req, token).ConfigureAwait(false)) {
     if (resp.StatusCode == HttpStatusCode.NotFound) return null;
     if (!resp.IsSuccessStatusCode) return null;
     return await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
    }
   }
  }

  static List<NetEaseSongHit> ParseSongHitsFromJson(string json, LyricsMetadata metadata) {
   if (string.IsNullOrWhiteSpace(json)) return new List<NetEaseSongHit>();

   Dictionary<string, object> root;
   try {
    root = OnlineJsonHelper.DeserializeDict(json);
   } catch (Exception) {
    return new List<NetEaseSongHit>();
   }
   Dictionary<string, object> result = OnlineJsonHelper.GetDict(root, "result");
   object[] songs = OnlineJsonHelper.GetArray(result, "songs");
   if (songs == null || songs.Length == 0) return new List<NetEaseSongHit>();

   string normTargetAlbum = LyricsMetadata.Normalize(metadata.Album);
   var hits = new List<NetEaseSongHit>();
   for (int i = 0; i < songs.Length; i++) {
    var song = songs[i] as Dictionary<string, object>;
    if (song == null) continue;
    long id = OnlineJsonHelper.GetLong(song, "id");
    if (id <= 0) continue;

    string title = OnlineJsonHelper.GetString(song, "name");
    object[] artistsArr = OnlineJsonHelper.GetArray(song, "artists") ?? OnlineJsonHelper.GetArray(song, "ar");
    var artistNames = new List<string>();
    if (artistsArr != null) {
     for (int a = 0; a < artistsArr.Length; a++) {
      var aDict = artistsArr[a] as Dictionary<string, object>;
      string aName = OnlineJsonHelper.GetString(aDict, "name");
      if (aName.Length > 0) artistNames.Add(aName);
     }
    }
    string artist = string.Join(" / ", artistNames);

    Dictionary<string, object> albumObj = OnlineJsonHelper.GetDict(song, "album") ?? OnlineJsonHelper.GetDict(song, "al");
    string album = OnlineJsonHelper.GetString(albumObj, "name");

    double rawDur = OnlineJsonHelper.GetDouble(song, "duration");
    if (rawDur <= 0) rawDur = OnlineJsonHelper.GetDouble(song, "dt");
    double duration = rawDur > 1000 ? rawDur / 1000.0 : rawDur;

    bool exactTitle;
    int matchTier;
    if (!OnlineMatchScorer.IsTrackMatch(title, artist, duration, metadata, false, out exactTitle, out matchTier)) {
     continue;
    }

    bool albumMatch = normTargetAlbum.Length > 0 && string.Equals(LyricsMetadata.Normalize(album), normTargetAlbum, StringComparison.Ordinal);
    hits.Add(new NetEaseSongHit {
     Id = id,
     Title = title,
     Artist = artist,
     Album = album,
     DurationSeconds = duration,
     ExactTitle = exactTitle,
     AlbumMatch = albumMatch,
     MatchTier = matchTier
    });
   }

   return hits
    .OrderBy(h => h.MatchTier)
    .ThenByDescending(h => h.ExactTitle)
    .ThenByDescending(h => h.AlbumMatch)
    .ThenBy(h => Math.Abs(h.DurationSeconds - metadata.Duration))
    .Take(3)
    .ToList();
  }

  async Task<List<NetEaseSongHit>> SearchSongsAsync(LyricsMetadata metadata, string queryTitle, string queryArtist, CancellationToken token) {
   string q = (queryTitle + " " + queryArtist).Trim();
   string cloudUrl = "https://music.163.com/api/cloudsearch/pc?s=" + Uri.EscapeDataString(q) + "&type=1&offset=0&limit=10";
   try {
    string cloudJson = await GetStringAsync(cloudUrl, token).ConfigureAwait(false);
    List<NetEaseSongHit> cloudHits = ParseSongHitsFromJson(cloudJson, metadata);
    if (cloudHits.Count > 0) {
     return cloudHits;
    }
   } catch (OperationCanceledException) {
    throw;
   } catch (Exception) {
   }

   string fallbackUrl = "https://music.163.com/api/search/get/web?s=" + Uri.EscapeDataString(q) + "&type=1&offset=0&total=true&limit=10";
   string json = await GetStringAsync(fallbackUrl, token).ConfigureAwait(false);
   return ParseSongHitsFromJson(json, metadata);
  }

  async Task<LyricDocument> FetchSongLyricsAsync(NetEaseSongHit hit, CancellationToken token) {
   string url = "https://music.163.com/api/song/lyric?id=" +
    hit.Id.ToString(CultureInfo.InvariantCulture) + "&lv=1&kv=1&tv=1&rv=1&yv=1";
   string json = await GetStringAsync(url, token).ConfigureAwait(false);
   if (string.IsNullOrWhiteSpace(json)) return null;

   Dictionary<string, object> root = OnlineJsonHelper.DeserializeDict(json);
   if (root == null) return null;
   if (OnlineJsonHelper.GetBool(root, "nolyric")) return null;

   string yrcText = OnlineJsonHelper.GetString(OnlineJsonHelper.GetDict(root, "yrc"), "lyric");
   string lrcText = OnlineJsonHelper.GetString(OnlineJsonHelper.GetDict(root, "lrc"), "lyric");
   string transText = OnlineJsonHelper.GetString(OnlineJsonHelper.GetDict(root, "tlyric"), "lyric");
   string romaText = OnlineJsonHelper.GetString(OnlineJsonHelper.GetDict(root, "romalrc"), "lyric");

   if (!string.IsNullOrWhiteSpace(yrcText)) {
    LyricDocument yrcDoc = YrcParser.Parse(yrcText, "", transText, romaText);
    if (yrcDoc != null && yrcDoc.IsSynchronized && yrcDoc.Lines.Count > 0) {
     yrcDoc.ProviderId = ProviderId;
     return yrcDoc;
    }
   }

   if (!string.IsNullOrWhiteSpace(lrcText)) {
    LyricDocument lrcDoc = LrcParser.Parse(lrcText, "");
    if (lrcDoc != null && lrcDoc.Lines.Count > 0) {
     LyricDocument transDoc = string.IsNullOrWhiteSpace(transText) ? null : LrcParser.Parse(transText, "");
     LyricDocument romDoc = string.IsNullOrWhiteSpace(romaText) ? null : LrcParser.Parse(romaText, "");
     WordLyricsParsers.MergeAuxiliaryLines(lrcDoc, transDoc, romDoc, 0.35);
     lrcDoc.ProviderId = ProviderId;
     return lrcDoc;
    }
   }

   return null;
  }

  public async Task<LyricDocument> FetchBestAsync(TrackSnapshot track, CancellationToken cancellationToken) {
   cancellationToken.ThrowIfCancellationRequested();
   if (track == null) return null;
   LyricsMetadata metadata = LyricsMetadata.FromTrack(track);
   if (metadata.Title.Length == 0 || metadata.Artist.Length == 0 || metadata.Duration <= 0) return null;

   List<NetEaseSongHit> hits = await SearchSongsAsync(metadata, metadata.Title, metadata.Artist, cancellationToken).ConfigureAwait(false);
   if (hits.Count == 0) {
    string tradTitle = LyricsMetadata.ChineseScript(metadata.Title, true);
    string tradArtist = LyricsMetadata.ChineseScript(metadata.Artist, true);
    if (!string.Equals(tradTitle, metadata.Title, StringComparison.Ordinal) ||
        !string.Equals(tradArtist, metadata.Artist, StringComparison.Ordinal)) {
     hits = await SearchSongsAsync(metadata, tradTitle, tradArtist, cancellationToken).ConfigureAwait(false);
    }
   }
   if (hits.Count == 0) return null;

   var fetchTasks = new Task<LyricDocument>[hits.Count];
   for (int i = 0; i < hits.Count; i++) {
    fetchTasks[i] = FetchSongLyricsAsync(hits[i], cancellationToken);
   }
   LyricDocument[] docs = await Task.WhenAll(fetchTasks).ConfigureAwait(false);
   var candidates = new List<OnlineMatchCandidate>();
   for (int i = 0; i < hits.Count; i++) {
    LyricDocument doc = docs[i];
    if (doc != null && doc.Lines != null && doc.Lines.Count > 0) {
     candidates.Add(new OnlineMatchCandidate {
      Title = hits[i].Title,
      Artist = hits[i].Artist,
      Album = hits[i].Album,
      DurationSeconds = hits[i].DurationSeconds,
      Document = doc
     });
    }
   }

   LyricDocument best = OnlineMatchScorer.SelectBest(candidates, metadata);
   if (best != null) best.ProviderId = ProviderId;
   return best;
  }

  public void Dispose() {
   client.Dispose();
  }
 }

 public sealed class LrclibOnlineSourceAdapter : IOnlineLyricsSource {
  readonly LrclibLyricsProvider provider;
  readonly bool ownsProvider;

  public string ProviderId { get { return "lrclib"; } }
  public string DisplayName { get { return "LRCLIB"; } }
  public LrclibLyricsProvider Provider { get { return provider; } }

  public LrclibOnlineSourceAdapter() : this(new LrclibLyricsProvider(), true) { }

  public LrclibOnlineSourceAdapter(LrclibLyricsProvider provider, bool ownsProvider = false) {
   if (provider == null) throw new ArgumentNullException("provider");
   this.provider = provider;
   this.ownsProvider = ownsProvider;
  }

  public async Task<LyricDocument> FetchBestAsync(TrackSnapshot track, CancellationToken cancellationToken) {
   LyricDocument doc = await provider.GetAsync(track, cancellationToken).ConfigureAwait(false);
   if (doc != null) doc.ProviderId = ProviderId;
   return doc;
  }

  internal async Task<List<LrclibCandidateDocument>> FetchCandidatesAsync(TrackSnapshot track, CancellationToken cancellationToken) {
   var candidates = await provider.FetchCandidatesAsync(track, cancellationToken).ConfigureAwait(false);
   for (int i = 0; i < candidates.Count; i++) {
    if (candidates[i].Document != null) candidates[i].Document.ProviderId = ProviderId;
   }
   return candidates;
  }

  public void Dispose() {
   if (ownsProvider) provider.Dispose();
  }
 }

 public sealed class MultiSourceCandidateState {
  public int CurrentIndex;
  public int TotalCount;
  public string CurrentProviderId = "";
  public bool HasSearchedAll;
 }

 public sealed class MultiSourceLyricsProvider : ILyricsProvider, IDisposable {
  sealed class SourceCandidate {
   public string ProviderId = "";
   public string DisplayName = "";
   public int RecordId;
   public LyricDocument Document;
  }

  sealed class CachedEntry {
   public LyricDocument Document;
   public DateTime Expires;
   public List<SourceCandidate> Candidates = new List<SourceCandidate>();
   public int SelectedIndex;
   public bool HasSearchedAll;
  }

  const int MaxCacheEntries = 12;
  const int MaxPreferredSourceEntries = 128;

  readonly object sourcesGate = new object();
  readonly List<IOnlineLyricsSource> sources;
  readonly bool useLazyDefaultSources;
  bool defaultSourcesInitialized;
  bool disposed;
  HttpClientHandler sharedHttpHandler;
  LrclibLyricsProvider lazyLrclibProvider;
  readonly TimeSpan perSourceTimeout;
  readonly bool enableFastFirst;
  readonly AppleMusicCacheLyricsProvider appleCacheProvider;
  readonly bool ownsAppleCacheProvider;
  readonly object gate = new object();
  readonly Dictionary<string, CachedEntry> cache = new Dictionary<string, CachedEntry>(StringComparer.Ordinal);
  readonly LinkedList<string> cacheLru = new LinkedList<string>();
  readonly Dictionary<string, LinkedListNode<string>> cacheNodes = new Dictionary<string, LinkedListNode<string>>(StringComparer.Ordinal);
  readonly Dictionary<string, string> preferredSources = new Dictionary<string, string>(StringComparer.Ordinal);
  readonly LinkedList<string> preferredSourceOrder = new LinkedList<string>();
  readonly Dictionary<string, LinkedListNode<string>> preferredSourceNodes = new Dictionary<string, LinkedListNode<string>>(StringComparer.Ordinal);

  void SetPreferredSourceLocked(string trackKey, string providerId) {
   preferredSources[trackKey] = providerId;
   LinkedListNode<string> node;
   if (preferredSourceNodes.TryGetValue(trackKey, out node)) {
    if (!ReferenceEquals(node, preferredSourceOrder.First)) {
     preferredSourceOrder.Remove(node);
     preferredSourceOrder.AddFirst(node);
    }
   } else {
    node = preferredSourceOrder.AddFirst(trackKey);
    preferredSourceNodes[trackKey] = node;
   }
   while (preferredSources.Count > MaxPreferredSourceEntries && preferredSourceOrder.Last != null) {
    string oldestKey = preferredSourceOrder.Last.Value;
    preferredSourceOrder.RemoveLast();
    preferredSourceNodes.Remove(oldestKey);
    preferredSources.Remove(oldestKey);
   }
  }

  void RemovePreferredSourceLocked(string trackKey) {
   preferredSources.Remove(trackKey);
   LinkedListNode<string> node;
   if (preferredSourceNodes.TryGetValue(trackKey, out node)) {
    preferredSourceOrder.Remove(node);
    preferredSourceNodes.Remove(trackKey);
   }
  }

  void ClearPreferredSourcesLocked() {
   preferredSources.Clear();
   preferredSourceOrder.Clear();
   preferredSourceNodes.Clear();
  }

  void TouchCacheLocked(string key) {
   LinkedListNode<string> node;
   if (cacheNodes.TryGetValue(key, out node)) {
    if (!ReferenceEquals(node, cacheLru.First)) {
     cacheLru.Remove(node);
     cacheLru.AddFirst(node);
    }
   } else {
    node = cacheLru.AddFirst(key);
    cacheNodes[key] = node;
   }
  }

  void PutCacheLocked(string key, CachedEntry entry) {
   cache[key] = entry;
   TouchCacheLocked(key);
   while (cache.Count > MaxCacheEntries && cacheLru.Last != null) {
    string oldestKey = cacheLru.Last.Value;
    cacheLru.RemoveLast();
    cacheNodes.Remove(oldestKey);
    cache.Remove(oldestKey);
   }
  }

  void RemoveCacheLocked(string key) {
   cache.Remove(key);
   LinkedListNode<string> node;
   if (cacheNodes.TryGetValue(key, out node)) {
    cacheLru.Remove(node);
    cacheNodes.Remove(key);
   }
  }

  public event Action<TrackSnapshot, LyricDocument> NativeCacheArrived;

  public AppleMusicCacheLyricsProvider AppleCacheProvider { get { return appleCacheProvider; } }

  public LrclibLyricsProvider LrclibProvider {
   get {
    lock (sourcesGate) {
     for (int i = 0; i < sources.Count; i++) {
      var adapter = sources[i] as LrclibOnlineSourceAdapter;
      if (adapter != null) return adapter.Provider;
     }
     if (useLazyDefaultSources && !disposed) {
      if (lazyLrclibProvider == null) {
       lazyLrclibProvider = new LrclibLyricsProvider(EnsureSharedHttpHandler, false);
      }
      return lazyLrclibProvider;
     }
     return null;
    }
   }
  }

  LrclibLyricsProvider GetExistingLrclibProvider() {
   lock (sourcesGate) {
    for (int i = 0; i < sources.Count; i++) {
     var adapter = sources[i] as LrclibOnlineSourceAdapter;
     if (adapter != null) return adapter.Provider;
    }
    return lazyLrclibProvider;
   }
  }

  bool HasPotentialOnlineSources {
   get {
    lock (sourcesGate) {
     return sources.Count > 0 || (useLazyDefaultSources && !disposed);
    }
   }
  }

  HttpMessageHandler EnsureSharedHttpHandler() {
   lock (sourcesGate) {
    if (disposed) throw new ObjectDisposedException("MultiSourceLyricsProvider");
    if (sharedHttpHandler == null) {
     sharedHttpHandler = new HttpClientHandler {
      AllowAutoRedirect = true,
      UseCookies = false,
      UseDefaultCredentials = false,
      AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
     };
    }
    return sharedHttpHandler;
   }
  }

  List<IOnlineLyricsSource> EnsureSourcesInitialized() {
   lock (sourcesGate) {
    if (useLazyDefaultSources && !defaultSourcesInitialized && !disposed) {
     HttpMessageHandler handler = EnsureSharedHttpHandler();
     LrclibLyricsProvider lrclib = lazyLrclibProvider;
     if (lrclib == null) {
      lrclib = new LrclibLyricsProvider(EnsureSharedHttpHandler, false);
      lazyLrclibProvider = lrclib;
     }
     sources.Add(new AmllTtmlLyricsProvider(handler, false, null, null));
     sources.Add(new KugouLyricsProvider(handler, false));
     sources.Add(new QqMusicLyricsProvider(handler, false));
     sources.Add(new NetEaseLyricsProvider(handler, false));
     sources.Add(new LrclibOnlineSourceAdapter(lrclib, true));
     defaultSourcesInitialized = true;
    }
    return new List<IOnlineLyricsSource>(sources);
   }
  }

  public MultiSourceLyricsProvider()
   : this(null, true, TimeSpan.FromSeconds(4.5), true, new AppleMusicCacheLyricsProvider(), true) {
  }

  public MultiSourceLyricsProvider(IEnumerable<IOnlineLyricsSource> sources, TimeSpan? perSourceTimeout = null)
   : this(sources, false, perSourceTimeout, false, null, false) {
  }

  public MultiSourceLyricsProvider(
   IEnumerable<IOnlineLyricsSource> sources,
   TimeSpan? perSourceTimeout,
   AppleMusicCacheLyricsProvider appleCacheProvider,
   bool enableFastFirst = false)
   : this(sources, false, perSourceTimeout, enableFastFirst, appleCacheProvider, false) {
  }

  internal MultiSourceLyricsProvider(IEnumerable<IOnlineLyricsSource> sources, TimeSpan? perSourceTimeout, bool enableFastFirst)
   : this(sources, false, perSourceTimeout, enableFastFirst, null, false) {
  }

  MultiSourceLyricsProvider(
   IEnumerable<IOnlineLyricsSource> sources,
   bool useLazyDefaultSources,
   TimeSpan? perSourceTimeout,
   bool enableFastFirst,
   AppleMusicCacheLyricsProvider appleCacheProvider,
   bool ownsAppleCacheProvider) {

   this.sources = new List<IOnlineLyricsSource>();
   this.useLazyDefaultSources = useLazyDefaultSources;
   this.defaultSourcesInitialized = !useLazyDefaultSources;
   if (!useLazyDefaultSources && sources != null) {
    foreach (IOnlineLyricsSource src in sources) {
     if (src != null) this.sources.Add(src);
    }
   }
   this.perSourceTimeout = perSourceTimeout.HasValue && perSourceTimeout.Value > TimeSpan.Zero
    ? perSourceTimeout.Value
    : TimeSpan.FromSeconds(4.5);
   this.enableFastFirst = enableFastFirst;
   this.appleCacheProvider = appleCacheProvider;
   this.ownsAppleCacheProvider = ownsAppleCacheProvider;
   if (this.appleCacheProvider != null) {
    this.appleCacheProvider.NativeCacheArrived += OnAppleNativeCacheArrived;
   }
  }

  public void StartNativeCacheWatching() {
   if (appleCacheProvider != null) appleCacheProvider.StartWatching();
  }

  public void StopNativeCacheWatching() {
   if (appleCacheProvider != null) appleCacheProvider.StopWatching();
  }

  void OnAppleNativeCacheArrived(TrackSnapshot track, LyricDocument nativeDoc) {
   LyricDocument updated = HandleNativeCacheArrived(track, nativeDoc);
   if (updated == null) return;
   Action<TrackSnapshot, LyricDocument> handler = NativeCacheArrived;
   if (handler != null) {
    try {
     handler(track, updated);
    } catch (Exception) {
    }
   }
  }

  public LyricDocument HandleNativeCacheArrived(TrackSnapshot track, LyricDocument nativeDoc) {
   if (track == null || nativeDoc == null || nativeDoc.Lines == null || nativeDoc.Lines.Count == 0) {
    return null;
   }
   LyricsMetadata metadata = LyricsMetadata.FromTrack(track);
   if (metadata.Title.Length == 0 || metadata.Duration <= 0) return null;

   nativeDoc.ProviderId = AppleMusicCacheLyricsProvider.CacheProviderId;
   if (string.IsNullOrWhiteSpace(nativeDoc.Source)) {
    nativeDoc.Source = AppleMusicCacheLyricsProvider.CacheDisplayName;
   }
   nativeDoc.IsNativeAppleCache = true;

   string key = BuildCacheKey(track, metadata.Duration);
   var rawList = new List<SourceCandidate>();
   rawList.Add(new SourceCandidate {
    ProviderId = AppleMusicCacheLyricsProvider.CacheProviderId,
    DisplayName = AppleMusicCacheLyricsProvider.CacheDisplayName,
    Document = nativeDoc
   });

   string preferredProviderId = "";
   bool hadSearchedAll = false;
   lock (gate) {
    preferredSources.TryGetValue(track.Key, out preferredProviderId);
    CachedEntry existing;
    if (cache.TryGetValue(key, out existing) && existing.Candidates != null) {
     hadSearchedAll = existing.HasSearchedAll;
     for (int i = 0; i < existing.Candidates.Count; i++) {
      SourceCandidate c = existing.Candidates[i];
      if (c == null || c.Document == null || c.Document.Lines == null || c.Document.Lines.Count == 0) continue;
      if (string.Equals(c.ProviderId, AppleMusicCacheLyricsProvider.CacheProviderId, StringComparison.OrdinalIgnoreCase)) continue;
      rawList.Add(c);
     }
    }
   }

   List<SourceCandidate> formattedCandidates = BuildFormattedCandidates(rawList, metadata);
   if (formattedCandidates.Count == 0) return null;

   int selectedIndex = 0;
   if (!string.IsNullOrWhiteSpace(preferredProviderId) &&
       !string.Equals(preferredProviderId, AppleMusicCacheLyricsProvider.CacheProviderId, StringComparison.OrdinalIgnoreCase)) {
    int foundIndex = formattedCandidates.FindIndex(c => string.Equals(c.ProviderId, preferredProviderId, StringComparison.OrdinalIgnoreCase));
    if (foundIndex >= 0) selectedIndex = foundIndex;
   }

   LyricDocument selectedDoc = formattedCandidates[selectedIndex].Document;
   lock (gate) {
    CachedEntry current;
    if (!cache.TryGetValue(key, out current)) {
     current = new CachedEntry();
    }
    current.Candidates = formattedCandidates;
    current.SelectedIndex = selectedIndex;
    current.Document = selectedDoc;
    current.Expires = DateTime.UtcNow.AddMinutes(720);
    current.HasSearchedAll = current.HasSearchedAll || hadSearchedAll;
    PutCacheLocked(key, current);
   }
   return selectedDoc;
  }

  static string BuildCacheKey(TrackSnapshot track, double duration) {
   return (track == null ? "" : track.Key) + "|" + Math.Round(duration).ToString(CultureInfo.InvariantCulture);
  }

  static int GetProviderPriority(string providerId) {
   if (string.Equals(providerId, AppleMusicCacheLyricsProvider.CacheProviderId, StringComparison.OrdinalIgnoreCase)) return 0;
   if (string.Equals(providerId, "amll", StringComparison.OrdinalIgnoreCase)) return 1;
   if (string.Equals(providerId, "kugou", StringComparison.OrdinalIgnoreCase)) return 2;
   if (string.Equals(providerId, "qq", StringComparison.OrdinalIgnoreCase)) return 3;
   if (string.Equals(providerId, "netease", StringComparison.OrdinalIgnoreCase)) return 4;
   if (string.Equals(providerId, "lrclib", StringComparison.OrdinalIgnoreCase)) return 5;
   return 6;
  }

  static string FormatSourceLabel(string displayName, LyricDocument doc, LyricsMetadata metadata, int index, int totalCount) {
   string precision = doc.IsWordSynchronized
    ? "逐字"
    : (doc.IsSynchronized ? "逐行" : "纯文本");
   string title = metadata != null ? (metadata.Title ?? "") : "";
   string artist = metadata != null ? (metadata.Artist ?? "") : "";
   string label = string.Format(
    CultureInfo.InvariantCulture,
    "{0}（{1}） · {2} / {3}",
    string.IsNullOrWhiteSpace(displayName) ? doc.ProviderId : displayName,
    precision,
    title,
    artist);
   if (totalCount > 1) {
    label += string.Format(CultureInfo.InvariantCulture, "（版本 {0}/{1}）", index + 1, totalCount);
   }
   return label;
  }

  static LyricDocument WrapFormattedDocument(LyricDocument sourceDoc, string providerId, string formattedSource) {
   return new LyricDocument {
    Lines = sourceDoc.Lines,
    IsSynchronized = sourceDoc.IsSynchronized,
    ProviderId = providerId,
    Source = formattedSource,
    HasDuetAgents = sourceDoc.HasDuetAgents,
    IsNativeAppleCache = sourceDoc.IsNativeAppleCache,
    AppliedSimplifiedReplacement = sourceDoc.AppliedSimplifiedReplacement,
    RetimedFromNative = sourceDoc.RetimedFromNative,
    DocumentDurationSeconds = sourceDoc.DocumentDurationSeconds
   };
  }

  public void LoadPreferredSources(IDictionary<string, string> values) {
   lock (gate) {
    ClearPreferredSourcesLocked();
    if (values == null) return;
    foreach (var entry in values) {
     if (!string.IsNullOrWhiteSpace(entry.Key) && !string.IsNullOrWhiteSpace(entry.Value)) {
      SetPreferredSourceLocked(entry.Key, entry.Value.Trim());
     }
    }
   }
  }

  public Dictionary<string, string> ReadPreferredSources() {
   lock (gate) return new Dictionary<string, string>(preferredSources, StringComparer.Ordinal);
  }

  public void SetPreferredSource(string trackKey, string providerId) {
   if (string.IsNullOrWhiteSpace(trackKey)) return;
   lock (gate) {
    if (!string.IsNullOrWhiteSpace(providerId)) SetPreferredSourceLocked(trackKey, providerId.Trim());
    else RemovePreferredSourceLocked(trackKey);
   }
  }

  public void ClearPreferredSource(string trackKey) {
   if (string.IsNullOrWhiteSpace(trackKey)) return;
   lock (gate) RemovePreferredSourceLocked(trackKey);
  }

  public MultiSourceCandidateState ReadCandidateState(TrackSnapshot track) {
   if (track == null) return new MultiSourceCandidateState();
   LyricsMetadata metadata = LyricsMetadata.FromTrack(track);
   if (metadata.Duration <= 0) return new MultiSourceCandidateState();
   string key = BuildCacheKey(track, metadata.Duration);
   lock (gate) {
    CachedEntry item;
    if (!cache.TryGetValue(key, out item) || item.Expires <= DateTime.UtcNow) {
     return new MultiSourceCandidateState();
    }
    int total = item.Candidates == null ? 0 : item.Candidates.Count;
    int index = total > 0 && item.SelectedIndex >= 0 && item.SelectedIndex < total ? item.SelectedIndex : 0;
    string providerId = total > 0 && item.Candidates[index] != null ? item.Candidates[index].ProviderId : "";
    return new MultiSourceCandidateState {
     CurrentIndex = index,
     TotalCount = total,
     CurrentProviderId = providerId,
     HasSearchedAll = item.HasSearchedAll
    };
   }
  }

  async Task<List<SourceCandidate>> FetchSourceCandidatesIsolatedAsync(
   IOnlineLyricsSource source,
   TrackSnapshot track,
   CancellationToken outerToken) {

   using (var timeoutCts = new CancellationTokenSource(perSourceTimeout))
   using (var linked = CancellationTokenSource.CreateLinkedTokenSource(outerToken, timeoutCts.Token)) {
    try {
     var adapter = source as LrclibOnlineSourceAdapter;
     if (adapter != null) {
      var records = await adapter.FetchCandidatesAsync(track, linked.Token).ConfigureAwait(false);
      var candidates = new List<SourceCandidate>(records.Count);
      for (int i = 0; i < records.Count; i++) {
       LyricDocument doc = records[i].Document;
       if (doc == null || doc.Lines == null || doc.Lines.Count == 0) continue;
       candidates.Add(new SourceCandidate {
        ProviderId = adapter.ProviderId,
        DisplayName = source.DisplayName ?? adapter.ProviderId,
        RecordId = records[i].RecordId,
        Document = doc
       });
      }
      return candidates;
     }
     LyricDocument best = await source.FetchBestAsync(track, linked.Token).ConfigureAwait(false);
     if (best == null || best.Lines == null || best.Lines.Count == 0) return new List<SourceCandidate>();
     string pid = !string.IsNullOrWhiteSpace(best.ProviderId) ? best.ProviderId : (source.ProviderId ?? "");
     return new List<SourceCandidate> {
      new SourceCandidate { ProviderId = pid, DisplayName = source.DisplayName ?? pid, Document = best }
     };
    } catch (OperationCanceledException) {
     if (outerToken.IsCancellationRequested) throw;
     return new List<SourceCandidate>();
    } catch (Exception) {
     return new List<SourceCandidate>();
    }
   }
  }

  public async Task<LyricDocument> GetAsync(TrackSnapshot track, CancellationToken cancellationToken) {
   cancellationToken.ThrowIfCancellationRequested();
   if (track == null) return null;
   LyricsMetadata metadata = LyricsMetadata.FromTrack(track);
   if (metadata.Title.Length == 0 || metadata.Artist.Length == 0 || metadata.Duration <= 0) return null;

   string key = BuildCacheKey(track, metadata.Duration);
   string preferredProviderId = "";
   lock (gate) {
    CachedEntry cached;
    if (cache.TryGetValue(key, out cached)) {
     if (cached.Expires > DateTime.UtcNow) {
      TouchCacheLocked(key);
      if (appleCacheProvider != null && cached.Document != null && !cached.Document.IsNativeAppleCache) {
       appleCacheProvider.SetActiveTrack(track, cached.Document);
      }
      return cached.Document;
     }
     RemoveCacheLocked(key);
    }
    preferredSources.TryGetValue(track.Key, out preferredProviderId);
   }

   var completedResults = new List<SourceCandidate>(6);

   // Priority 0: synchronous (<15ms) Apple Music native cache check before online race.
   if (appleCacheProvider != null) {
    appleCacheProvider.SetActiveTrack(track, null);
    LyricDocument nativeDoc = appleCacheProvider.TryGetCachedLyrics(track);
    if (nativeDoc != null && nativeDoc.Lines != null && nativeDoc.Lines.Count > 0) {
     var nativeCandidate = new SourceCandidate {
      ProviderId = AppleMusicCacheLyricsProvider.CacheProviderId,
      DisplayName = AppleMusicCacheLyricsProvider.CacheDisplayName,
      Document = nativeDoc
     };
     completedResults.Add(nativeCandidate);

     bool preferNative = string.IsNullOrWhiteSpace(preferredProviderId) ||
      string.Equals(preferredProviderId, AppleMusicCacheLyricsProvider.CacheProviderId, StringComparison.OrdinalIgnoreCase);
     bool nativeIsWordSynced = nativeDoc.IsWordSynchronized;
     bool canReturnNativeImmediately = preferNative && (nativeIsWordSynced || !HasPotentialOnlineSources || enableFastFirst);
     if (canReturnNativeImmediately) {
      List<SourceCandidate> immediateFormatted = BuildFormattedCandidates(completedResults, metadata);
      LyricDocument immediateDoc = immediateFormatted.Count > 0 ? immediateFormatted[0].Document : null;
      bool needsBackgroundWordUpgrade = !nativeIsWordSynced && HasPotentialOnlineSources &&
       string.IsNullOrWhiteSpace(preferredProviderId);
      var immediateEntry = new CachedEntry {
       Document = immediateDoc,
       Expires = DateTime.UtcNow.AddMinutes(720),
       Candidates = immediateFormatted,
       SelectedIndex = 0,
       HasSearchedAll = !HasPotentialOnlineSources
      };
      lock (gate) {
       PutCacheLocked(key, immediateEntry);
      }

      if (needsBackgroundWordUpgrade) {
       List<IOnlineLyricsSource> bgSources = EnsureSourcesInitialized();
       if (bgSources.Count > 0) {
        var bgTasks = new List<Task<List<SourceCandidate>>>(bgSources.Count);
        for (int i = 0; i < bgSources.Count; i++) {
         bgTasks.Add(FetchSourceCandidatesIsolatedAsync(bgSources[i], track, CancellationToken.None));
        }
        var ignoredBg = CompleteRemainingInBackgroundAsync(
         track, key, immediateEntry, metadata, new List<SourceCandidate>(completedResults), bgTasks,
         AppleMusicCacheLyricsProvider.CacheProviderId, 0);
       }
      }

      return immediateDoc;
     }
    }
   }

   List<IOnlineLyricsSource> activeSources = EnsureSourcesInitialized();
   var tasks = new List<Task<List<SourceCandidate>>>(activeSources.Count);
   for (int i = 0; i < activeSources.Count; i++) {
    tasks.Add(FetchSourceCandidatesIsolatedAsync(activeSources[i], track, cancellationToken));
   }

   var pending = new List<Task<List<SourceCandidate>>>(tasks);
   bool returnedEarly = false;

   if (!enableFastFirst) {
    List<SourceCandidate>[] allResults = await Task.WhenAll(pending).ConfigureAwait(false);
    for (int i = 0; i < allResults.Length; i++) {
     List<SourceCandidate> batch = allResults[i];
     if (batch != null && batch.Count > 0) completedResults.AddRange(batch);
    }
    pending.Clear();
   } else {
    DateTime? fastDeadlineUtc = null;
    while (pending.Count > 0) {
     cancellationToken.ThrowIfCancellationRequested();
     Task finished;
     if (fastDeadlineUtc.HasValue) {
      int remainMs = (int)Math.Ceiling((fastDeadlineUtc.Value - DateTime.UtcNow).TotalMilliseconds);
      if (remainMs <= 0) {
       returnedEarly = true;
       break;
      }
      Task delayTask = Task.Delay(remainMs, cancellationToken);
      var waitList = new List<Task>(pending.Count + 1);
      for (int i = 0; i < pending.Count; i++) waitList.Add(pending[i]);
      waitList.Add(delayTask);
      finished = await Task.WhenAny(waitList).ConfigureAwait(false);
      if (finished == delayTask) {
       returnedEarly = true;
       break;
      }
     } else {
      finished = await Task.WhenAny(pending).ConfigureAwait(false);
     }

     var finishedTyped = finished as Task<List<SourceCandidate>>;
     pending.Remove(finishedTyped);
     List<SourceCandidate> batch = null;
     try {
      batch = await finishedTyped.ConfigureAwait(false);
     } catch (OperationCanceledException) {
      if (cancellationToken.IsCancellationRequested) throw;
     } catch (Exception) {
     }
     if (batch != null && batch.Count > 0) {
      bool shouldReturnNow = false;
      for (int i = 0; i < batch.Count; i++) {
       SourceCandidate sc = batch[i];
       if (sc == null || sc.Document == null || sc.Document.Lines == null || sc.Document.Lines.Count == 0) continue;
       completedResults.Add(sc);
       bool hitPreferred = !string.IsNullOrWhiteSpace(preferredProviderId) &&
        string.Equals(sc.ProviderId, preferredProviderId, StringComparison.OrdinalIgnoreCase);
       bool hitAmll = string.Equals(sc.ProviderId, "amll", StringComparison.OrdinalIgnoreCase) && sc.Document.IsWordSynchronized;
       if (hitPreferred || (string.IsNullOrWhiteSpace(preferredProviderId) && hitAmll)) {
        shouldReturnNow = true;
       } else {
        int graceMs = sc.Document.IsWordSynchronized ? 350 : 600;
        DateTime candidateDeadline = DateTime.UtcNow.AddMilliseconds(graceMs);
        if (!fastDeadlineUtc.HasValue || candidateDeadline < fastDeadlineUtc.Value) {
         fastDeadlineUtc = candidateDeadline;
        }
       }
      }
      if (shouldReturnNow) {
       returnedEarly = pending.Count > 0;
       break;
      }
     }
    }
   }
   cancellationToken.ThrowIfCancellationRequested();

   List<SourceCandidate> formattedCandidates = BuildFormattedCandidates(completedResults, metadata);
   int totalCount = formattedCandidates.Count;
   int selectedIndex = 0;
   if (totalCount > 0 && !string.IsNullOrWhiteSpace(preferredProviderId)) {
    int foundIndex = -1;
    if (string.Equals(preferredProviderId, "lrclib", StringComparison.OrdinalIgnoreCase) && LrclibProvider != null) {
     int preferredRecordId = LrclibProvider.ReadCandidateState(track).CurrentRecordId;
     if (preferredRecordId > 0) {
      foundIndex = formattedCandidates.FindIndex(c => string.Equals(c.ProviderId, "lrclib", StringComparison.OrdinalIgnoreCase) && c.RecordId == preferredRecordId);
     }
    }
    if (foundIndex < 0) foundIndex = formattedCandidates.FindIndex(c => string.Equals(c.ProviderId, preferredProviderId, StringComparison.OrdinalIgnoreCase));
    if (foundIndex >= 0) selectedIndex = foundIndex;
   }

   LyricDocument selectedDoc = totalCount > 0 ? formattedCandidates[selectedIndex].Document : null;
   var entry = new CachedEntry {
    Document = selectedDoc,
    Expires = DateTime.UtcNow.AddMinutes(totalCount == 0 ? 2 : 720),
    Candidates = formattedCandidates,
    SelectedIndex = selectedIndex,
    HasSearchedAll = !returnedEarly
   };
   lock (gate) {
    PutCacheLocked(key, entry);
   }

   if (appleCacheProvider != null && selectedDoc != null && !selectedDoc.IsNativeAppleCache) {
    appleCacheProvider.SetActiveTrack(track, selectedDoc);
   }

   if (returnedEarly && pending.Count > 0) {
    string currentSelectedProviderId = totalCount > 0 ? formattedCandidates[selectedIndex].ProviderId : "";
    int currentSelectedRecordId = totalCount > 0 ? formattedCandidates[selectedIndex].RecordId : 0;
    var ignored = CompleteRemainingInBackgroundAsync(track, key, entry, metadata, completedResults, pending, currentSelectedProviderId, currentSelectedRecordId);
   }

   return selectedDoc;
  }

  static List<SourceCandidate> BuildFormattedCandidates(IEnumerable<SourceCandidate> rawResults, LyricsMetadata metadata) {
   var deduped = new List<SourceCandidate>();
   var seenCandidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
   LyricDocument nativeDoc = null;
   if (rawResults != null) {
    foreach (SourceCandidate sc in rawResults) {
     if (sc == null || sc.Document == null || sc.Document.Lines == null || sc.Document.Lines.Count == 0) continue;
     string candidateKey = sc.ProviderId + "|" + (sc.RecordId > 0 ? sc.RecordId.ToString(CultureInfo.InvariantCulture) : "best");
     if (!seenCandidates.Add(candidateKey)) continue;
     deduped.Add(sc);
     if (nativeDoc == null &&
         sc.Document.IsSynchronized &&
         (sc.Document.IsNativeAppleCache || string.Equals(sc.ProviderId, AppleMusicCacheLyricsProvider.CacheProviderId, StringComparison.OrdinalIgnoreCase))) {
      nativeDoc = sc.Document;
     }
    }
   }

   if (nativeDoc != null) {
    for (int i = 0; i < deduped.Count; i++) {
     SourceCandidate sc = deduped[i];
     if (string.Equals(sc.ProviderId, AppleMusicCacheLyricsProvider.CacheProviderId, StringComparison.OrdinalIgnoreCase)) continue;
     if (!sc.Document.IsSynchronized || sc.Document.RetimedFromNative) continue;
     LyricDocument retimed = LyricsRetimer.RetimeToNative(nativeDoc, sc.Document);
     if (retimed != null) {
      deduped[i] = new SourceCandidate {
       ProviderId = sc.ProviderId,
       DisplayName = sc.DisplayName,
       RecordId = sc.RecordId,
       Document = retimed
      };
     }
    }
   }

   var ordered = deduped
    .Select((sc, idx) => new { Candidate = sc, Order = idx })
    .OrderByDescending(x => x.Candidate.Document.IsWordSynchronized)
    .ThenByDescending(x => x.Candidate.Document.IsSynchronized)
    .ThenBy(x => GetProviderPriority(x.Candidate.ProviderId))
    .ThenBy(x => x.Order)
    .Select(x => x.Candidate)
    .ToList();

   int totalCount = ordered.Count;
   var formattedCandidates = new List<SourceCandidate>(totalCount);
   for (int i = 0; i < totalCount; i++) {
    SourceCandidate sc = ordered[i];
    string formattedLabel = FormatSourceLabel(sc.DisplayName, sc.Document, metadata, i, totalCount);
    formattedCandidates.Add(new SourceCandidate {
     ProviderId = sc.ProviderId,
     DisplayName = sc.DisplayName,
     RecordId = sc.RecordId,
     Document = WrapFormattedDocument(sc.Document, sc.ProviderId, formattedLabel)
    });
   }
   return formattedCandidates;
  }

  async Task CompleteRemainingInBackgroundAsync(
   TrackSnapshot track,
   string cacheKey,
   CachedEntry targetEntry,
   LyricsMetadata metadata,
   List<SourceCandidate> initialResults,
   List<Task<List<SourceCandidate>>> remainingTasks,
   string displayedProviderId,
   int displayedRecordId) {

   var merged = new List<SourceCandidate>(initialResults);
   for (int i = 0; i < remainingTasks.Count; i++) {
    try {
     List<SourceCandidate> batch = await remainingTasks[i].ConfigureAwait(false);
     if (batch != null) {
      for (int j = 0; j < batch.Count; j++) {
       SourceCandidate sc = batch[j];
       if (sc != null && sc.Document != null && sc.Document.Lines != null && sc.Document.Lines.Count > 0) {
        merged.Add(sc);
       }
      }
     }
    } catch (Exception) {
    }
   }

   LyricDocument upgradedDocToNotify = null;
   lock (gate) {
    CachedEntry current;
    if (!cache.TryGetValue(cacheKey, out current) || !ReferenceEquals(current, targetEntry) || current.HasSearchedAll) {
     return;
    }

    string effectiveProviderId = displayedProviderId;
    int effectiveRecordId = displayedRecordId;
    bool wasWordSynced = current.Document != null && current.Document.IsWordSynchronized;
    if (current.Candidates != null && current.Candidates.Count > 0) {
     if (current.SelectedIndex >= 0 && current.SelectedIndex < current.Candidates.Count) {
      SourceCandidate curSel = current.Candidates[current.SelectedIndex];
      if (curSel != null && !string.IsNullOrWhiteSpace(curSel.ProviderId)) {
       effectiveProviderId = curSel.ProviderId;
       effectiveRecordId = curSel.RecordId;
       if (curSel.Document != null) wasWordSynced = curSel.Document.IsWordSynchronized;
      }
     }
     for (int i = 0; i < current.Candidates.Count; i++) {
      SourceCandidate existingCand = current.Candidates[i];
      if (existingCand != null &&
          string.Equals(existingCand.ProviderId, AppleMusicCacheLyricsProvider.CacheProviderId, StringComparison.OrdinalIgnoreCase)) {
       merged.Add(existingCand);
      }
     }
    }

    string preferredProviderId = "";
    if (track != null && !string.IsNullOrEmpty(track.Key)) {
     preferredSources.TryGetValue(track.Key, out preferredProviderId);
    }

    List<SourceCandidate> updatedCandidates = BuildFormattedCandidates(merged, metadata);
    current.Candidates = updatedCandidates;
    if (updatedCandidates.Count > 0) {
     bool shouldAutoUpgradeToWordSynced = !wasWordSynced &&
      string.IsNullOrWhiteSpace(preferredProviderId) &&
      updatedCandidates[0].Document != null &&
      updatedCandidates[0].Document.IsWordSynchronized;
     if (shouldAutoUpgradeToWordSynced) {
      current.SelectedIndex = 0;
      current.Document = updatedCandidates[0].Document;
      upgradedDocToNotify = current.Document;
     } else {
      int keepIndex = -1;
      if (effectiveRecordId > 0) {
       keepIndex = updatedCandidates.FindIndex(c =>
        string.Equals(c.ProviderId, effectiveProviderId, StringComparison.OrdinalIgnoreCase) &&
        c.RecordId == effectiveRecordId);
      }
      if (keepIndex < 0) {
       keepIndex = updatedCandidates.FindIndex(c => string.Equals(c.ProviderId, effectiveProviderId, StringComparison.OrdinalIgnoreCase));
      }
      current.SelectedIndex = keepIndex >= 0 ? keepIndex : 0;
      current.Document = updatedCandidates[current.SelectedIndex].Document;
     }
    }
    current.HasSearchedAll = true;
   }

   if (upgradedDocToNotify != null && track != null) {
    Action<TrackSnapshot, LyricDocument> handler = NativeCacheArrived;
    if (handler != null) {
     try {
      handler(track, upgradedDocToNotify);
     } catch (Exception) {
     }
    }
   }
  }

  public async Task<LyricDocument> SwitchCandidateAsync(TrackSnapshot track, CancellationToken cancellationToken) {
   cancellationToken.ThrowIfCancellationRequested();
   if (track == null) return null;
   LyricsMetadata metadata = LyricsMetadata.FromTrack(track);
   if (metadata.Title.Length == 0 || metadata.Artist.Length == 0 || metadata.Duration <= 0) return null;

   string key = BuildCacheKey(track, metadata.Duration);
   bool needsFetch = false;
   lock (gate) {
    CachedEntry item;
    if (!cache.TryGetValue(key, out item) || item.Expires <= DateTime.UtcNow) {
     needsFetch = true;
    }
   }

   if (needsFetch) {
    await GetAsync(track, cancellationToken).ConfigureAwait(false);
   }

   CachedEntry entryToExpand = null;
   List<SourceCandidate> existingSnapshot = null;
   string currentProviderId = "";
   int currentRecordId = 0;
   bool hasOnlineSources = HasPotentialOnlineSources;
   lock (gate) {
    CachedEntry item;
    if (cache.TryGetValue(key, out item) && item.Expires > DateTime.UtcNow && !item.HasSearchedAll && hasOnlineSources) {
     entryToExpand = item;
     existingSnapshot = item.Candidates != null ? new List<SourceCandidate>(item.Candidates) : new List<SourceCandidate>();
     if (item.Candidates != null && item.Candidates.Count > 0) {
      int idx = item.SelectedIndex >= 0 && item.SelectedIndex < item.Candidates.Count ? item.SelectedIndex : 0;
      SourceCandidate curSel = item.Candidates[idx];
      if (curSel != null) {
       currentProviderId = curSel.ProviderId ?? "";
       currentRecordId = curSel.RecordId;
      }
     }
    }
   }

   if (entryToExpand != null) {
    List<IOnlineLyricsSource> activeSources = EnsureSourcesInitialized();
    var expandTasks = new List<Task<List<SourceCandidate>>>(activeSources.Count);
    for (int i = 0; i < activeSources.Count; i++) {
     expandTasks.Add(FetchSourceCandidatesIsolatedAsync(activeSources[i], track, cancellationToken));
    }
    List<SourceCandidate>[] fetchedBatches = await Task.WhenAll(expandTasks).ConfigureAwait(false);
    cancellationToken.ThrowIfCancellationRequested();

    var merged = new List<SourceCandidate>(existingSnapshot.Count + activeSources.Count);
    for (int i = 0; i < existingSnapshot.Count; i++) {
     SourceCandidate sc = existingSnapshot[i];
     if (sc != null && sc.Document != null && sc.Document.Lines != null && sc.Document.Lines.Count > 0) {
      merged.Add(sc);
     }
    }
    for (int i = 0; i < fetchedBatches.Length; i++) {
     List<SourceCandidate> batch = fetchedBatches[i];
     if (batch != null && batch.Count > 0) {
      merged.AddRange(batch);
     }
    }

    List<SourceCandidate> expandedCandidates = BuildFormattedCandidates(merged, metadata);
    lock (gate) {
     CachedEntry current;
     if (cache.TryGetValue(key, out current) && ReferenceEquals(current, entryToExpand)) {
      current.Candidates = expandedCandidates;
      current.HasSearchedAll = true;
      current.Expires = DateTime.UtcNow.AddMinutes(expandedCandidates.Count == 0 ? 2 : 720);
      if (expandedCandidates.Count > 0) {
       int keepIndex = -1;
       if (currentRecordId > 0) {
        keepIndex = expandedCandidates.FindIndex(c =>
         string.Equals(c.ProviderId, currentProviderId, StringComparison.OrdinalIgnoreCase) &&
         c.RecordId == currentRecordId);
       }
       if (keepIndex < 0 && !string.IsNullOrWhiteSpace(currentProviderId)) {
        keepIndex = expandedCandidates.FindIndex(c => string.Equals(c.ProviderId, currentProviderId, StringComparison.OrdinalIgnoreCase));
       }
       current.SelectedIndex = keepIndex >= 0 ? keepIndex : 0;
       current.Document = expandedCandidates[current.SelectedIndex].Document;
      } else {
       current.SelectedIndex = 0;
       current.Document = null;
      }
      TouchCacheLocked(key);
     }
    }
   }

   SourceCandidate next;
   lock (gate) {
    CachedEntry item;
    if (!cache.TryGetValue(key, out item) || item.Candidates == null || item.Candidates.Count == 0) {
     return null;
    }
    int total = item.Candidates.Count;
    int nextIndex = total > 1 ? (item.SelectedIndex + 1) % total : 0;
    next = item.Candidates[nextIndex];
    item.SelectedIndex = nextIndex;
    item.Document = next.Document;
    TouchCacheLocked(key);
    if (total > 1 && !string.IsNullOrWhiteSpace(next.ProviderId)) {
     SetPreferredSourceLocked(track.Key, next.ProviderId);
    }
   }
   if (string.Equals(next.ProviderId, "lrclib", StringComparison.OrdinalIgnoreCase) && next.RecordId > 0 && LrclibProvider != null) {
    LrclibProvider.SetPreferredId(track.Key, next.RecordId);
   }
   return next.Document;
  }

  public void Invalidate(TrackSnapshot track, bool clearPreferred = false) {
   if (track == null) return;
   string key = BuildCacheKey(track, track.DurationSeconds);
   lock (gate) {
    RemoveCacheLocked(key);
    if (clearPreferred && !string.IsNullOrWhiteSpace(track.Key)) {
     RemovePreferredSourceLocked(track.Key);
    }
   }
   LrclibLyricsProvider lrclib = GetExistingLrclibProvider();
   if (lrclib != null) {
    lrclib.Invalidate(track);
    if (clearPreferred && !string.IsNullOrWhiteSpace(track.Key)) {
     lrclib.ClearPreferredId(track.Key);
    }
   }
  }

  public void Dispose() {
   if (appleCacheProvider != null) {
    try {
     appleCacheProvider.NativeCacheArrived -= OnAppleNativeCacheArrived;
    } catch (Exception) {
    }
    if (ownsAppleCacheProvider) {
     try {
      appleCacheProvider.Dispose();
     } catch (Exception) {
     }
    }
   }
   List<IOnlineLyricsSource> sourcesToDispose;
   LrclibLyricsProvider orphanLrclib = null;
   HttpClientHandler handlerToDispose = null;
   lock (sourcesGate) {
    disposed = true;
    sourcesToDispose = new List<IOnlineLyricsSource>(sources);
    sources.Clear();
    if (!defaultSourcesInitialized) {
     orphanLrclib = lazyLrclibProvider;
    }
    lazyLrclibProvider = null;
    handlerToDispose = sharedHttpHandler;
    sharedHttpHandler = null;
   }
   for (int i = 0; i < sourcesToDispose.Count; i++) {
    try {
     sourcesToDispose[i].Dispose();
    } catch (Exception) {
    }
   }
   if (orphanLrclib != null) {
    try {
     orphanLrclib.Dispose();
    } catch (Exception) {
    }
   }
   if (handlerToDispose != null) {
    try {
     handlerToDispose.Dispose();
    } catch (Exception) {
    }
   }
  }
 }
}
