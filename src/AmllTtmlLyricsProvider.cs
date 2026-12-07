using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AMLyrics {
 public sealed class AmllTtmlLyricsProvider : IOnlineLyricsSource {
  public const string DefaultIndexUrl = "https://raw.githubusercontent.com/Steve-xmh/amll-ttml-db/main/metadata/raw-lyrics-index.jsonl";
  public const string DefaultRawBaseUrl = "https://raw.githubusercontent.com/Steve-xmh/amll-ttml-db/main/raw-lyrics/";
  static readonly TimeSpan IndexCacheTtl = TimeSpan.FromHours(6);

  sealed class AmllIndexEntry {
   public string RawLyricFile = "";
   public string Title = "";
   public string Artist = "";
   public string Album = "";
   public double DurationSeconds;
  }

  sealed class MatchedEntry {
   public AmllIndexEntry Entry;
   public bool ExactTitle;
   public bool AlbumMatch;
   public int MatchTier;
   public bool HasDuration;
   public double DurationDelta;
  }

  readonly HttpClient client;
  readonly string indexUrl;
  readonly string rawBaseUrl;
  readonly string indexCachePath;
  readonly bool deleteCacheOnDispose;
  readonly object indexGate = new object();
  readonly CancellationTokenSource disposeCts = new CancellationTokenSource();

  Task<string> inFlightDownloadTask;
  bool disposed;

  public string ProviderId { get { return "amll"; } }
  public string DisplayName { get { return "AMLL 逐字库"; } }

  public AmllTtmlLyricsProvider()
   : this(new HttpClientHandler {
    AllowAutoRedirect = true,
    UseCookies = false,
    UseDefaultCredentials = false,
    AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
   }, true, null, null) {
  }

  public AmllTtmlLyricsProvider(HttpMessageHandler handler, string indexUrl = null, string rawBaseUrl = null)
   : this(handler, true, indexUrl, rawBaseUrl) {
  }

  internal AmllTtmlLyricsProvider(HttpMessageHandler handler, bool disposeHandler, string indexUrl = null, string rawBaseUrl = null) {
   ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
   client = new HttpClient(handler, disposeHandler) {
    Timeout = TimeSpan.FromSeconds(20),
    MaxResponseContentBufferSize = 32 * 1024 * 1024
   };
   client.DefaultRequestHeaders.UserAgent.ParseAdd("AMDesktopLyrics/0.2");
   this.indexUrl = string.IsNullOrWhiteSpace(indexUrl) ? DefaultIndexUrl : indexUrl.Trim();
   string rawBase = string.IsNullOrWhiteSpace(rawBaseUrl) ? DefaultRawBaseUrl : rawBaseUrl.Trim();
   this.rawBaseUrl = rawBase.EndsWith("/", StringComparison.Ordinal) ? rawBase : (rawBase + "/");

   bool isDefaultIndex = string.Equals(this.indexUrl, DefaultIndexUrl, StringComparison.OrdinalIgnoreCase);
   if (isDefaultIndex) {
    this.indexCachePath = ResolveCacheFilePath("amll-index.jsonl");
    this.deleteCacheOnDispose = false;
   } else {
    this.indexCachePath = ResolveCacheFilePath("amll-index-" + Guid.NewGuid().ToString("N") + ".jsonl");
    this.deleteCacheOnDispose = true;
   }
  }

  static string ResolveCacheFilePath(string fileName) {
   string baseDir = AppDomain.CurrentDomain.BaseDirectory;
   if (string.IsNullOrWhiteSpace(baseDir)) {
    baseDir = Directory.GetCurrentDirectory();
   }
   try {
    DirectoryInfo current = new DirectoryInfo(baseDir);
    for (int i = 0; i < 6 && current != null; i++) {
     string workDir = Path.Combine(current.FullName, "work");
     if (Directory.Exists(workDir)) {
      return Path.Combine(Path.Combine(workDir, "cache"), fileName);
     }
     current = current.Parent;
    }
   } catch (Exception) {
   }
   return Path.Combine(Path.Combine(Path.Combine(baseDir, "work"), "cache"), fileName);
  }

  static bool IsCacheFileFresh(string path) {
   if (string.IsNullOrWhiteSpace(path)) return false;
   try {
    var info = new FileInfo(path);
    if (!info.Exists || info.Length <= 0) return false;
    TimeSpan age = DateTime.UtcNow - info.LastWriteTimeUtc;
    return age >= TimeSpan.Zero && age < IndexCacheTtl;
   } catch (Exception) {
    return false;
   }
  }

  static async Task<T> AwaitWithCancellation<T>(Task<T> task, CancellationToken cancellationToken) {
   if (task.IsCompleted || !cancellationToken.CanBeCanceled) {
    return await task.ConfigureAwait(false);
   }
   var tcs = new TaskCompletionSource<bool>();
   using (cancellationToken.Register(s => ((TaskCompletionSource<bool>)s).TrySetResult(true), tcs)) {
    Task completed = await Task.WhenAny(task, tcs.Task).ConfigureAwait(false);
    if (completed != task) {
     cancellationToken.ThrowIfCancellationRequested();
    }
   }
   return await task.ConfigureAwait(false);
  }

  Task<string> EnsureIndexFileAsync(CancellationToken cancellationToken) {
   cancellationToken.ThrowIfCancellationRequested();
   Task<string> taskToAwait;
   lock (indexGate) {
    if (disposed) return Task.FromResult<string>(null);
    if (IsCacheFileFresh(indexCachePath)) {
     return Task.FromResult(indexCachePath);
    }
    if (inFlightDownloadTask == null) {
     inFlightDownloadTask = DownloadIndexToFileAsync();
    }
    taskToAwait = inFlightDownloadTask;
   }
   return AwaitWithCancellation(taskToAwait, cancellationToken);
  }

  public void PrewarmIndex() {
   // Intentionally a no-op: index is downloaded and scanned lazily on demand.
  }

  async Task<string> DownloadIndexToFileAsync() {
   string tempPath = null;
   try {
    string cacheDir = Path.GetDirectoryName(indexCachePath);
    if (!string.IsNullOrEmpty(cacheDir)) {
     Directory.CreateDirectory(cacheDir);
    }
    tempPath = indexCachePath + "." + Guid.NewGuid().ToString("N") + ".tmp";

    using (var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(20)))
    using (var linked = CancellationTokenSource.CreateLinkedTokenSource(disposeCts.Token, timeoutCts.Token))
    using (var req = new HttpRequestMessage(HttpMethod.Get, indexUrl))
    using (HttpResponseMessage resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, linked.Token).ConfigureAwait(false)) {
     if (!resp.IsSuccessStatusCode) {
      return null;
     }

     using (Stream responseStream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
     using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true)) {
      byte[] buffer = new byte[65536];
      int bytesRead;
      while ((bytesRead = await responseStream.ReadAsync(buffer, 0, buffer.Length, linked.Token).ConfigureAwait(false)) > 0) {
       await fs.WriteAsync(buffer, 0, bytesRead, linked.Token).ConfigureAwait(false);
      }
      await fs.FlushAsync(linked.Token).ConfigureAwait(false);
     }
    }

    bool shouldDiscard = false;
    lock (indexGate) {
     shouldDiscard = disposed;
    }
    if (shouldDiscard) {
     TryDeleteFile(tempPath);
     return null;
    }

    var tempInfo = new FileInfo(tempPath);
    if (!tempInfo.Exists || tempInfo.Length <= 0) {
     TryDeleteFile(tempPath);
     return null;
    }

    try {
     if (File.Exists(indexCachePath)) {
      File.Delete(indexCachePath);
     }
     File.Move(tempPath, indexCachePath);
     tempPath = null;
     return indexCachePath;
    } catch (Exception) {
     TryDeleteFile(tempPath);
     return IsCacheFileFresh(indexCachePath) ? indexCachePath : null;
    }
   } catch (Exception) {
    TryDeleteFile(tempPath);
    return null;
   } finally {
    ClearInFlight();
   }
  }

  void ClearInFlight() {
   lock (indexGate) {
    inFlightDownloadTask = null;
   }
  }

  static void TryDeleteFile(string path) {
   if (string.IsNullOrWhiteSpace(path)) return;
   try {
    if (File.Exists(path)) {
     File.Delete(path);
    }
   } catch (Exception) {
   }
  }

  static bool ContainsNonAscii(string s) {
   if (string.IsNullOrEmpty(s)) return false;
   for (int i = 0; i < s.Length; i++) {
    if (s[i] >= 0x80) return true;
   }
   return false;
  }

  static bool HasVersionDelimiter(string s) {
   if (string.IsNullOrEmpty(s)) return false;
   for (int i = 0; i < s.Length; i++) {
    char c = s[i];
    if (c == '(' || c == '（' || c == '[' || c == '【' || c == '-' || c == '–' || c == '—') {
     return true;
    }
   }
   return false;
  }

  static string TryNormalizeAsciiFast(string s, StringBuilder sb) {
   if (string.IsNullOrEmpty(s)) return "";
   sb.Length = 0;
   for (int i = 0; i < s.Length; i++) {
    char c = s[i];
    if (c >= 0xFF01 && c <= 0xFF5E) {
     c = (char)(c - 0xFEE0);
    } else if (c >= 0x80) {
     return null;
    }
    if ((c >= 'a' && c <= 'z')) {
     sb.Append((char)(c - 32));
    } else if ((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')) {
     sb.Append(c);
    }
   }
   return sb.ToString();
  }

  static bool IsTitleCandidateMatch(
   string candTitle,
   string exactKey,
   string strippedKey,
   bool targetHasNonAscii,
   int minTitleLen,
   StringBuilder scratch) {

   if (string.IsNullOrWhiteSpace(candTitle)) return false;
   if (candTitle.Length < minTitleLen) return false;

   if (targetHasNonAscii) {
    if (!ContainsNonAscii(candTitle)) return false;
   } else {
    string fastNorm = TryNormalizeAsciiFast(candTitle, scratch);
    if (fastNorm != null) {
     if (string.Equals(fastNorm, exactKey, StringComparison.Ordinal)) return true;
     if (strippedKey.Length > 0 && string.Equals(fastNorm, strippedKey, StringComparison.Ordinal)) return true;
     if (!HasVersionDelimiter(candTitle)) return false;
     string fastStripped = TryNormalizeAsciiFast(OnlineMatchScorer.StripVersionSuffixes(candTitle), scratch);
     if (fastStripped != null) {
      return string.Equals(fastStripped, exactKey, StringComparison.Ordinal) ||
             (strippedKey.Length > 0 && string.Equals(fastStripped, strippedKey, StringComparison.Ordinal));
     }
    }
   }

   string normTitle = LyricsMetadata.Normalize(candTitle);
   if (normTitle.Length == 0) return false;
   if (string.Equals(normTitle, exactKey, StringComparison.Ordinal)) return true;
   if (strippedKey.Length > 0 && string.Equals(normTitle, strippedKey, StringComparison.Ordinal)) return true;

   if (HasVersionDelimiter(candTitle)) {
    string candStripped = LyricsMetadata.Normalize(OnlineMatchScorer.StripVersionSuffixes(candTitle));
    if (candStripped.Length > 0) {
     if (string.Equals(candStripped, exactKey, StringComparison.Ordinal)) return true;
     if (strippedKey.Length > 0 && string.Equals(candStripped, strippedKey, StringComparison.Ordinal)) return true;
    }
   }
   return false;
  }

  static List<MatchedEntry> ScanIndexFile(string filePath, LyricsMetadata target, CancellationToken cancellationToken) {
   var result = new List<MatchedEntry>();
   if (string.IsNullOrWhiteSpace(filePath) || target == null || !File.Exists(filePath)) return result;

   using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536))
   using (var reader = new StreamReader(fs, Encoding.UTF8, true, 65536)) {
    return ScanIndexReader(reader, target, cancellationToken);
   }
  }

  static List<MatchedEntry> ScanIndexReader(TextReader reader, LyricsMetadata target, CancellationToken cancellationToken) {
   var result = new List<MatchedEntry>();
   if (reader == null || target == null) return result;

   string exactKey = LyricsMetadata.Normalize(target.Title);
   string strippedKey = LyricsMetadata.Normalize(OnlineMatchScorer.StripVersionSuffixes(target.Title));
   if (exactKey.Length == 0 && strippedKey.Length == 0) return result;

   bool targetHasNonAscii = ContainsNonAscii(exactKey) || ContainsNonAscii(strippedKey);
   int minTitleLen = exactKey.Length;
   if (strippedKey.Length > 0 && strippedKey.Length < minTitleLen) minTitleLen = strippedKey.Length;
   string normTargetAlbum = LyricsMetadata.Normalize(target.Album);

   var seenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
   var titles = new List<string>(4);
   var artists = new List<string>(4);
   var scratch = new StringBuilder(128);

   string line;
   int lineCount = 0;
   while ((line = reader.ReadLine()) != null) {
    if ((++lineCount & 255) == 0) {
     cancellationToken.ThrowIfCancellationRequested();
    }
    if (line.Length < 10) continue;

    string rawFile;
    string album;
    double durationSec;
    titles.Clear();
    artists.Clear();
    if (!JsonLineParser.TryParseLine(line, scratch, out rawFile, titles, artists, out album, out durationSec)) {
     continue;
    }
    if (rawFile.Length == 0 || titles.Count == 0 || artists.Count == 0) continue;

    string matchedTitle = null;
    for (int t = 0; t < titles.Count; t++) {
     if (IsTitleCandidateMatch(titles[t], exactKey, strippedKey, targetHasNonAscii, minTitleLen, scratch)) {
      matchedTitle = titles[t];
      break;
     }
    }
    if (matchedTitle == null) continue;
    if (!seenFiles.Add(rawFile)) continue;

    string joinedArtist = artists.Count == 1 ? artists[0] : string.Join(" / ", artists);
    for (int t = 0; t < titles.Count; t++) {
     string title = titles[t];
     bool exactTitle;
     int matchTier;
     if (!OnlineMatchScorer.IsTrackMatch(title, joinedArtist, durationSec, target, true, out exactTitle, out matchTier)) {
      continue;
     }

     bool albumMatch = normTargetAlbum.Length > 0 && string.Equals(LyricsMetadata.Normalize(album), normTargetAlbum, StringComparison.Ordinal);
     bool hasDuration = durationSec > 0 && target.Duration > 0;
     double delta = hasDuration ? Math.Abs(durationSec - target.Duration) : double.MaxValue;

     result.Add(new MatchedEntry {
      Entry = new AmllIndexEntry {
       RawLyricFile = rawFile,
       Title = title,
       Artist = joinedArtist,
       Album = album,
       DurationSeconds = durationSec
      },
      ExactTitle = exactTitle,
      AlbumMatch = albumMatch,
      MatchTier = matchTier,
      HasDuration = hasDuration,
      DurationDelta = delta
     });
     break;
    }
   }

   if (result.Count <= 1) return result;

   return result
    .OrderBy(m => m.MatchTier)
    .ThenByDescending(m => m.ExactTitle)
    .ThenByDescending(m => m.AlbumMatch)
    .ThenByDescending(m => m.HasDuration)
    .ThenBy(m => m.DurationDelta)
    .Take(3)
    .ToList();
  }

  static class JsonLineParser {
   public static bool TryParseLine(
    string line,
    StringBuilder sb,
    out string rawFile,
    List<string> titles,
    List<string> artists,
    out string album,
    out double durationSec) {

    rawFile = "";
    album = "";
    durationSec = 0;

    int pos = 0;
    int len = line.Length;
    SkipWhitespace(line, ref pos, len);
    if (pos >= len || line[pos] != '{') return false;
    pos++;

    while (pos < len) {
     SkipWhitespace(line, ref pos, len);
     if (pos >= len) return false;
     if (line[pos] == '}') return true;
     if (line[pos] == ',') {
      pos++;
      continue;
     }
     if (line[pos] != '"') return false;

     int keyStart, keyLen;
     bool keyEscaped;
     if (!ScanRawString(line, ref pos, len, out keyStart, out keyLen, out keyEscaped)) return false;

     SkipWhitespace(line, ref pos, len);
     if (pos >= len || line[pos] != ':') return false;
     pos++;
     SkipWhitespace(line, ref pos, len);
     if (pos >= len) return false;

     if (!keyEscaped && EqualsLiteral(line, keyStart, keyLen, "rawLyricFile")) {
      string val;
      if (line[pos] == '"') {
       if (!ReadString(line, ref pos, len, sb, out val)) return false;
       rawFile = val.Trim();
      } else if (!SkipValue(line, ref pos, len)) {
       return false;
      }
     } else if (!keyEscaped && EqualsLiteral(line, keyStart, keyLen, "metadata")) {
      if (line[pos] == '[') {
       if (!ParseMetadataArray(line, ref pos, len, sb, titles, artists, ref album, ref durationSec)) return false;
      } else if (!SkipValue(line, ref pos, len)) {
       return false;
      }
     } else {
      if (!SkipValue(line, ref pos, len)) return false;
     }
    }

    return false;
   }

   static bool ParseMetadataArray(
    string line,
    ref int pos,
    int len,
    StringBuilder sb,
    List<string> titles,
    List<string> artists,
    ref string album,
    ref double durationSec) {

    if (pos >= len || line[pos] != '[') return false;
    pos++;

    while (pos < len) {
     SkipWhitespace(line, ref pos, len);
     if (pos >= len) return false;
     if (line[pos] == ']') {
      pos++;
      return true;
     }
     if (line[pos] == ',') {
      pos++;
      continue;
     }
     if (line[pos] != '[') {
      if (!SkipValue(line, ref pos, len)) return false;
      continue;
     }

     pos++; // enter pair '['
     SkipWhitespace(line, ref pos, len);
     if (pos >= len) return false;
     if (line[pos] == ']') {
      pos++;
      continue;
     }
     if (line[pos] != '"') {
      if (!SkipUntilArrayEnd(line, ref pos, len)) return false;
      continue;
     }

     int mKeyStart, mKeyLen;
     bool mKeyEscaped;
     if (!ScanRawString(line, ref pos, len, out mKeyStart, out mKeyLen, out mKeyEscaped)) return false;

     SkipWhitespace(line, ref pos, len);
     if (pos >= len || line[pos] != ',') {
      if (!SkipUntilArrayEnd(line, ref pos, len)) return false;
      continue;
     }
     pos++;
     SkipWhitespace(line, ref pos, len);
     if (pos >= len) return false;

     int fieldKind = 0; // 1=musicName, 2=artists, 3=album, 4=duration
     if (!mKeyEscaped) {
      if (EqualsLiteralIgnoreCase(line, mKeyStart, mKeyLen, "musicName")) fieldKind = 1;
      else if (EqualsLiteralIgnoreCase(line, mKeyStart, mKeyLen, "artists")) fieldKind = 2;
      else if (EqualsLiteralIgnoreCase(line, mKeyStart, mKeyLen, "album")) fieldKind = 3;
      else if (EqualsLiteralIgnoreCase(line, mKeyStart, mKeyLen, "duration")) fieldKind = 4;
     }

     if (fieldKind != 0 && line[pos] == '[') {
      pos++; // enter values '['
      while (pos < len) {
       SkipWhitespace(line, ref pos, len);
       if (pos >= len) return false;
       if (line[pos] == ']') {
        pos++;
        break;
       }
       if (line[pos] == ',') {
        pos++;
        continue;
       }
       string val = null;
       if (line[pos] == '"') {
        if (!ReadString(line, ref pos, len, sb, out val)) return false;
       } else if (fieldKind == 4) {
        if (!ReadPrimitiveToken(line, ref pos, len, out val)) return false;
       } else {
        if (!SkipValue(line, ref pos, len)) return false;
       }

       if (val != null) {
        string trimmed = val.Trim();
        if (trimmed.Length > 0) {
         if (fieldKind == 1) {
          titles.Add(trimmed);
         } else if (fieldKind == 2) {
          artists.Add(trimmed);
         } else if (fieldKind == 3) {
          if (album.Length == 0) album = trimmed;
         } else if (fieldKind == 4) {
          if (durationSec <= 0) {
           double parsedDur;
           if (double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out parsedDur) && parsedDur > 0) {
            durationSec = parsedDur > 1000 ? parsedDur / 1000.0 : parsedDur;
           }
          }
         }
        }
       }
      }
     } else {
      if (!SkipValue(line, ref pos, len)) return false;
     }

     if (!SkipUntilArrayEnd(line, ref pos, len)) return false;
    }

    return false;
   }

   static bool SkipUntilArrayEnd(string s, ref int pos, int len) {
    while (pos < len) {
     SkipWhitespace(s, ref pos, len);
     if (pos >= len) return false;
     if (s[pos] == ']') {
      pos++;
      return true;
     }
     if (s[pos] == ',') {
      pos++;
      continue;
     }
     if (!SkipValue(s, ref pos, len)) return false;
    }
    return false;
   }

   static void SkipWhitespace(string s, ref int pos, int len) {
    while (pos < len) {
     char c = s[pos];
     if (c == ' ' || c == '\t' || c == '\r' || c == '\n') pos++;
     else break;
    }
   }

   static bool ScanRawString(string s, ref int pos, int len, out int start, out int length, out bool hasEscape) {
    start = 0;
    length = 0;
    hasEscape = false;
    if (pos >= len || s[pos] != '"') return false;
    pos++;
    start = pos;
    while (pos < len) {
     char c = s[pos++];
     if (c == '"') {
      length = (pos - 1) - start;
      return true;
     }
     if (c == '\\') {
      hasEscape = true;
      if (pos >= len) return false;
      pos++;
     }
    }
    return false;
   }

   static bool ReadString(string s, ref int pos, int len, StringBuilder sb, out string result) {
    result = "";
    int start, length;
    bool hasEscape;
    if (!ScanRawString(s, ref pos, len, out start, out length, out hasEscape)) return false;
    if (length == 0) {
     result = "";
     return true;
    }
    if (!hasEscape) {
     result = s.Substring(start, length);
     return true;
    }
    sb.Length = 0;
    int end = start + length;
    int i = start;
    while (i < end) {
     char c = s[i++];
     if (c != '\\') {
      sb.Append(c);
      continue;
     }
     if (i >= end) return false;
     char esc = s[i++];
     switch (esc) {
      case '"': sb.Append('"'); break;
      case '\\': sb.Append('\\'); break;
      case '/': sb.Append('/'); break;
      case 'b': sb.Append('\b'); break;
      case 'f': sb.Append('\f'); break;
      case 'n': sb.Append('\n'); break;
      case 'r': sb.Append('\r'); break;
      case 't': sb.Append('\t'); break;
      case 'u':
       if (i + 4 > end) return false;
       int code = 0;
       for (int h = 0; h < 4; h++) {
        int digit = HexVal(s[i++]);
        if (digit < 0) return false;
        code = (code << 4) | digit;
       }
       sb.Append((char)code);
       break;
      default:
       sb.Append(esc);
       break;
     }
    }
    result = sb.ToString();
    return true;
   }

   static int HexVal(char c) {
    if (c >= '0' && c <= '9') return c - '0';
    if (c >= 'a' && c <= 'f') return c - 'a' + 10;
    if (c >= 'A' && c <= 'F') return c - 'A' + 10;
    return -1;
   }

   static bool ReadPrimitiveToken(string s, ref int pos, int len, out string token) {
    int start = pos;
    while (pos < len) {
     char c = s[pos];
     if (c == ',' || c == ']' || c == '}' || c == ' ' || c == '\t' || c == '\r' || c == '\n') break;
     pos++;
    }
    token = s.Substring(start, pos - start);
    return pos > start;
   }

   static bool SkipValue(string s, ref int pos, int len) {
    SkipWhitespace(s, ref pos, len);
    if (pos >= len) return false;
    char c = s[pos];
    if (c == '"') {
     int dummyStart, dummyLen;
     bool dummyEsc;
     return ScanRawString(s, ref pos, len, out dummyStart, out dummyLen, out dummyEsc);
    }
    if (c == '{') {
     pos++;
     int depth = 1;
     while (pos < len && depth > 0) {
      char ch = s[pos++];
      if (ch == '"') {
       pos--;
       int ds, dl;
       bool de;
       if (!ScanRawString(s, ref pos, len, out ds, out dl, out de)) return false;
      } else if (ch == '{') {
       depth++;
      } else if (ch == '}') {
       depth--;
      }
     }
     return depth == 0;
    }
    if (c == '[') {
     pos++;
     int depth = 1;
     while (pos < len && depth > 0) {
      char ch = s[pos++];
      if (ch == '"') {
       pos--;
       int ds, dl;
       bool de;
       if (!ScanRawString(s, ref pos, len, out ds, out dl, out de)) return false;
      } else if (ch == '[') {
       depth++;
      } else if (ch == ']') {
       depth--;
      }
     }
     return depth == 0;
    }
    int start = pos;
    while (pos < len) {
     char ch = s[pos];
     if (ch == ',' || ch == ']' || ch == '}' || ch == ' ' || ch == '\t' || ch == '\r' || ch == '\n') break;
     pos++;
    }
    return pos > start;
   }

   static bool EqualsLiteral(string s, int start, int length, string literal) {
    if (length != literal.Length) return false;
    for (int i = 0; i < length; i++) {
     if (s[start + i] != literal[i]) return false;
    }
    return true;
   }

   static bool EqualsLiteralIgnoreCase(string s, int start, int length, string literal) {
    if (length != literal.Length) return false;
    for (int i = 0; i < length; i++) {
     char a = s[start + i];
     char b = literal[i];
     if (a == b) continue;
     if (a >= 'A' && a <= 'Z') a = (char)(a + 32);
     if (b >= 'A' && b <= 'Z') b = (char)(b + 32);
     if (a != b) return false;
    }
    return true;
   }
  }

  static string EscapeRelativePath(string rawFile) {
   string[] segments = (rawFile ?? "").TrimStart('/').Split('/');
   for (int i = 0; i < segments.Length; i++) {
    segments[i] = Uri.EscapeDataString(segments[i]);
   }
   return string.Join("/", segments);
  }

  async Task<LyricDocument> FetchTtmlAsync(AmllIndexEntry entry, CancellationToken cancellationToken) {
   string url = rawBaseUrl + EscapeRelativePath(entry.RawLyricFile);
   using (var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(8)))
   using (var linked = CancellationTokenSource.CreateLinkedTokenSource(disposeCts.Token, cancellationToken, timeoutCts.Token))
   using (var req = new HttpRequestMessage(HttpMethod.Get, url))
   using (HttpResponseMessage resp = await client.SendAsync(req, linked.Token).ConfigureAwait(false)) {
    if (!resp.IsSuccessStatusCode) return null;
    string xml = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
    if (string.IsNullOrWhiteSpace(xml)) return null;
    try {
     LyricDocument doc = TtmlParser.Parse(xml, "");
     if (doc != null && doc.Lines != null && doc.Lines.Count > 0) {
      doc.ProviderId = ProviderId;
      return doc;
     }
    } catch (Exception ex) {
     if (ex is OperationCanceledException) throw;
    }
    return null;
   }
  }

  async Task<List<MatchedEntry>> ScanDirectFromHttpAsync(LyricsMetadata target, CancellationToken cancellationToken) {
   using (var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
   using (var linked = CancellationTokenSource.CreateLinkedTokenSource(disposeCts.Token, cancellationToken, timeoutCts.Token))
   using (var req = new HttpRequestMessage(HttpMethod.Get, indexUrl))
   using (HttpResponseMessage resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, linked.Token).ConfigureAwait(false)) {
    if (!resp.IsSuccessStatusCode) return new List<MatchedEntry>();
    using (Stream stream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
    using (var reader = new StreamReader(stream, Encoding.UTF8, true, 65536)) {
     return ScanIndexReader(reader, target, linked.Token);
    }
   }
  }

  public async Task<LyricDocument> FetchBestAsync(TrackSnapshot track, CancellationToken cancellationToken) {
   cancellationToken.ThrowIfCancellationRequested();
   if (track == null) return null;
   LyricsMetadata metadata = LyricsMetadata.FromTrack(track);
   if (metadata.Title.Length == 0 || metadata.Artist.Length == 0) return null;

   string indexPath = await EnsureIndexFileAsync(cancellationToken).ConfigureAwait(false);
   List<MatchedEntry> matches;
   if (!string.IsNullOrEmpty(indexPath) && File.Exists(indexPath)) {
    matches = await Task.Run(() => ScanIndexFile(indexPath, metadata, cancellationToken), cancellationToken).ConfigureAwait(false);
   } else {
    try {
     matches = await ScanDirectFromHttpAsync(metadata, cancellationToken).ConfigureAwait(false);
    } catch (OperationCanceledException) {
     if (cancellationToken.IsCancellationRequested) throw;
     return null;
    } catch (Exception) {
     return null;
    }
   }
   if (matches == null || matches.Count == 0) return null;

   var candidates = new List<OnlineMatchCandidate>();
   for (int i = 0; i < matches.Count; i++) {
    cancellationToken.ThrowIfCancellationRequested();
    AmllIndexEntry entry = matches[i].Entry;
    LyricDocument doc;
    try {
     doc = await FetchTtmlAsync(entry, cancellationToken).ConfigureAwait(false);
    } catch (OperationCanceledException) {
     if (cancellationToken.IsCancellationRequested) throw;
     doc = null;
    } catch (Exception) {
     doc = null;
    }
    if (doc != null && doc.Lines != null && doc.Lines.Count > 0) {
     candidates.Add(new OnlineMatchCandidate {
      Title = entry.Title,
      Artist = entry.Artist,
      Album = entry.Album,
      DurationSeconds = entry.DurationSeconds,
      Document = doc
     });
    }
   }

   LyricDocument best = OnlineMatchScorer.SelectBest(candidates, metadata, true);
   if (best != null) best.ProviderId = ProviderId;
   return best;
  }

  public void Dispose() {
   lock (indexGate) {
    disposed = true;
   }
   try {
    disposeCts.Cancel();
   } catch (Exception) {
   }
   disposeCts.Dispose();
   client.Dispose();
   if (deleteCacheOnDispose) {
    TryDeleteFile(indexCachePath);
   }
  }
 }
}
