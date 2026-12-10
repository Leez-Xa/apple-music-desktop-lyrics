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
 public sealed class AppleMusicCacheLyricsProvider : ILyricsProvider, IDisposable {
  public const string CacheProviderId = "apple_cache";
  public const string CacheDisplayName = "Apple Music 原生缓存";

  const double DurationToleranceWithMetadataSeconds = 2.5;
  const double DurationToleranceRecencyFallbackSeconds = 2.0;
  const double RecencyFallbackWindowSeconds = 15.0;
  const int MaxCandidateFilesToInspect = 32;
  const int MaxMatchedFileEntries = 64;
  const int DefaultDebounceMs = 200;

  sealed class MatchedFileRecord {
   public string TrackKey;
   public long LastWriteTicks;
  }

  static readonly Regex SongIdFileRegex = new Regex(@"^(\d+)(?:\[\d+\])?\.json$", RegexOptions.IgnoreCase);

  readonly string customCacheRoot;
  readonly object gate = new object();
  readonly Dictionary<string, MatchedFileRecord> matchedFileToTrackKey = new Dictionary<string, MatchedFileRecord>(StringComparer.OrdinalIgnoreCase);
  readonly LinkedList<string> matchedFileOrder = new LinkedList<string>();
  readonly Dictionary<string, LinkedListNode<string>> matchedFileNodes = new Dictionary<string, LinkedListNode<string>>(StringComparer.OrdinalIgnoreCase);

  FileSystemWatcher watcher;
  Timer debounceTimer;
  TrackSnapshot activeTrack;
  LyricDocument activeOnlineDoc;
  string lastNotifiedTrackKey = "";
  string lastNotifiedFileStamp = "";
  bool disposed;

  public event Action<TrackSnapshot, LyricDocument> NativeCacheArrived;

  public bool IsWatching {
   get {
    lock (gate) return watcher != null;
   }
  }

  public AppleMusicCacheLyricsProvider(string customCacheRoot = null) {
   this.customCacheRoot = string.IsNullOrWhiteSpace(customCacheRoot) ? null : customCacheRoot.Trim();
  }

  public string ResolveCacheRoot() {
   if (!string.IsNullOrEmpty(customCacheRoot)) {
    return Directory.Exists(customCacheRoot) ? customCacheRoot : null;
   }
   try {
    string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    if (string.IsNullOrWhiteSpace(localAppData)) return null;
    string packagesDir = Path.Combine(localAppData, "Packages");
    if (!Directory.Exists(packagesDir)) return null;

    string[] matches = Directory.GetDirectories(packagesDir, "AppleInc.AppleMusicWin_*");
    for (int i = 0; i < matches.Length; i++) {
     string candidate = Path.Combine(matches[i], "AC", "INetCache");
     if (Directory.Exists(candidate)) return candidate;
    }
   } catch (Exception) {
   }
   return null;
  }

  public void SetActiveTrack(TrackSnapshot track, LyricDocument existingOnlineDoc = null) {
   bool shouldScan = false;
   lock (gate) {
    string prevKey = activeTrack != null ? activeTrack.Key : "";
    string nextKey = track != null ? track.Key : "";
    activeTrack = track;
    activeOnlineDoc = existingOnlineDoc;
    if (!string.Equals(prevKey, nextKey, StringComparison.Ordinal)) {
     lastNotifiedTrackKey = "";
     lastNotifiedFileStamp = "";
    }
    if (existingOnlineDoc != null && watcher != null && track != null &&
        !string.Equals(lastNotifiedTrackKey, nextKey, StringComparison.Ordinal)) {
     shouldScan = true;
    }
   }
   if (shouldScan) {
    ScheduleDebouncedScan();
   }
  }

  public void StartWatching() {
   lock (gate) {
    if (disposed || watcher != null) return;
    string root = ResolveCacheRoot();
    if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return;
    try {
     var fsw = new FileSystemWatcher(root, "*.json") {
      IncludeSubdirectories = true,
      NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.CreationTime | NotifyFilters.Size
     };
     fsw.Created += OnWatcherEvent;
     fsw.Changed += OnWatcherEvent;
     fsw.Renamed += OnWatcherRenamed;
     fsw.Error += OnWatcherError;
     fsw.EnableRaisingEvents = true;
     watcher = fsw;
    } catch (Exception) {
     StopWatchingLocked();
    }
   }
  }

  public void StopWatching() {
   lock (gate) {
    StopWatchingLocked();
   }
  }

  void StopWatchingLocked() {
   if (watcher != null) {
    try {
     watcher.EnableRaisingEvents = false;
     watcher.Created -= OnWatcherEvent;
     watcher.Changed -= OnWatcherEvent;
     watcher.Renamed -= OnWatcherRenamed;
     watcher.Error -= OnWatcherError;
     watcher.Dispose();
    } catch (Exception) {
    }
    watcher = null;
   }
   if (debounceTimer != null) {
    try {
     debounceTimer.Dispose();
    } catch (Exception) {
    }
    debounceTimer = null;
   }
  }

  void OnWatcherEvent(object sender, FileSystemEventArgs e) {
   if (e == null || string.IsNullOrEmpty(e.Name)) return;
   ScheduleDebouncedScan();
  }

  void OnWatcherRenamed(object sender, RenamedEventArgs e) {
   if (e == null || string.IsNullOrEmpty(e.Name)) return;
   ScheduleDebouncedScan();
  }

  void OnWatcherError(object sender, ErrorEventArgs e) {
   ScheduleDebouncedScan();
  }

  void ScheduleDebouncedScan() {
   lock (gate) {
    if (disposed || watcher == null || activeTrack == null) return;
    if (debounceTimer == null) {
     debounceTimer = new Timer(OnDebounceElapsed, null, DefaultDebounceMs, Timeout.Infinite);
    } else {
     try {
      debounceTimer.Change(DefaultDebounceMs, Timeout.Infinite);
     } catch (ObjectDisposedException) {
     }
    }
   }
  }

  void OnDebounceElapsed(object state) {
   TrackSnapshot track;
   LyricDocument onlineDoc;
   lock (gate) {
    if (disposed || activeTrack == null) return;
    track = activeTrack;
    onlineDoc = activeOnlineDoc;
   }

   string matchedStamp;
   LyricDocument doc = TryGetCachedLyricsInternal(track, onlineDoc, out matchedStamp);
   if (doc == null) return;

   Action<TrackSnapshot, LyricDocument> handler;
   lock (gate) {
    if (disposed || activeTrack == null || !string.Equals(activeTrack.Key, track.Key, StringComparison.Ordinal)) {
     return;
    }
    if (string.Equals(lastNotifiedTrackKey, track.Key, StringComparison.Ordinal) &&
        string.Equals(lastNotifiedFileStamp, matchedStamp, StringComparison.Ordinal)) {
     return;
    }
    lastNotifiedTrackKey = track.Key;
    lastNotifiedFileStamp = matchedStamp;
    handler = NativeCacheArrived;
   }

   if (handler != null) {
    try {
     handler(track, doc);
    } catch (Exception) {
    }
   }
  }

  public Task<LyricDocument> GetAsync(TrackSnapshot track, CancellationToken cancellationToken) {
   cancellationToken.ThrowIfCancellationRequested();
   LyricDocument doc = TryGetCachedLyrics(track);
   return Task.FromResult(doc);
  }

  public LyricDocument TryGetCachedLyrics(TrackSnapshot track, LyricDocument existingOnlineDoc = null) {
   string stamp;
   return TryGetCachedLyricsInternal(track, existingOnlineDoc, out stamp);
  }

  sealed class CandidateFileInfo {
   public string FullPath;
   public DateTime LastWriteUtc;
  }

  void RecordMatchedFileLocked(string fullPath, string trackKey, long lastWriteTicks) {
   if (string.IsNullOrEmpty(fullPath) || string.IsNullOrEmpty(trackKey)) return;
   matchedFileToTrackKey[fullPath] = new MatchedFileRecord {
    TrackKey = trackKey,
    LastWriteTicks = lastWriteTicks
   };
   LinkedListNode<string> node;
   if (matchedFileNodes.TryGetValue(fullPath, out node)) {
    if (!ReferenceEquals(node, matchedFileOrder.First)) {
     matchedFileOrder.Remove(node);
     matchedFileOrder.AddFirst(node);
    }
   } else {
    node = matchedFileOrder.AddFirst(fullPath);
    matchedFileNodes[fullPath] = node;
   }
   while (matchedFileToTrackKey.Count > MaxMatchedFileEntries && matchedFileOrder.Last != null) {
    string oldestPath = matchedFileOrder.Last.Value;
    matchedFileOrder.RemoveLast();
    matchedFileNodes.Remove(oldestPath);
    matchedFileToTrackKey.Remove(oldestPath);
   }
  }

  LyricDocument TryGetCachedLyricsInternal(TrackSnapshot track, LyricDocument existingOnlineDoc, out string matchedStamp) {
   matchedStamp = "";
   if (track == null || string.IsNullOrWhiteSpace(track.Title)) return null;

   string root = ResolveCacheRoot();
   if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return null;

   List<CandidateFileInfo> lyricFiles = EnumerateLyricCacheFiles(root);
   if (lyricFiles.Count == 0) return null;

   HashSet<string> boundPaths = null;
   lock (gate) {
    foreach (var kv in matchedFileToTrackKey) {
     if (kv.Value != null && string.Equals(kv.Value.TrackKey, track.Key, StringComparison.Ordinal)) {
      if (boundPaths == null) boundPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
      boundPaths.Add(kv.Key);
     }
    }
   }

   var candidatesToInspect = new List<CandidateFileInfo>(Math.Min(lyricFiles.Count, MaxCandidateFilesToInspect + (boundPaths != null ? boundPaths.Count : 0)));
   HashSet<string> addedPaths = null;
   if (boundPaths != null) {
    addedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    for (int i = 0; i < lyricFiles.Count; i++) {
     CandidateFileInfo fi = lyricFiles[i];
     if (boundPaths.Contains(fi.FullPath) && addedPaths.Add(fi.FullPath)) {
      candidatesToInspect.Add(fi);
     }
    }
   }

   int topLimit = Math.Min(lyricFiles.Count, MaxCandidateFilesToInspect);
   for (int i = 0; i < topLimit; i++) {
    CandidateFileInfo fi = lyricFiles[i];
    if (addedPaths == null || !addedPaths.Contains(fi.FullPath)) {
     candidatesToInspect.Add(fi);
    }
   }

   LyricsMetadata metadata = LyricsMetadata.FromTrack(track);

   for (int i = 0; i < candidatesToInspect.Count; i++) {
    CandidateFileInfo fi = candidatesToInspect[i];
    string json = ReadFileShared(fi.FullPath);
    if (string.IsNullOrWhiteSpace(json)) continue;

    string songId;
    string ttml;
    if (!TryParseSyllableLyricsJson(json, out songId, out ttml)) continue;

    LyricDocument doc;
    try {
     doc = TtmlParser.Parse(ttml, CacheDisplayName);
    } catch (Exception) {
     continue;
    }
    if (doc == null || !doc.IsSynchronized || doc.Lines == null || doc.Lines.Count == 0) continue;

    if (!VerifyMatch(track, metadata, root, fi, songId, doc, existingOnlineDoc)) {
     continue;
    }

    doc.ProviderId = CacheProviderId;
    doc.Source = CacheDisplayName;
    doc.IsNativeAppleCache = true;

    long lastWriteTicks = fi.LastWriteUtc.Ticks;
    string stampKey = fi.FullPath + "|" + lastWriteTicks.ToString(CultureInfo.InvariantCulture);
    lock (gate) {
     RecordMatchedFileLocked(fi.FullPath, track.Key, lastWriteTicks);
    }
    matchedStamp = stampKey;
    return doc;
   }

   return null;
  }

  bool VerifyMatch(
   TrackSnapshot track,
   LyricsMetadata metadata,
   string cacheRoot,
   CandidateFileInfo lyricsFile,
   string songId,
   LyricDocument doc,
   LyricDocument existingOnlineDoc) {

   double trackDur = track.DurationSeconds;
   double docDur = doc.DocumentDurationSeconds;
   bool hasBothDurations = trackDur > 0 && docDur > 0;

   if (hasBothDurations && Math.Abs(docDur - trackDur) > DurationToleranceWithMetadataSeconds) {
    return false;
   }

   string metaFilePath = FindSongMetadataJsonFile(cacheRoot, lyricsFile.FullPath, songId);
   if (!string.IsNullOrEmpty(metaFilePath)) {
    string metaJson = ReadFileShared(metaFilePath);
    bool metaChecked;
    bool metaMatched = VerifySongMetadataJson(metaJson, metadata, trackDur, out metaChecked);
    if (metaChecked) {
     return metaMatched;
    }
   }

   // Song metadata JSON is absent or unreadable:
   // First check if this exact file revision was already matched to the same track.
   MatchedFileRecord prevRecord = null;
   lock (gate) {
    matchedFileToTrackKey.TryGetValue(lyricsFile.FullPath, out prevRecord);
   }
   bool sameFileRevision = prevRecord != null && prevRecord.LastWriteTicks == lyricsFile.LastWriteUtc.Ticks;
   if (sameFileRevision && string.Equals(prevRecord.TrackKey, track.Key, StringComparison.Ordinal)) {
    return true;
   }

   // Path A: cross-check against existing online lyrics if available.
   if (existingOnlineDoc != null && CrossCheckWithOnlineLyrics(doc, existingOnlineDoc)) {
    return true;
   }

   // Path B: require tight recency + tight duration match (<= 2.0s),
   // and never reuse an unchanged file already attributed to a different track.
   if (!hasBothDurations || Math.Abs(docDur - trackDur) > DurationToleranceRecencyFallbackSeconds) {
    return false;
   }

   double ageSeconds = (DateTime.UtcNow - lyricsFile.LastWriteUtc).TotalSeconds;
   if (ageSeconds < -5.0 || ageSeconds > RecencyFallbackWindowSeconds) {
    return false;
   }

   if (sameFileRevision && !string.Equals(prevRecord.TrackKey, track.Key, StringComparison.Ordinal)) {
    return false;
   }

   return true;
  }

  static bool TryParseSyllableLyricsJson(string json, out string songId, out string ttml) {
   songId = "";
   ttml = "";
   Dictionary<string, object> root;
   try {
    root = OnlineJsonHelper.DeserializeDict(json);
   } catch (Exception) {
    return false;
   }
   if (root == null) return false;

   object[] data = OnlineJsonHelper.GetArray(root, "data");
   if (data == null || data.Length == 0) return false;

   var item0 = data[0] as Dictionary<string, object>;
   if (item0 == null) return false;

   songId = (OnlineJsonHelper.GetString(item0, "id") ?? "").Trim();
   Dictionary<string, object> attrs = OnlineJsonHelper.GetDict(item0, "attributes");
   if (attrs == null) return false;

   string localized = OnlineJsonHelper.GetString(attrs, "ttmlLocalizations");
   string fallback = OnlineJsonHelper.GetString(attrs, "ttml");
   ttml = !string.IsNullOrWhiteSpace(localized) ? localized : fallback;
   return !string.IsNullOrWhiteSpace(ttml);
  }

  static string FindSongMetadataJsonFile(string cacheRoot, string lyricsFilePath, string songId) {
   if (string.IsNullOrWhiteSpace(songId)) return null;
   string safeId = songId.Trim();

   // 1. Check sibling directory first (fast path).
   string siblingDir = Path.GetDirectoryName(lyricsFilePath);
   if (!string.IsNullOrEmpty(siblingDir)) {
    string foundSibling = FindSongIdInDirectory(siblingDir, safeId);
    if (!string.IsNullOrEmpty(foundSibling)) return foundSibling;
   }

   // 2. Search across INetCache root (WinINet hashes different URLs into different subfolders).
   List<CandidateFileInfo> matches = EnumerateFilesSafe(cacheRoot, safeId + "*.json");
   if (matches.Count == 0) return null;

   matches.Sort((a, b) => b.LastWriteUtc.CompareTo(a.LastWriteUtc));
   for (int i = 0; i < matches.Count; i++) {
    string fileName = Path.GetFileName(matches[i].FullPath);
    Match m = SongIdFileRegex.Match(fileName);
    if (m.Success && string.Equals(m.Groups[1].Value, safeId, StringComparison.OrdinalIgnoreCase)) {
     return matches[i].FullPath;
    }
   }
   return null;
  }

  static string FindSongIdInDirectory(string dir, string songId) {
   try {
    string[] candidates = Directory.GetFiles(dir, songId + "*.json", SearchOption.TopDirectoryOnly);
    for (int i = 0; i < candidates.Length; i++) {
     string fileName = Path.GetFileName(candidates[i]);
     Match m = SongIdFileRegex.Match(fileName);
     if (m.Success && string.Equals(m.Groups[1].Value, songId, StringComparison.OrdinalIgnoreCase)) {
      return candidates[i];
     }
    }
   } catch (Exception) {
   }
   return null;
  }

  static bool VerifySongMetadataJson(string metaJson, LyricsMetadata target, double trackDurationSeconds, out bool metaChecked) {
   metaChecked = false;
   if (string.IsNullOrWhiteSpace(metaJson) || target == null) return false;

   Dictionary<string, object> root;
   try {
    root = OnlineJsonHelper.DeserializeDict(metaJson);
   } catch (Exception) {
    return false;
   }
   if (root == null) return false;

   Dictionary<string, object> attrs = null;
   object[] data = OnlineJsonHelper.GetArray(root, "data");
   if (data != null && data.Length > 0) {
    var item0 = data[0] as Dictionary<string, object>;
    if (item0 != null) attrs = OnlineJsonHelper.GetDict(item0, "attributes");
   }
   if (attrs == null) {
    attrs = OnlineJsonHelper.GetDict(root, "attributes") ?? root;
   }

   string metaName = (OnlineJsonHelper.GetString(attrs, "name") ?? "").Trim();
   string metaUrl = (OnlineJsonHelper.GetString(attrs, "url") ?? "").Trim();
   double metaDurMs = OnlineJsonHelper.GetDouble(attrs, "durationInMillis");

   if (metaDurMs > 0 && trackDurationSeconds > 0) {
    double metaDurSec = metaDurMs / 1000.0;
    if (Math.Abs(metaDurSec - trackDurationSeconds) > DurationToleranceWithMetadataSeconds) {
     metaChecked = true;
     return false;
    }
   }

   if (metaName.Length > 0) {
    metaChecked = true;
    return TitleMatches(metaName, target.Title);
   }

   if (metaUrl.Length > 0) {
    string slug = ExtractAppleMusicUrlSlug(metaUrl);
    if (slug.Length > 0) {
     metaChecked = true;
     return TitleMatches(slug, target.Title);
    }
   }

   return false;
  }

  internal static string ExtractAppleMusicUrlSlug(string url) {
   if (string.IsNullOrWhiteSpace(url)) return "";
   try {
    Uri uri;
    if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out uri)) return "";
    string path = (uri.AbsolutePath ?? "").Trim('/');
    if (path.Length == 0) return "";
    string[] segments = path.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
    for (int i = 0; i < segments.Length - 1; i++) {
     if (string.Equals(segments[i], "song", StringComparison.OrdinalIgnoreCase) ||
         string.Equals(segments[i], "album", StringComparison.OrdinalIgnoreCase)) {
      if (i + 1 < segments.Length) {
       return Uri.UnescapeDataString(segments[i + 1]);
      }
     }
    }
    if (segments.Length >= 2) {
     return Uri.UnescapeDataString(segments[segments.Length - 2]);
    }
   } catch (Exception) {
   }
   return "";
  }

  static bool TitleMatches(string candidateTitleOrSlug, string targetTitle) {
   string simpCand = LyricsMetadata.ChineseScript(candidateTitleOrSlug ?? "", false);
   string simpTarget = LyricsMetadata.ChineseScript(targetTitle ?? "", false);
   string normCand = LyricsMetadata.Normalize(simpCand);
   string normTarget = LyricsMetadata.Normalize(simpTarget);
   if (normCand.Length == 0 || normTarget.Length == 0) return false;
   if (string.Equals(normCand, normTarget, StringComparison.Ordinal)) return true;

   string strippedCand = LyricsMetadata.Normalize(OnlineMatchScorer.StripVersionSuffixes(simpCand));
   string strippedTarget = LyricsMetadata.Normalize(OnlineMatchScorer.StripVersionSuffixes(simpTarget));
   if (strippedCand.Length > 0 && strippedTarget.Length > 0 &&
       string.Equals(strippedCand, strippedTarget, StringComparison.Ordinal)) {
    return true;
   }

   if (strippedCand.Length >= 4 && strippedTarget.Length >= 4) {
    if (strippedTarget.StartsWith(strippedCand, StringComparison.Ordinal) ||
        strippedCand.StartsWith(strippedTarget, StringComparison.Ordinal)) {
     int minLen = Math.Min(strippedCand.Length, strippedTarget.Length);
     int maxLen = Math.Max(strippedCand.Length, strippedTarget.Length);
     if (minLen * 2 >= maxLen) return true;
    }
   }
   return false;
  }

  static bool CrossCheckWithOnlineLyrics(LyricDocument cacheDoc, LyricDocument onlineDoc) {
   if (cacheDoc == null || onlineDoc == null || cacheDoc.Lines == null || onlineDoc.Lines == null) {
    return false;
   }

   var onlineSet = new HashSet<string>(StringComparer.Ordinal);
   var onlineList = new List<string>();
   for (int i = 0; i < onlineDoc.Lines.Count; i++) {
    string primary, rom, trans;
    LyricsTrackResolver.ExtractParts(onlineDoc.Lines[i], out primary, out rom, out trans);
    string norm = LyricsMetadata.Normalize(LyricsMetadata.ChineseScript(primary ?? "", false));
    if (norm.Length >= 2 && onlineSet.Add(norm)) {
     onlineList.Add(norm);
    }
   }
   if (onlineList.Count == 0) return false;

   int comparable = 0;
   int matched = 0;
   for (int i = 0; i < cacheDoc.Lines.Count; i++) {
    string primary, rom, trans;
    LyricsTrackResolver.ExtractParts(cacheDoc.Lines[i], out primary, out rom, out trans);
    string norm = LyricsMetadata.Normalize(LyricsMetadata.ChineseScript(primary ?? "", false));
    if (norm.Length < 2) continue;
    comparable++;
    if (onlineSet.Contains(norm)) {
     matched++;
     continue;
    }
    if (norm.Length >= 6) {
     for (int j = 0; j < onlineList.Count; j++) {
      string other = onlineList[j];
      if (other.Length >= 6 &&
          (other.IndexOf(norm, StringComparison.Ordinal) >= 0 || norm.IndexOf(other, StringComparison.Ordinal) >= 0)) {
       matched++;
       break;
      }
     }
    }
   }

   if (comparable == 0) return false;
   if (matched >= 3) return true;
   return matched >= 2 && ((double)matched / comparable) >= 0.35;
  }

  static List<CandidateFileInfo> EnumerateLyricCacheFiles(string rootDir) {
   List<CandidateFileInfo> syllableFiles = EnumerateFilesSafe(rootDir, "syllable-lyrics*.json");
   syllableFiles.Sort((a, b) => b.LastWriteUtc.CompareTo(a.LastWriteUtc));
   List<CandidateFileInfo> lineFiles = EnumerateFilesSafe(rootDir, "lyrics*.json");
   if (lineFiles.Count == 0) return syllableFiles;
   lineFiles.Sort((a, b) => b.LastWriteUtc.CompareTo(a.LastWriteUtc));

   var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
   var combined = new List<CandidateFileInfo>(syllableFiles.Count + lineFiles.Count);
   for (int i = 0; i < syllableFiles.Count; i++) {
    if (seen.Add(syllableFiles[i].FullPath)) combined.Add(syllableFiles[i]);
   }
   for (int i = 0; i < lineFiles.Count; i++) {
    if (seen.Add(lineFiles[i].FullPath)) combined.Add(lineFiles[i]);
   }
   return combined;
  }

  static List<CandidateFileInfo> EnumerateFilesSafe(string rootDir, string searchPattern) {
   var result = new List<CandidateFileInfo>();
   if (string.IsNullOrEmpty(rootDir) || !Directory.Exists(rootDir)) return result;

   var stack = new Stack<string>();
   stack.Push(rootDir);
   while (stack.Count > 0) {
    string dir = stack.Pop();
    try {
     string[] files = Directory.GetFiles(dir, searchPattern, SearchOption.TopDirectoryOnly);
     for (int i = 0; i < files.Length; i++) {
      try {
       var info = new FileInfo(files[i]);
       if (info.Exists && info.Length > 0 && info.Length <= 4 * 1024 * 1024) {
        result.Add(new CandidateFileInfo {
         FullPath = info.FullName,
         LastWriteUtc = info.LastWriteTimeUtc
        });
       }
      } catch (Exception) {
      }
     }
    } catch (Exception) {
    }

    try {
     string[] subdirs = Directory.GetDirectories(dir);
     for (int i = 0; i < subdirs.Length; i++) {
      stack.Push(subdirs[i]);
     }
    } catch (Exception) {
    }
   }
   return result;
  }

  static string ReadFileShared(string path) {
   if (string.IsNullOrEmpty(path)) return null;
   try {
    using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
    using (var sr = new StreamReader(fs, Encoding.UTF8, true)) {
     return sr.ReadToEnd();
    }
   } catch (Exception) {
    return null;
   }
  }

  public void Dispose() {
   lock (gate) {
    if (disposed) return;
    disposed = true;
    StopWatchingLocked();
    NativeCacheArrived = null;
   }
  }
 }
}
