using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AMLyrics {
 public sealed class KugouLyricsProvider : IOnlineLyricsSource {
  sealed class KugouCandidateHit {
   public string Id = "";
   public string AccessKey = "";
   public string Title = "";
   public string Artist = "";
   public double DurationSeconds;
   public double Score;
   public bool ExactTitle;
   public int MatchTier;
  }

  readonly HttpClient client;

  public string ProviderId { get { return "kugou"; } }
  public string DisplayName { get { return "酷狗音乐"; } }

  public KugouLyricsProvider()
   : this(new HttpClientHandler {
    AllowAutoRedirect = false,
    UseCookies = false,
    UseDefaultCredentials = false,
    AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
   }, true) {
  }

  public KugouLyricsProvider(HttpMessageHandler handler)
   : this(handler, true) {
  }

  internal KugouLyricsProvider(HttpMessageHandler handler, bool disposeHandler) {
   ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
   client = new HttpClient(handler, disposeHandler) {
    Timeout = TimeSpan.FromSeconds(10),
    MaxResponseContentBufferSize = 4 * 1024 * 1024
   };
   client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36");
  }

  async Task<string> GetStringAsync(string url, CancellationToken token) {
   using (var req = new HttpRequestMessage(HttpMethod.Get, url)) {
    using (HttpResponseMessage resp = await client.SendAsync(req, token).ConfigureAwait(false)) {
     if (resp.StatusCode == HttpStatusCode.NotFound) return null;
     if (!resp.IsSuccessStatusCode) return null;
     return await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
    }
   }
  }

  async Task<List<KugouCandidateHit>> SearchCandidatesAsync(LyricsMetadata metadata, string queryTitle, string queryArtist, CancellationToken token) {
   string q = (queryTitle + " " + queryArtist).Trim();
   long durationMs = metadata.Duration > 0 ? (long)Math.Round(metadata.Duration * 1000.0) : 0;
   string url = "https://lyrics.kugou.com/search?ver=1&man=yes&client=pc&keyword=" +
    Uri.EscapeDataString(q) + "&duration=" + durationMs.ToString(CultureInfo.InvariantCulture);

   string json = await GetStringAsync(url, token).ConfigureAwait(false);
   if (string.IsNullOrWhiteSpace(json)) return new List<KugouCandidateHit>();

   Dictionary<string, object> root;
   try {
    root = OnlineJsonHelper.DeserializeDict(json);
   } catch (Exception) {
    return new List<KugouCandidateHit>();
   }
   if (root == null) return new List<KugouCandidateHit>();

   object[] candidates = OnlineJsonHelper.GetArray(root, "candidates");
   if (candidates == null || candidates.Length == 0) return new List<KugouCandidateHit>();

   var hits = new List<KugouCandidateHit>();
   for (int i = 0; i < candidates.Length; i++) {
    var item = candidates[i] as Dictionary<string, object>;
    if (item == null) continue;

    string id = OnlineJsonHelper.GetString(item, "id");
    string accesskey = OnlineJsonHelper.GetString(item, "accesskey");
    if (id.Length == 0 || accesskey.Length == 0) continue;

    string song = OnlineJsonHelper.GetString(item, "song");
    string singer = OnlineJsonHelper.GetString(item, "singer");
    double rawDur = OnlineJsonHelper.GetDouble(item, "duration");
    double durationSec = rawDur > 1000 ? rawDur / 1000.0 : rawDur;
    double score = OnlineJsonHelper.GetDouble(item, "score");

    bool exactTitle;
    int matchTier;
    if (!OnlineMatchScorer.IsTrackMatch(song, singer, durationSec, metadata, false, out exactTitle, out matchTier)) {
     continue;
    }

    hits.Add(new KugouCandidateHit {
     Id = id,
     AccessKey = accesskey,
     Title = song,
     Artist = singer,
     DurationSeconds = durationSec,
     Score = score,
     ExactTitle = exactTitle,
     MatchTier = matchTier
    });
   }

   return hits
    .OrderBy(h => h.MatchTier)
    .ThenByDescending(h => h.ExactTitle)
    .ThenBy(h => Math.Abs(h.DurationSeconds - metadata.Duration))
    .ThenByDescending(h => h.Score)
    .Take(3)
    .ToList();
  }

  static string DecodeLrcContentIfBase64(string content) {
   if (string.IsNullOrWhiteSpace(content)) return "";
   string trimmed = content.Trim();
   if (trimmed.IndexOf('[') >= 0 && trimmed.IndexOf(']') >= 0) {
    return trimmed;
   }
   try {
    byte[] bytes = Convert.FromBase64String(trimmed);
    string decoded = Encoding.UTF8.GetString(bytes);
    if (decoded.Length > 0 && decoded[0] == '\uFEFF') decoded = decoded.Substring(1);
    return decoded;
   } catch (FormatException) {
    return trimmed;
   }
  }

  async Task<LyricDocument> DownloadLyricsAsync(KugouCandidateHit hit, CancellationToken token) {
   LyricDocument krcDoc = null;
   string krcUrl = "https://lyrics.kugou.com/download?ver=1&client=pc&id=" +
    Uri.EscapeDataString(hit.Id) + "&accesskey=" + Uri.EscapeDataString(hit.AccessKey) + "&fmt=krc&charset=utf8";
   string krcJson = await GetStringAsync(krcUrl, token).ConfigureAwait(false);
   if (!string.IsNullOrWhiteSpace(krcJson)) {
    try {
     Dictionary<string, object> dict = OnlineJsonHelper.DeserializeDict(krcJson);
     string content = OnlineJsonHelper.GetString(dict, "content");
     if (!string.IsNullOrWhiteSpace(content)) {
      krcDoc = KrcParser.Parse(content, "");
     }
    } catch (Exception ex) {
     if (ex is OperationCanceledException) throw;
     krcDoc = null;
    }
   }

   if (krcDoc != null && krcDoc.IsSynchronized && krcDoc.IsWordSynchronized && krcDoc.Lines.Count > 0) {
    krcDoc.ProviderId = ProviderId;
    return krcDoc;
   }

   LyricDocument lrcDoc = null;
   string lrcUrl = "https://lyrics.kugou.com/download?ver=1&client=pc&id=" +
    Uri.EscapeDataString(hit.Id) + "&accesskey=" + Uri.EscapeDataString(hit.AccessKey) + "&fmt=lrc&charset=utf8";
   string lrcJson = await GetStringAsync(lrcUrl, token).ConfigureAwait(false);
   if (!string.IsNullOrWhiteSpace(lrcJson)) {
    try {
     Dictionary<string, object> dict = OnlineJsonHelper.DeserializeDict(lrcJson);
     string content = OnlineJsonHelper.GetString(dict, "content");
     string decoded = DecodeLrcContentIfBase64(content);
     if (!string.IsNullOrWhiteSpace(decoded)) {
      lrcDoc = LrcParser.Parse(decoded, "");
     }
    } catch (Exception ex) {
     if (ex is OperationCanceledException) throw;
     lrcDoc = null;
    }
   }

   if (krcDoc != null && krcDoc.IsSynchronized && krcDoc.Lines.Count > 0) {
    krcDoc.ProviderId = ProviderId;
    return krcDoc;
   }
   if (lrcDoc != null && lrcDoc.Lines.Count > 0) {
    lrcDoc.ProviderId = ProviderId;
    return lrcDoc;
   }
   return krcDoc;
  }

  public async Task<LyricDocument> FetchBestAsync(TrackSnapshot track, CancellationToken cancellationToken) {
   cancellationToken.ThrowIfCancellationRequested();
   if (track == null) return null;
   LyricsMetadata metadata = LyricsMetadata.FromTrack(track);
   if (metadata.Title.Length == 0 || metadata.Artist.Length == 0 || metadata.Duration <= 0) return null;

   List<KugouCandidateHit> hits = await SearchCandidatesAsync(metadata, metadata.Title, metadata.Artist, cancellationToken).ConfigureAwait(false);
   if (hits.Count == 0) {
    string simpTitle = LyricsMetadata.ChineseScript(metadata.Title, false);
    string simpArtist = LyricsMetadata.ChineseScript(metadata.Artist, false);
    if (!string.Equals(simpTitle, metadata.Title, StringComparison.Ordinal) ||
        !string.Equals(simpArtist, metadata.Artist, StringComparison.Ordinal)) {
     hits = await SearchCandidatesAsync(metadata, simpTitle, simpArtist, cancellationToken).ConfigureAwait(false);
    }
   }
   if (hits.Count == 0) return null;

   var fetchTasks = new Task<LyricDocument>[hits.Count];
   for (int i = 0; i < hits.Count; i++) {
    fetchTasks[i] = DownloadLyricsAsync(hits[i], cancellationToken);
   }
   LyricDocument[] docs = await Task.WhenAll(fetchTasks).ConfigureAwait(false);
   var candidates = new List<OnlineMatchCandidate>();
   for (int i = 0; i < hits.Count; i++) {
    LyricDocument doc = docs[i];
    if (doc != null && doc.Lines != null && doc.Lines.Count > 0) {
     candidates.Add(new OnlineMatchCandidate {
      Title = hits[i].Title,
      Artist = hits[i].Artist,
      Album = "",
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
}
