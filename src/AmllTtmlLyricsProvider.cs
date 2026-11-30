using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace AMLyrics {
 public sealed class AmllTtmlLyricsProvider : IOnlineLyricsSource {
  public const string DefaultIndexUrl = "https://raw.githubusercontent.com/Steve-xmh/amll-ttml-db/main/metadata/raw-lyrics-index.jsonl";
  public const string DefaultRawBaseUrl = "https://raw.githubusercontent.com/Steve-xmh/amll-ttml-db/main/raw-lyrics/";

  sealed class AmllIndexEntry {
   public string RawLyricFile = "";
   public string Title = "";
   public string Artist = "";
   public string Album = "";
   public double DurationSeconds;
  }

  sealed class AmllIndexData {
   public Dictionary<string, List<AmllIndexEntry>> ByTitle = new Dictionary<string, List<AmllIndexEntry>>(StringComparer.Ordinal);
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
  readonly object indexGate = new object();
  readonly CancellationTokenSource disposeCts = new CancellationTokenSource();

  AmllIndexData cachedIndex;
  DateTime indexExpiresUtc = DateTime.MinValue;
  Task<AmllIndexData> inFlightIndexTask;
  bool disposed;

  public string ProviderId { get { return "amll"; } }
  public string DisplayName { get { return "AMLL 逐字库"; } }

  public AmllTtmlLyricsProvider()
   : this(new HttpClientHandler {
    AllowAutoRedirect = true,
    UseCookies = false,
    UseDefaultCredentials = false,
    AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
   }, null, null) {
  }

  public AmllTtmlLyricsProvider(HttpMessageHandler handler, string indexUrl = null, string rawBaseUrl = null) {
   ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
   client = new HttpClient(handler, true) {
    Timeout = TimeSpan.FromSeconds(20),
    MaxResponseContentBufferSize = 32 * 1024 * 1024
   };
   client.DefaultRequestHeaders.UserAgent.ParseAdd("AMDesktopLyrics/0.2");
   this.indexUrl = string.IsNullOrWhiteSpace(indexUrl) ? DefaultIndexUrl : indexUrl.Trim();
   string rawBase = string.IsNullOrWhiteSpace(rawBaseUrl) ? DefaultRawBaseUrl : rawBaseUrl.Trim();
   this.rawBaseUrl = rawBase.EndsWith("/", StringComparison.Ordinal) ? rawBase : (rawBase + "/");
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

  Task<AmllIndexData> EnsureIndexAsync(CancellationToken cancellationToken) {
   cancellationToken.ThrowIfCancellationRequested();
   Task<AmllIndexData> taskToAwait;
   lock (indexGate) {
    if (disposed) return Task.FromResult<AmllIndexData>(null);
    if (cachedIndex != null && DateTime.UtcNow < indexExpiresUtc) {
     return Task.FromResult(cachedIndex);
    }
    if (inFlightIndexTask == null) {
     inFlightIndexTask = LoadIndexCoreAsync();
    }
    taskToAwait = inFlightIndexTask;
   }
   return AwaitWithCancellation(taskToAwait, cancellationToken);
  }

  public void PrewarmIndex() {
   try {
    lock (indexGate) {
     if (disposed) return;
     if (cachedIndex != null && DateTime.UtcNow < indexExpiresUtc) return;
     if (inFlightIndexTask == null) {
      inFlightIndexTask = LoadIndexCoreAsync();
     }
    }
   } catch { }
  }

  async Task<AmllIndexData> LoadIndexCoreAsync() {
   try {
    using (var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(12)))
    using (var linked = CancellationTokenSource.CreateLinkedTokenSource(disposeCts.Token, timeoutCts.Token))
    using (var req = new HttpRequestMessage(HttpMethod.Get, indexUrl))
    using (HttpResponseMessage resp = await client.SendAsync(req, linked.Token).ConfigureAwait(false)) {
     if (!resp.IsSuccessStatusCode) {
      ClearInFlight();
      return null;
     }
     string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
     AmllIndexData parsed = ParseIndexJsonl(body);
     lock (indexGate) {
      cachedIndex = parsed;
      indexExpiresUtc = DateTime.UtcNow.AddHours(6);
      inFlightIndexTask = null;
     }
     return parsed;
    }
   } catch (Exception) {
    ClearInFlight();
    return null;
   }
  }

  void ClearInFlight() {
   lock (indexGate) {
    inFlightIndexTask = null;
   }
  }

  static AmllIndexData ParseIndexJsonl(string jsonl) {
   var data = new AmllIndexData();
   if (string.IsNullOrWhiteSpace(jsonl)) return data;

   var serializer = new JavaScriptSerializer { MaxJsonLength = 4 * 1024 * 1024 };
   using (var reader = new StringReader(jsonl)) {
    string line;
    while ((line = reader.ReadLine()) != null) {
     string trimmed = line.Trim();
     if (trimmed.Length == 0 || trimmed[0] != '{') continue;

     Dictionary<string, object> obj;
     try {
      obj = serializer.DeserializeObject(trimmed) as Dictionary<string, object>;
     } catch (Exception) {
      continue;
     }
     if (obj == null) continue;

     string rawFile = OnlineJsonHelper.GetString(obj, "rawLyricFile").Trim();
     if (rawFile.Length == 0) continue;

     object[] metadataArr = OnlineJsonHelper.GetArray(obj, "metadata");
     if (metadataArr == null || metadataArr.Length == 0) continue;

     var titles = new List<string>();
     var artists = new List<string>();
     string album = "";
     double durationSec = 0;

     for (int i = 0; i < metadataArr.Length; i++) {
      object[] pair = ToObjectArray(metadataArr[i]);
      if (pair == null || pair.Length < 2 || pair[0] == null) continue;
      string key = Convert.ToString(pair[0], CultureInfo.InvariantCulture) ?? "";
      object[] values = ToObjectArray(pair[1]);
      if (values == null || values.Length == 0) continue;

      if (string.Equals(key, "musicName", StringComparison.OrdinalIgnoreCase)) {
       for (int v = 0; v < values.Length; v++) {
        string s = values[v] != null ? (Convert.ToString(values[v], CultureInfo.InvariantCulture) ?? "").Trim() : "";
        if (s.Length > 0) titles.Add(s);
       }
      } else if (string.Equals(key, "artists", StringComparison.OrdinalIgnoreCase)) {
       for (int v = 0; v < values.Length; v++) {
        string s = values[v] != null ? (Convert.ToString(values[v], CultureInfo.InvariantCulture) ?? "").Trim() : "";
        if (s.Length > 0) artists.Add(s);
       }
      } else if (string.Equals(key, "album", StringComparison.OrdinalIgnoreCase)) {
       if (album.Length == 0 && values[0] != null) {
        album = (Convert.ToString(values[0], CultureInfo.InvariantCulture) ?? "").Trim();
       }
      } else if (string.Equals(key, "duration", StringComparison.OrdinalIgnoreCase)) {
       if (durationSec <= 0 && values[0] != null) {
        double parsedDur;
        if (double.TryParse(Convert.ToString(values[0], CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out parsedDur) && parsedDur > 0) {
         durationSec = parsedDur > 1000 ? parsedDur / 1000.0 : parsedDur;
        }
       }
      }
     }

     if (titles.Count == 0 || artists.Count == 0) continue;
     string joinedArtist = string.Join(" / ", artists);

     for (int t = 0; t < titles.Count; t++) {
      string title = titles[t];
      var entry = new AmllIndexEntry {
       RawLyricFile = rawFile,
       Title = title,
       Artist = joinedArtist,
       Album = album,
       DurationSeconds = durationSec
      };
      AddToIndex(data.ByTitle, LyricsMetadata.Normalize(title), entry);
      string strippedKey = LyricsMetadata.Normalize(OnlineMatchScorer.StripVersionSuffixes(title));
      if (strippedKey.Length > 0) {
       AddToIndex(data.ByTitle, strippedKey, entry);
      }
     }
    }
   }

   return data;
  }

  static object[] ToObjectArray(object value) {
   if (value == null) return null;
   var arr = value as object[];
   if (arr != null) return arr;
   var list = value as System.Collections.ArrayList;
   return list != null ? list.ToArray() : null;
  }

  static void AddToIndex(Dictionary<string, List<AmllIndexEntry>> dict, string key, AmllIndexEntry entry) {
   if (string.IsNullOrEmpty(key)) return;
   List<AmllIndexEntry> bucket;
   if (!dict.TryGetValue(key, out bucket)) {
    bucket = new List<AmllIndexEntry>();
    dict[key] = bucket;
   }
   bucket.Add(entry);
  }

  static List<MatchedEntry> FindMatches(AmllIndexData index, LyricsMetadata target) {
   var result = new List<MatchedEntry>();
   if (index == null || index.ByTitle == null || target == null) return result;

   var pool = new List<AmllIndexEntry>();
   var seenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

   string exactKey = LyricsMetadata.Normalize(target.Title);
   string strippedKey = LyricsMetadata.Normalize(OnlineMatchScorer.StripVersionSuffixes(target.Title));

   CollectBucket(index.ByTitle, exactKey, pool, seenFiles);
   if (strippedKey.Length > 0 && !string.Equals(strippedKey, exactKey, StringComparison.Ordinal)) {
    CollectBucket(index.ByTitle, strippedKey, pool, seenFiles);
   }

   if (pool.Count == 0) return result;

   string normTargetAlbum = LyricsMetadata.Normalize(target.Album);
   for (int i = 0; i < pool.Count; i++) {
    AmllIndexEntry entry = pool[i];
    bool exactTitle;
    int matchTier;
    if (!OnlineMatchScorer.IsTrackMatch(entry.Title, entry.Artist, entry.DurationSeconds, target, true, out exactTitle, out matchTier)) {
     continue;
    }

    bool albumMatch = normTargetAlbum.Length > 0 && string.Equals(LyricsMetadata.Normalize(entry.Album), normTargetAlbum, StringComparison.Ordinal);
    bool hasDuration = entry.DurationSeconds > 0 && target.Duration > 0;
    double delta = hasDuration ? Math.Abs(entry.DurationSeconds - target.Duration) : double.MaxValue;

    result.Add(new MatchedEntry {
     Entry = entry,
     ExactTitle = exactTitle,
     AlbumMatch = albumMatch,
     MatchTier = matchTier,
     HasDuration = hasDuration,
     DurationDelta = delta
    });
   }

   return result
    .OrderBy(m => m.MatchTier)
    .ThenByDescending(m => m.ExactTitle)
    .ThenByDescending(m => m.AlbumMatch)
    .ThenByDescending(m => m.HasDuration)
    .ThenBy(m => m.DurationDelta)
    .Take(3)
    .ToList();
  }

  static void CollectBucket(
   Dictionary<string, List<AmllIndexEntry>> dict,
   string key,
   List<AmllIndexEntry> pool,
   HashSet<string> seenFiles) {

   if (string.IsNullOrEmpty(key)) return;
   List<AmllIndexEntry> bucket;
   if (!dict.TryGetValue(key, out bucket) || bucket == null) return;
   for (int i = 0; i < bucket.Count; i++) {
    AmllIndexEntry e = bucket[i];
    if (e != null && seenFiles.Add(e.RawLyricFile)) {
     pool.Add(e);
    }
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

  public async Task<LyricDocument> FetchBestAsync(TrackSnapshot track, CancellationToken cancellationToken) {
   cancellationToken.ThrowIfCancellationRequested();
   if (track == null) return null;
   LyricsMetadata metadata = LyricsMetadata.FromTrack(track);
   if (metadata.Title.Length == 0 || metadata.Artist.Length == 0) return null;

   AmllIndexData index = await EnsureIndexAsync(cancellationToken).ConfigureAwait(false);
   if (index == null) return null;

   List<MatchedEntry> matches = FindMatches(index, metadata);
   if (matches.Count == 0) return null;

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
  }
 }
}
