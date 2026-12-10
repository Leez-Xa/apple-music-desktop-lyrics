using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AMLyrics;

class Stage4Tests {
 static int total;
 static int failures;

 static void Check(bool ok, string name) {
  total++;
  Console.WriteLine((ok ? "PASS " : "FAIL ") + name);
  if (!ok) failures++;
 }

 static void Near(double actual, double expected, double tolerance, string name) {
  Check(Math.Abs(actual - expected) <= tolerance, name + " (actual=" + actual + ", expected=" + expected + ")");
 }

 [STAThread]
 static int Main(string[] args) {
  string tempRoot = args.Length > 0 && !string.IsNullOrWhiteSpace(args[0])
   ? Path.GetFullPath(args[0])
   : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "stage4-unit-" + Guid.NewGuid().ToString("N"));
  string screenshotDir = args.Length > 1 && !string.IsNullOrWhiteSpace(args[1])
   ? Path.GetFullPath(args[1])
   : null;

  bool createdTempRoot = !Directory.Exists(tempRoot);
  Directory.CreateDirectory(tempRoot);

  try {
   TestTtmlAppleSchemaAndAmllCompat();
   TestAppleMusicCacheLyricsProvider(tempRoot);
   TestLyricsRetimer();
   TestLyricTimingAppleCacheLead();
   TestDisplaySettingsFontWeightNormalization();
   TestLyricTimingThreeTierPriority();
   TestPreferencesStoreStage4RoundtripAndLegacy(tempRoot);
   TestTrackResolverSingleAndDuet();
   TestVerticalLayoutAndMixedScript();
   TestPureModeAdaptiveWidthAndWordSwell();
   if (!string.IsNullOrEmpty(screenshotDir)) {
    CaptureStage4Screenshots(screenshotDir);
   }
  } catch (Exception ex) {
   Console.WriteLine("FAIL Unhandled exception: " + ex);
   failures++;
  } finally {
   if (createdTempRoot) {
    try { Directory.Delete(tempRoot, true); } catch { }
   }
  }

  Console.WriteLine(total + " checks; " + failures + " failed.");
  return failures == 0 ? 0 : 1;
 }

 static void TestTtmlAppleSchemaAndAmllCompat() {
  // 1. Apple ttmlLocalizations real schema:
  //    - <ttm:agent xml:id="v1"/> and <ttm:agent xml:id="v2"/>
  //    - <iTunesMetadata> zh-Hans type="replacement" replacing Traditional text + words without polluting Translation
  //    - <span ttm:role="x-bg"> stripped from primary line/words into BackgroundVocals
  //    - <body dur="03:45.500"> -> DocumentDurationSeconds
  string appleReplacementTtml =
   "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" +
   "<tt xmlns=\"http://www.w3.org/ns/ttml\" xmlns:ttm=\"http://www.w3.org/ns/ttml#metadata\" xmlns:itunes=\"http://music.apple.com/lyric-ttml-internal\" xml:lang=\"zh-Hant\">" +
   " <head>" +
   "  <metadata>" +
   "   <ttm:agent type=\"person\" xml:id=\"v1\"/>" +
   "   <ttm:agent type=\"person\" xml:id=\"v2\"/>" +
   "   <iTunesMetadata xmlns=\"http://music.apple.com/lyric-ttml-internal\">" +
   "    <translations>" +
   "     <translation type=\"replacement\" xml:lang=\"zh-Hans\">" +
   "      <text for=\"L1\"><span begin=\"00:10.000\" end=\"00:10.500\">听</span><span begin=\"00:10.500\" end=\"00:11.200\">见</span><span begin=\"00:11.200\" end=\"00:12.000\">风声</span></text>" +
   "      <text for=\"L2\"><span begin=\"00:13.000\" end=\"00:14.000\">梦里</span><span begin=\"00:14.000\" end=\"00:15.500\">相见</span></text>" +
   "     </translation>" +
   "    </translations>" +
   "   </iTunesMetadata>" +
   "  </metadata>" +
   " </head>" +
   " <body dur=\"03:45.500\">" +
   "  <div>" +
   "   <p begin=\"00:10.000\" end=\"00:12.500\" ttm:agent=\"v1\" itunes:key=\"L1\">" +
   "    <span begin=\"00:10.000\" end=\"00:10.500\">聽</span><span begin=\"00:10.500\" end=\"00:11.200\">見</span><span begin=\"00:11.200\" end=\"00:12.000\">風聲</span>" +
   "    <span ttm:role=\"x-bg\"><span begin=\"00:12.000\" end=\"00:12.500\">(和聲)</span></span>" +
   "   </p>" +
   "   <p begin=\"00:13.000\" end=\"00:15.500\" ttm:agent=\"v2\" itunes:key=\"L2\">" +
   "    <span begin=\"00:13.000\" end=\"00:14.000\">夢裡</span><span begin=\"00:14.000\" end=\"00:15.500\">相見</span>" +
   "   </p>" +
   "  </div>" +
   " </body>" +
   "</tt>";

  var doc1 = TtmlParser.Parse(appleReplacementTtml, "Apple Music 原生缓存");
  Check(doc1 != null && doc1.IsSynchronized && doc1.Lines.Count == 2,
   "TtmlParser Apple replacement: parses 2 synchronized lines");
  if (doc1 != null && doc1.Lines.Count == 2) {
   Check(doc1.HasDuetAgents, "TtmlParser Apple replacement: detects HasDuetAgents=true for v1+v2");
   Near(doc1.DocumentDurationSeconds, 225.5, 0.01, "TtmlParser Apple replacement: parses body dur=03:45.500");
   Check(doc1.AppliedSimplifiedReplacement, "TtmlParser Apple replacement: sets AppliedSimplifiedReplacement=true");

   var l1 = doc1.Lines[0];
   var l2 = doc1.Lines[1];
   Check(l1.Text == "听见风声", "TtmlParser Apple replacement: L1 Traditional replaced with Simplified '听见风声' (got '" + l1.Text + "')");
   Check(string.IsNullOrEmpty(l1.Translation), "TtmlParser Apple replacement: L1 replacement does NOT pollute Translation");
   Check(l1.HasWordTiming && l1.Words.Count == 3 && l1.Words[0].Text == "听" && l1.Words[2].Text == "风声",
    "TtmlParser Apple replacement: L1 word timings replaced with Simplified spans");
   Near(l1.EndSeconds, 12.5, 0.01, "TtmlParser Apple replacement: L1 EndSeconds=12.5");
   Check(l1.AgentId == "v1" && !l1.IsSecondaryAgent, "TtmlParser Apple replacement: L1 AgentId=v1, IsSecondaryAgent=false");
   Check(!string.IsNullOrEmpty(l1.BackgroundVocals) && l1.BackgroundVocals.Contains("和聲") && !l1.Text.Contains("和聲"),
    "TtmlParser Apple replacement: L1 strips x-bg from primary text into BackgroundVocals (got '" + l1.BackgroundVocals + "')");

   Check(l2.Text == "梦里相见" && string.IsNullOrEmpty(l2.Translation),
    "TtmlParser Apple replacement: L2 Traditional replaced with Simplified without polluting Translation");
   Check(l2.AgentId == "v2" && l2.IsSecondaryAgent, "TtmlParser Apple replacement: L2 AgentId=v2, IsSecondaryAgent=true");
  }

  // 2. Apple ttmlLocalizations non-replacement translation + transliteration by for="L1"
  string appleBilingualTtml =
   "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" +
   "<tt xmlns=\"http://www.w3.org/ns/ttml\" xmlns:ttm=\"http://www.w3.org/ns/ttml#metadata\" xmlns:itunes=\"http://music.apple.com/lyric-ttml-internal\" xml:lang=\"ja\">" +
   " <head>" +
   "  <metadata>" +
   "   <ttm:agent type=\"person\" xml:id=\"v1\"/>" +
   "   <iTunesMetadata xmlns=\"http://music.apple.com/lyric-ttml-internal\">" +
   "    <translations>" +
   "     <translation type=\"subtitle\" xml:lang=\"en-US\"><text for=\"L1\">Dream Lantern</text></translation>" +
   "     <translation type=\"subtitle\" xml:lang=\"zh-Hans\"><text for=\"L1\">梦灯笼</text></translation>" +
   "    </translations>" +
   "    <transliterations>" +
   "     <transliteration xml:lang=\"ja-Latn\"><text for=\"L1\">yumetourou</text></transliteration>" +
   "    </transliterations>" +
   "   </iTunesMetadata>" +
   "  </metadata>" +
   " </head>" +
   " <body dur=\"02:10.000\">" +
   "  <div>" +
   "   <p begin=\"00:05.000\" end=\"00:08.000\" ttm:agent=\"v1\" itunes:key=\"L1\">" +
   "    <span begin=\"00:05.000\" end=\"00:06.500\">夢</span><span begin=\"00:06.500\" end=\"00:08.000\">灯籠</span>" +
   "   </p>" +
   "  </div>" +
   " </body>" +
   "</tt>";

  var doc2 = TtmlParser.Parse(appleBilingualTtml, "Apple Music 原生缓存");
  Check(doc2 != null && doc2.IsSynchronized && doc2.Lines.Count == 1,
   "TtmlParser Apple non-replacement: parses 1 synchronized line");
  if (doc2 != null && doc2.Lines.Count == 1) {
   Check(!doc2.HasDuetAgents, "TtmlParser Apple non-replacement: single agent sets HasDuetAgents=false");
   Check(!doc2.AppliedSimplifiedReplacement, "TtmlParser Apple non-replacement: AppliedSimplifiedReplacement=false");
   Check(doc2.Lines[0].Text == "夢灯籠", "TtmlParser Apple non-replacement: preserves original Japanese text");
   Check(doc2.Lines[0].Translation == "梦灯笼", "TtmlParser Apple non-replacement: prefers zh-Hans translation by for='L1' (got '" + doc2.Lines[0].Translation + "')");
   Check(doc2.Lines[0].Romanization == "yumetourou", "TtmlParser Apple non-replacement: maps transliteration by for='L1' (got '" + doc2.Lines[0].Romanization + "')");
  }

  // 3. AMLL backward compatibility (<span ttm:role="x-translation"> and x-roman)
  string amllTtml =
   "<tt xmlns=\"http://www.w3.org/ns/ttml\" xmlns:ttm=\"http://www.w3.org/ns/ttml#metadata\">" +
   " <body><div>" +
   "  <p begin=\"00:01.000\" end=\"00:04.000\">" +
   "   <span begin=\"00:01.000\" end=\"00:02.500\">さくら</span><span begin=\"00:02.500\" end=\"00:04.000\">咲く</span>" +
   "   <span ttm:role=\"x-translation\">樱花盛开</span>" +
   "   <span ttm:role=\"x-roman\">sakura saku</span>" +
   "  </p>" +
   " </div></body>" +
   "</tt>";

  var doc3 = TtmlParser.Parse(amllTtml, "AMLL");
  Check(doc3 != null && doc3.IsSynchronized && doc3.Lines.Count == 1 &&
        doc3.Lines[0].Text == "さくら咲く" &&
        doc3.Lines[0].Translation == "樱花盛开" &&
        doc3.Lines[0].Romanization == "sakura saku" &&
        doc3.Lines[0].HasWordTiming && doc3.Lines[0].Words.Count == 2,
   "TtmlParser AMLL compat: preserves inline x-translation, x-roman, and word timings");
 }

 static string EscapeJsonString(string value) {
  if (value == null) return "";
  return value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n");
 }

 static void TestAppleMusicCacheLyricsProvider(string tempRoot) {
  string cacheDir = Path.Combine(tempRoot, "fake-inetcache");
  string subA = Path.Combine(cacheDir, "ABCD1234");
  string subB = Path.Combine(cacheDir, "EFGH5678");
  Directory.CreateDirectory(subA);
  Directory.CreateDirectory(subB);

  string sampleTtml =
   "<tt xmlns=\"http://www.w3.org/ns/ttml\" xmlns:ttm=\"http://www.w3.org/ns/ttml#metadata\" xmlns:itunes=\"http://music.apple.com/lyric-ttml-internal\">" +
   " <body dur=\"03:20.000\"><div>" +
   "  <p begin=\"00:10.000\" end=\"00:13.000\" itunes:key=\"L1\"><span begin=\"00:10.000\" end=\"00:11.500\">Sunny</span> <span begin=\"00:11.500\" end=\"00:13.000\">day</span></p>" +
   "  <p begin=\"00:14.000\" end=\"00:17.000\" itunes:key=\"L2\"><span begin=\"00:14.000\" end=\"00:17.000\">Windy sky</span></p>" +
   " </div></body></tt>";

  string syllableJson = "{\"data\":[{\"id\":\"123456789\",\"attributes\":{\"ttmlLocalizations\":\"" + EscapeJsonString(sampleTtml) + "\"}}]}";
  string metaJson = "{\"data\":[{\"id\":\"123456789\",\"attributes\":{\"url\":\"https://music.apple.com/cn/song/sunny-day/123456789\",\"durationInMillis\":200000}}]}";

  File.WriteAllText(Path.Combine(subA, "syllable-lyrics[1].json"), syllableJson, new UTF8Encoding(false));
  File.WriteAllText(Path.Combine(subB, "123456789[1].json"), metaJson, new UTF8Encoding(false));

  using (var provider = new AppleMusicCacheLyricsProvider(cacheDir)) {
   // 1. Valid match (matching slug + matching duration 200s)
   var goodTrack = new TrackSnapshot {
    Title = "Sunny Day",
    Artist = "Test Artist",
    Album = "Test Album",
    DurationSeconds = 200.5,
    IsAppleMusic = true
   };
   var hit = provider.TryGetCachedLyrics(goodTrack);
   Check(hit != null && hit.IsSynchronized && hit.IsNativeAppleCache &&
         hit.ProviderId == "apple_cache" && hit.Source == "Apple Music 原生缓存" &&
         hit.Lines.Count == 2 && hit.Lines[0].Text == "Sunny day",
    "AppleMusicCacheLyricsProvider: accepts valid songId URL slug + duration match");

   // 2. Anti-mismatch: wrong song title (stale previous song in cache)
   var wrongTitleTrack = new TrackSnapshot {
    Title = "Completely Different Song",
    Artist = "Other Artist",
    DurationSeconds = 200.0,
    IsAppleMusic = true
   };
   var missTitle = provider.TryGetCachedLyrics(wrongTitleTrack);
   Check(missTitle == null,
    "AppleMusicCacheLyricsProvider: rejects stale/wrong song when songId URL slug mismatches");

   // 3. Anti-mismatch: wrong duration (> 2.5s off)
   var wrongDurTrack = new TrackSnapshot {
    Title = "Sunny Day",
    Artist = "Test Artist",
    DurationSeconds = 210.0,
    IsAppleMusic = true
   };
   var missDur = provider.TryGetCachedLyrics(wrongDurTrack);
   Check(missDur == null,
    "AppleMusicCacheLyricsProvider: rejects cached lyrics when duration differs by > 2.5s");

   // 4. Hot-swap NativeCacheArrived event via FileSystemWatcher
   var hotTrack = new TrackSnapshot {
    Title = "Midnight Rain",
    Artist = "Test Artist",
    DurationSeconds = 180.0,
    IsAppleMusic = true
   };
   var arrivedEvent = new ManualResetEventSlim(false);
   LyricDocument arrivedDoc = null;
   provider.NativeCacheArrived += (t, d) => {
    if (t != null && t.Title == "Midnight Rain" && d != null) {
     arrivedDoc = d;
     arrivedEvent.Set();
    }
   };
   provider.SetActiveTrack(hotTrack);
   provider.StartWatching();
   Check(provider.IsWatching, "AppleMusicCacheLyricsProvider: StartWatching activates watcher");

   string hotTtml =
    "<tt xmlns=\"http://www.w3.org/ns/ttml\" xmlns:itunes=\"http://music.apple.com/lyric-ttml-internal\">" +
    " <body dur=\"03:00.000\"><div>" +
    "  <p begin=\"00:05.000\" end=\"00:08.000\" itunes:key=\"L1\"><span begin=\"00:05.000\" end=\"00:08.000\">Midnight rain</span></p>" +
    " </div></body></tt>";
   string hotMeta = "{\"data\":[{\"id\":\"987654321\",\"attributes\":{\"name\":\"Midnight Rain\",\"durationInMillis\":180000}}]}";
   string hotSyl = "{\"data\":[{\"id\":\"987654321\",\"attributes\":{\"ttmlLocalizations\":\"" + EscapeJsonString(hotTtml) + "\"}}]}";
   File.WriteAllText(Path.Combine(subB, "987654321[1].json"), hotMeta, new UTF8Encoding(false));
   File.WriteAllText(Path.Combine(subA, "syllable-lyrics[2].json"), hotSyl, new UTF8Encoding(false));

   bool signaled = arrivedEvent.Wait(2500);
   provider.StopWatching();
   Check(!provider.IsWatching, "AppleMusicCacheLyricsProvider: StopWatching deactivates watcher");
   Check(signaled && arrivedDoc != null && arrivedDoc.IsNativeAppleCache && arrivedDoc.Lines[0].Text == "Midnight rain",
    "AppleMusicCacheLyricsProvider: raises NativeCacheArrived hot-swap event when matching file lands");
  }

  // 5. No-metadata file with LastWriteUtc > 20s ago: first match via online cross-check,
  //    then MultiSourceLyricsProvider.Invalidate(track, true) + re-fetch still hits apple_cache.
  string noMetaDir = Path.Combine(tempRoot, "fake-inetcache-nometa");
  Directory.CreateDirectory(noMetaDir);
  string noMetaTtml =
   "<tt xmlns=\"http://www.w3.org/ns/ttml\" xmlns:itunes=\"http://music.apple.com/lyric-ttml-internal\">" +
   " <body dur=\"03:10.000\"><div>" +
   "  <p begin=\"00:05.000\" end=\"00:08.000\" itunes:key=\"L1\"><span begin=\"00:05.000\" end=\"00:08.000\">Autumn leaves are falling down</span></p>" +
   "  <p begin=\"00:09.000\" end=\"00:12.000\" itunes:key=\"L2\"><span begin=\"00:09.000\" end=\"00:12.000\">Quiet breeze across the town</span></p>" +
   "  <p begin=\"00:13.000\" end=\"00:16.000\" itunes:key=\"L3\"><span begin=\"00:13.000\" end=\"00:16.000\">Golden light before the night</span></p>" +
   " </div></body></tt>";
  string noMetaPath = Path.Combine(noMetaDir, "syllable-lyrics[10].json");
  File.WriteAllText(noMetaPath, "{\"data\":[{\"id\":\"5550001\",\"attributes\":{\"ttmlLocalizations\":\"" + EscapeJsonString(noMetaTtml) + "\"}}]}", new UTF8Encoding(false));
  File.SetLastWriteTimeUtc(noMetaPath, DateTime.UtcNow.AddSeconds(-35));

  var noMetaTrack = new TrackSnapshot {
   SourceAppId = "AppleMusic",
   Title = "Autumn Leaves",
   Artist = "Stage4 Artist",
   Album = "Stage4 Album",
   DurationSeconds = 190.0,
   IsAppleMusic = true
  };
  var matchingOnlineDoc = new LyricDocument {
   IsSynchronized = true,
   ProviderId = "qq",
   Lines = new List<LyricLine> {
    new LyricLine(5.0, "Autumn leaves are falling down"),
    new LyricLine(9.0, "Quiet breeze across the town"),
    new LyricLine(13.0, "Golden light before the night")
   }
  };

  using (var noMetaProvider = new AppleMusicCacheLyricsProvider(noMetaDir))
  using (var multi = new MultiSourceLyricsProvider(new IOnlineLyricsSource[0], TimeSpan.FromSeconds(2), noMetaProvider, false)) {
   // Before any match, >20s old file without metadata and without online doc should not match.
   Check(noMetaProvider.TryGetCachedLyrics(noMetaTrack) == null,
    "AppleMusicCacheLyricsProvider: old (>20s) no-metadata file does not match before binding");

   // First match via Path A (online cross-check) binds file+ticks to track.Key.
   var boundHit = noMetaProvider.TryGetCachedLyrics(noMetaTrack, matchingOnlineDoc);
   Check(boundHit != null && boundHit.ProviderId == "apple_cache",
    "AppleMusicCacheLyricsProvider: old (>20s) no-metadata file matches via online cross-check");

   // Invalidate(track, true) and re-fetch via MultiSourceLyricsProvider -> still hits apple_cache!
   multi.SetPreferredSource(noMetaTrack.Key, "qq");
   multi.Invalidate(noMetaTrack, true);
   var refetched = multi.GetAsync(noMetaTrack, CancellationToken.None).GetAwaiter().GetResult();
   Check(refetched != null && refetched.IsNativeAppleCache && refetched.ProviderId == "apple_cache",
    "AppleMusicCacheLyricsProvider: after Invalidate(track, true), re-fetch still hits apple_cache via bound revision");

   // 6. Overwrite same path with new LastWriteUtc (>20s ago, different ticks) -> must NOT falsely match old binding.
   string overwrittenTtml =
    "<tt xmlns=\"http://www.w3.org/ns/ttml\" xmlns:itunes=\"http://music.apple.com/lyric-ttml-internal\">" +
    " <body dur=\"03:10.000\"><div>" +
    "  <p begin=\"00:05.000\" end=\"00:08.000\" itunes:key=\"L1\"><span begin=\"00:05.000\" end=\"00:08.000\">Completely different overwritten song</span></p>" +
    " </div></body></tt>";
   File.WriteAllText(noMetaPath, "{\"data\":[{\"id\":\"5550002\",\"attributes\":{\"ttmlLocalizations\":\"" + EscapeJsonString(overwrittenTtml) + "\"}}]}", new UTF8Encoding(false));
   File.SetLastWriteTimeUtc(noMetaPath, DateTime.UtcNow.AddSeconds(-25));
   var afterOverwrite = noMetaProvider.TryGetCachedLyrics(noMetaTrack);
   Check(afterOverwrite == null,
    "AppleMusicCacheLyricsProvider: overwritten file at same path (changed LastWriteUtc) does not falsely match old binding");
  }

  // 7. Online doc arrives -> SetActiveTrack(track, onlineDoc) with watcher running triggers debounced scan & NativeCacheArrived.
  string activeScanDir = Path.Combine(tempRoot, "fake-inetcache-activescan");
  Directory.CreateDirectory(activeScanDir);
  string activeScanPath = Path.Combine(activeScanDir, "syllable-lyrics[20].json");
  File.WriteAllText(activeScanPath, "{\"data\":[{\"id\":\"6660001\",\"attributes\":{\"ttmlLocalizations\":\"" + EscapeJsonString(noMetaTtml) + "\"}}]}", new UTF8Encoding(false));
  File.SetLastWriteTimeUtc(activeScanPath, DateTime.UtcNow.AddSeconds(-40));

  using (var scanProvider = new AppleMusicCacheLyricsProvider(activeScanDir)) {
   var scanArrived = new ManualResetEventSlim(false);
   LyricDocument scanDoc = null;
   scanProvider.NativeCacheArrived += (t, d) => {
    if (t != null && t.Key == noMetaTrack.Key && d != null) {
     scanDoc = d;
     scanArrived.Set();
    }
   };
   scanProvider.SetActiveTrack(noMetaTrack, null);
   scanProvider.StartWatching();
   // Now online lyrics arrive -> SetActiveTrack with existingOnlineDoc triggers debounced scan.
   scanProvider.SetActiveTrack(noMetaTrack, matchingOnlineDoc);
   bool scanSignaled = scanArrived.Wait(2500);
   scanProvider.StopWatching();
   Check(scanSignaled && scanDoc != null && scanDoc.IsNativeAppleCache && scanDoc.Lines[0].Text == "Autumn leaves are falling down",
    "AppleMusicCacheLyricsProvider: SetActiveTrack(track, onlineDoc) triggers debounced scan and fires NativeCacheArrived");
  }

  // 8. Capacity cap (64) and >32 newer-files prioritized lookup for matchedFileToTrackKey.
  string capDir = Path.Combine(tempRoot, "fake-inetcache-cap");
  Directory.CreateDirectory(capDir);
  var capTracks = new List<TrackSnapshot>();
  DateTime baseTime = DateTime.UtcNow.AddSeconds(-200);
  using (var capProvider = new AppleMusicCacheLyricsProvider(capDir)) {
   for (int i = 0; i < 65; i++) {
    string line1 = "Unique lyric alpha line number " + i;
    string line2 = "Unique lyric beta line number " + i;
    string line3 = "Unique lyric gamma line number " + i;
    string ttml =
     "<tt xmlns=\"http://www.w3.org/ns/ttml\" xmlns:itunes=\"http://music.apple.com/lyric-ttml-internal\">" +
     " <body dur=\"03:00.000\"><div>" +
     "  <p begin=\"00:05.000\" end=\"00:08.000\" itunes:key=\"L1\"><span begin=\"00:05.000\" end=\"00:08.000\">" + line1 + "</span></p>" +
     "  <p begin=\"00:09.000\" end=\"00:12.000\" itunes:key=\"L2\"><span begin=\"00:09.000\" end=\"00:12.000\">" + line2 + "</span></p>" +
     "  <p begin=\"00:13.000\" end=\"00:16.000\" itunes:key=\"L3\"><span begin=\"00:13.000\" end=\"00:16.000\">" + line3 + "</span></p>" +
     " </div></body></tt>";
    string filePath = Path.Combine(capDir, "syllable-lyrics[" + (i + 1) + "].json");
    File.WriteAllText(filePath, "{\"data\":[{\"id\":\"" + (700000 + i) + "\",\"attributes\":{\"ttmlLocalizations\":\"" + EscapeJsonString(ttml) + "\"}}]}", new UTF8Encoding(false));
    File.SetLastWriteTimeUtc(filePath, baseTime.AddSeconds(i));

    var t = new TrackSnapshot {
     SourceAppId = "AppleMusic",
     Title = "Cap Song " + i,
     Artist = "Cap Artist",
     DurationSeconds = 180.0,
     IsAppleMusic = true
    };
    capTracks.Add(t);
    var online = new LyricDocument {
     IsSynchronized = true,
     ProviderId = "qq",
     Lines = new List<LyricLine> {
      new LyricLine(5.0, line1),
      new LyricLine(9.0, line2),
      new LyricLine(13.0, line3)
     }
    };
    var matched = capProvider.TryGetCachedLyrics(t, online);
    if (matched == null) {
     Check(false, "AppleMusicCacheLyricsProvider cap setup failed at index " + i);
     break;
    }
   }

   // Index 0 was the oldest of 65 -> evicted by 64-entry cap, so without online doc it should miss.
   var evictedHit = capProvider.TryGetCachedLyrics(capTracks[0]);
   // Index 1 is still in the 64-entry cache AND has 63 (>32) newer files -> prioritized lookup should still hit!
   var retainedOldHit = capProvider.TryGetCachedLyrics(capTracks[1]);
   Check(evictedHit == null && retainedOldHit != null && retainedOldHit.Lines[0].Text == "Unique lyric alpha line number 1",
    "AppleMusicCacheLyricsProvider: enforces 64-entry matchedFileToTrackKey cap and prioritizes bound file beyond top 32");
  }

  // 9. Traditional/Simplified Chinese cross-check & lyrics*.json enumeration.
  string tradDir = Path.Combine(tempRoot, "fake-inetcache-trad");
  Directory.CreateDirectory(tradDir);
  string tradLineTtml =
   "<tt xmlns=\"http://www.w3.org/ns/ttml\" xmlns:itunes=\"http://music.apple.com/lyric-ttml-internal\">" +
   " <body dur=\"03:20.000\"><div>" +
   "  <p begin=\"00:10.000\" end=\"00:14.000\" itunes:key=\"L1\">愛你不是兩三天</p>" +
   "  <p begin=\"00:15.000\" end=\"00:19.000\" itunes:key=\"L2\">每天卻想你很多遍</p>" +
   "  <p begin=\"00:20.000\" end=\"00:24.000\" itunes:key=\"L3\">還不習慣孤獨街道</p>" +
   " </div></body></tt>";
  string tradLinePath = Path.Combine(tradDir, "lyrics[1].json");
  File.WriteAllText(tradLinePath, "{\"data\":[{\"id\":\"8880001\",\"attributes\":{\"ttml\":\"" + EscapeJsonString(tradLineTtml) + "\"}}]}", new UTF8Encoding(false));
  File.SetLastWriteTimeUtc(tradLinePath, DateTime.UtcNow.AddSeconds(-30));

  var tradTrack = new TrackSnapshot {
   SourceAppId = "AppleMusic",
   Title = "爱你不是两三天",
   Artist = "梁静茹",
   DurationSeconds = 200.0,
   IsAppleMusic = true
  };
  var simpOnlineWordDoc = new LyricDocument {
   IsSynchronized = true,
   ProviderId = "qq",
   Source = "QQ 音乐",
   Lines = new List<LyricLine> {
    new LyricLine(8.0, "爱你不是两三天") { Words = new List<LyricWord> { new LyricWord(8.0, 9.0, "爱你", 0, 2), new LyricWord(9.0, 12.0, "不是两三天", 2, 5) } },
    new LyricLine(13.0, "每天却想你很多遍") { Words = new List<LyricWord> { new LyricWord(13.0, 14.0, "每天", 0, 2), new LyricWord(14.0, 17.0, "却想你很多遍", 2, 6) } },
    new LyricLine(18.0, "还不习惯孤独街道") { Words = new List<LyricWord> { new LyricWord(18.0, 20.0, "还不习惯", 0, 4), new LyricWord(20.0, 22.0, "孤独街道", 4, 4) } }
   }
  };
  using (var tradProvider = new AppleMusicCacheLyricsProvider(tradDir)) {
   var tradHit = tradProvider.TryGetCachedLyrics(tradTrack, simpOnlineWordDoc);
   Check(tradHit != null && tradHit.IsNativeAppleCache && !tradHit.IsWordSynchronized,
    "AppleMusicCacheLyricsProvider: reads lyrics*.json and matches Traditional cache against Simplified online lyrics");
  }

  // 10. Word-synced priority over line-only AM cache (sync mode + fast-first hot-upgrade + HandleNativeCacheArrived no-downgrade).
  string lineOnlyDir = Path.Combine(tempRoot, "fake-inetcache-lineonly");
  Directory.CreateDirectory(lineOnlyDir);
  string lineOnlyJsonPath = Path.Combine(lineOnlyDir, "lyrics[2].json");
  File.WriteAllText(lineOnlyJsonPath, "{\"data\":[{\"id\":\"9990001\",\"attributes\":{\"ttml\":\"" + EscapeJsonString(tradLineTtml) + "\"}}]}", new UTF8Encoding(false));
  string lineOnlyMetaPath = Path.Combine(lineOnlyDir, "9990001.json");
  File.WriteAllText(lineOnlyMetaPath, "{\"data\":[{\"id\":\"9990001\",\"attributes\":{\"name\":\"愛你不是兩三天\",\"durationInMillis\":200000}}]}", new UTF8Encoding(false));

  // 10a. Non-fast-first: line-only AM cache loses to word-synced online source (and online source is retimed to AM native!).
  using (var lineCache = new AppleMusicCacheLyricsProvider(lineOnlyDir))
  using (var multiSync = new MultiSourceLyricsProvider(new IOnlineLyricsSource[] { new StubOnlineWordSource("qq", "QQ 音乐", simpOnlineWordDoc, 10) }, TimeSpan.FromSeconds(2), lineCache, false)) {
   var best = multiSync.GetAsync(tradTrack, CancellationToken.None).GetAwaiter().GetResult();
   Check(best != null && best.IsWordSynchronized && best.ProviderId == "qq" && best.RetimedFromNative,
    "MultiSourceLyricsProvider: word-synced online source beats line-only AM cache and is retimed to native");
  }

  // 10b. Fast-first: line-only AM cache returns immediately, then background online word-synced source hot-upgrades via NativeCacheArrived.
  using (var lineCacheFast = new AppleMusicCacheLyricsProvider(lineOnlyDir))
  using (var multiFast = new MultiSourceLyricsProvider(new IOnlineLyricsSource[] { new StubOnlineWordSource("qq", "QQ 音乐", simpOnlineWordDoc, 60) }, TimeSpan.FromSeconds(2), lineCacheFast, true)) {
   var upgradedEvent = new ManualResetEventSlim(false);
   LyricDocument upgradedDoc = null;
   multiFast.NativeCacheArrived += (t, d) => {
    if (t != null && t.Key == tradTrack.Key && d != null && d.IsWordSynchronized) {
     upgradedDoc = d;
     upgradedEvent.Set();
    }
   };
   var immediate = multiFast.GetAsync(tradTrack, CancellationToken.None).GetAwaiter().GetResult();
   Check(immediate != null && immediate.ProviderId == "apple_cache" && !immediate.IsWordSynchronized,
    "MultiSourceLyricsProvider: fast-first returns line-only AM cache immediately for zero wait");
   bool gotUpgrade = upgradedEvent.Wait(2500);
   Check(gotUpgrade && upgradedDoc != null && upgradedDoc.IsWordSynchronized && upgradedDoc.ProviderId == "qq",
    "MultiSourceLyricsProvider: background word-synced source hot-upgrades line-only AM cache via NativeCacheArrived");
  }

  // 10c. Late-arriving line-only AM cache via HandleNativeCacheArrived does NOT downgrade already-selected word-synced online source.
  using (var multiLate = new MultiSourceLyricsProvider(new IOnlineLyricsSource[] { new StubOnlineWordSource("qq", "QQ 音乐", simpOnlineWordDoc, 10) }, TimeSpan.FromSeconds(2), null, false)) {
   var initialWord = multiLate.GetAsync(tradTrack, CancellationToken.None).GetAwaiter().GetResult();
   Check(initialWord != null && initialWord.IsWordSynchronized && initialWord.ProviderId == "qq",
    "MultiSourceLyricsProvider: initial online fetch selects word-synced qq");
   var lineNative = TtmlParser.Parse(tradLineTtml, AppleMusicCacheLyricsProvider.CacheDisplayName);
   var afterLateNative = multiLate.HandleNativeCacheArrived(tradTrack, lineNative);
   Check(afterLateNative != null && afterLateNative.IsWordSynchronized && afterLateNative.ProviderId == "qq" && afterLateNative.RetimedFromNative,
    "MultiSourceLyricsProvider: late line-only AM cache does not downgrade word-synced online lyrics and retimes it");
  }
 }

 sealed class StubOnlineWordSource : IOnlineLyricsSource {
  readonly string providerId;
  readonly string displayName;
  readonly LyricDocument doc;
  readonly int delayMs;
  public StubOnlineWordSource(string providerId, string displayName, LyricDocument doc, int delayMs) {
   this.providerId = providerId;
   this.displayName = displayName;
   this.doc = doc;
   this.delayMs = delayMs;
  }
  public string ProviderId { get { return providerId; } }
  public string DisplayName { get { return displayName; } }
  public async System.Threading.Tasks.Task<LyricDocument> FetchBestAsync(TrackSnapshot track, CancellationToken cancellationToken) {
   if (delayMs > 0) await System.Threading.Tasks.Task.Delay(delayMs, cancellationToken).ConfigureAwait(false);
   return doc;
  }
  public void Dispose() { }
 }

 static void TestLyricsRetimer() {
  var nativeDoc = new LyricDocument {
   IsSynchronized = true,
   IsNativeAppleCache = true,
   ProviderId = "apple_cache",
   Lines = new List<LyricLine> {
    new LyricLine(12.0, "故事的小黄花"),
    new LyricLine(17.0, "从出生那年就飘着"),
    new LyricLine(22.0, "童年的荡秋千"),
    new LyricLine(27.0, "随记忆一直晃到现在")
   }
  };

  var thirdParty = new LyricDocument {
   IsSynchronized = true,
   ProviderId = "netease",
   Source = "网易云音乐",
   Lines = new List<LyricLine> {
    new LyricLine(10.0, "故事的小黄花", "Little yellow flower", "gu shi de xiao huang hua") {
     EndSeconds = 14.0,
     Words = new List<LyricWord> {
      new LyricWord(10.0, 11.5, "故事的", 0, 3),
      new LyricWord(11.5, 14.0, "小黄花", 3, 3)
     }
    },
    new LyricLine(15.0, "从出生那年就飘着", "Floating since birth", "") { EndSeconds = 19.0 },
    new LyricLine(20.0, "童年的荡秋千", "Childhood swing", "") { EndSeconds = 24.0 },
    new LyricLine(25.0, "随记忆一直晃到现在", "Swinging until now", "") { EndSeconds = 29.0 }
   }
  };

  double offset;
  double drift;
  var retimed = LyricsRetimer.RetimeToNative(nativeDoc, thirdParty, out offset, out drift);
  Check(retimed != null && retimed.RetimedFromNative && !retimed.IsNativeAppleCache,
   "LyricsRetimer: returns retimed clone with RetimedFromNative=true");
  if (retimed != null) {
   Near(offset, 2.0, 0.05, "LyricsRetimer: computes +2.0s median offset");
   Near(retimed.Lines[0].TimestampSeconds, 12.0, 0.05, "LyricsRetimer: shifts line 0 TimestampSeconds by +2.0s");
   Near(retimed.Lines[0].EndSeconds, 16.0, 0.05, "LyricsRetimer: shifts line 0 EndSeconds by +2.0s");
   Near(retimed.Lines[0].Words[0].StartSeconds, 12.0, 0.05, "LyricsRetimer: shifts word 0 StartSeconds by +2.0s");
   Near(retimed.Lines[0].Words[0].EndSeconds, 13.5, 0.05, "LyricsRetimer: shifts word 0 EndSeconds by +2.0s");
   Check(retimed.Lines[0].Translation == "Little yellow flower" &&
         retimed.Lines[0].Romanization == "gu shi de xiao huang hua",
    "LyricsRetimer: preserves Translation and Romanization");
   Near(thirdParty.Lines[0].TimestampSeconds, 10.0, 0.001, "LyricsRetimer: does not mutate original third-party document");
  }
 }

 static void TestLyricTimingAppleCacheLead() {
  Near(LyricTiming.GetDefaultLeadSeconds("apple_cache"), LyricTiming.NativeDefaultLeadSeconds, 0.0001,
   "LyricTiming: apple_cache default lead is NativeDefaultLeadSeconds (1.2s)");
  Near(LyricTiming.NativeDefaultLeadSeconds, 1.2, 0.0001,
   "LyricTiming: NativeDefaultLeadSeconds equals 1.2s");
  Near(LyricTiming.GetDefaultLeadSeconds("amll"), LyricTiming.NativeDefaultLeadSeconds, 0.0001,
   "LyricTiming: amll default lead is NativeDefaultLeadSeconds (1.2s)");
  Near(LyricTiming.GetDefaultLeadSeconds("netease"), LyricTiming.DefaultLeadSeconds, 0.0001,
   "LyricTiming: third-party default lead remains 1.5s");
 }

 static void TestDisplaySettingsFontWeightNormalization() {
  var s = new LyricsDisplaySettings();
  s.FontWeightName = "细体";
  s.Normalize();
  Check(s.FontWeightName == "细体", "DisplaySettings.Normalize: preserves 细体");

  s.FontWeightName = "常规";
  s.Normalize();
  Check(s.FontWeightName == "常规", "DisplaySettings.Normalize: preserves 常规");

  s.FontWeightName = "粗体";
  s.Normalize();
  Check(s.FontWeightName == "粗体", "DisplaySettings.Normalize: preserves 粗体");

  s.FontWeightName = "半粗";
  s.Normalize();
  Check(s.FontWeightName == "粗体", "DisplaySettings.Normalize: maps legacy 半粗 -> 粗体");

  s.FontWeightName = "特黑体";
  s.Normalize();
  Check(s.FontWeightName == "常规", "DisplaySettings.Normalize: invalid font weight falls back to 常规");

  s.FontWeightName = "  ";
  s.Normalize();
  Check(s.FontWeightName == "常规", "DisplaySettings.Normalize: blank font weight falls back to 常规");
 }

 static void TestLyricTimingThreeTierPriority() {
  var timing = new LyricTiming();
  string trackKey = "SongPriority";
  string providerId = "qq";

  // Tier 3: default
  Near(timing.Read(trackKey, providerId), LyricTiming.DefaultLeadSeconds, 0.0001,
   "LyricTiming 3-tier: falls back to provider default when no auto/manual offset exists");
  Check(!timing.HasExplicitOffset(trackKey, providerId) && !timing.HasAutoOffset(trackKey, providerId),
   "LyricTiming 3-tier: initial HasExplicitOffset and HasAutoOffset are false");

  // Tier 2: auto offset
  timing.SetAutoOffset(trackKey, providerId, 2.35);
  double readAuto;
  Check(!timing.HasExplicitOffset(trackKey, providerId),
   "LyricTiming 3-tier: SetAutoOffset does not mark HasExplicitOffset");
  Check(timing.HasAutoOffset(trackKey, providerId) && timing.TryReadAutoOffset(trackKey, providerId, out readAuto) && Math.Abs(readAuto - 2.35) < 0.001,
   "LyricTiming 3-tier: SetAutoOffset stores auto offset");
  Near(timing.Read(trackKey, providerId), 2.35, 0.0001,
   "LyricTiming 3-tier: Read returns auto offset over default");

  // Tier 1: manual offset overrides auto
  timing.SetAbsolute(trackKey, providerId, 0.85);
  Check(timing.HasExplicitOffset(trackKey, providerId),
   "LyricTiming 3-tier: SetAbsolute marks HasExplicitOffset=true");
  Near(timing.Read(trackKey, providerId), 0.85, 0.0001,
   "LyricTiming 3-tier: manual offset overrides auto offset");

  // Reset clears both manual and auto offsets
  timing.Reset(trackKey, providerId);
  Check(!timing.HasExplicitOffset(trackKey, providerId) && !timing.HasAutoOffset(trackKey, providerId),
   "LyricTiming 3-tier: Reset clears both manual and auto offsets");
  Near(timing.Read(trackKey, providerId), LyricTiming.DefaultLeadSeconds, 0.0001,
   "LyricTiming 3-tier: Read returns default after Reset");
 }

 static void TestPreferencesStoreStage4RoundtripAndLegacy(string tempRoot) {
  string prefPath = Path.Combine(tempRoot, "stage4-prefs.json");
  var store = new LyricsPreferencesStore(prefPath);
  var prefs = LyricsPreferencesStore.CreateDefaultPreferences();
  Check(prefs.Display.AnimationFps == 120, "PreferencesStore Stage4: default AnimationFps is 120");
  prefs.SettingsWindowLeft = 320;
  prefs.SettingsWindowTop = 180;
  prefs.Display.LineCountMode = LyricsLineCountMode.Single;
  prefs.Display.Orientation = LyricsOrientation.Vertical;
  prefs.Display.AdaptiveWidthEnabled = false;
  prefs.Display.AutoFadeOnPauseEnabled = false;
  prefs.Display.DuetAlignmentEnabled = false;
  prefs.Display.BackgroundVocalsEnabled = false;
  prefs.Display.VerticalHeight = 620;
  prefs.Display.AnimationFps = 60;
  prefs.AutoTimingOffsets["TrackAuto||qq"] = 2.15;

  var saveRes = store.Save(prefs);
  Check(saveRes.Succeeded, "PreferencesStore Stage4: Save succeeds");

  var reloadRes = new LyricsPreferencesStore(prefPath).Load();
  Check(reloadRes.Status == LyricsPreferencesLoadStatus.Loaded, "PreferencesStore Stage4: Load succeeds");
  if (reloadRes.Status == LyricsPreferencesLoadStatus.Loaded) {
   var p = reloadRes.Preferences;
   Near(p.SettingsWindowLeft, 320, 0.01, "PreferencesStore Stage4: round-trips SettingsWindowLeft");
   Near(p.SettingsWindowTop, 180, 0.01, "PreferencesStore Stage4: round-trips SettingsWindowTop");
   Check(p.Display.LineCountMode == LyricsLineCountMode.Single, "PreferencesStore Stage4: round-trips LineCountMode=Single");
   Check(p.Display.Orientation == LyricsOrientation.Vertical, "PreferencesStore Stage4: round-trips Orientation=Vertical");
   Check(!p.Display.AdaptiveWidthEnabled, "PreferencesStore Stage4: round-trips AdaptiveWidthEnabled=false");
   Check(!p.Display.AutoFadeOnPauseEnabled, "PreferencesStore Stage4: round-trips AutoFadeOnPauseEnabled=false");
   Check(!p.Display.DuetAlignmentEnabled, "PreferencesStore Stage4: round-trips DuetAlignmentEnabled=false");
   Check(!p.Display.BackgroundVocalsEnabled, "PreferencesStore Stage4: round-trips BackgroundVocalsEnabled=false");
   Near(p.Display.VerticalHeight, 620, 0.01, "PreferencesStore Stage4: round-trips VerticalHeight=620");
   Check(p.Display.AnimationFps == 60, "PreferencesStore Stage4: round-trips AnimationFps=60");
   double autoVal;
   Check(p.AutoTimingOffsets != null && p.AutoTimingOffsets.TryGetValue("TrackAuto||qq", out autoVal) && Math.Abs(autoVal - 2.15) < 0.001,
    "PreferencesStore Stage4: round-trips AutoTimingOffsets");
  }

  // Legacy 30 FPS migration -> 60 FPS
  string legacy30Path = Path.Combine(tempRoot, "stage4-legacy-30fps.json");
  File.WriteAllText(legacy30Path, "{\"Version\":1,\"Enabled\":true,\"Width\":760,\"Display\":{\"FontSize\":30,\"AnimationFps\":30}}", new UTF8Encoding(false));
  var legacy30Res = new LyricsPreferencesStore(legacy30Path).Load();
  Check(legacy30Res.Status == LyricsPreferencesLoadStatus.Loaded && legacy30Res.Preferences.Display.AnimationFps == 60,
   "PreferencesStore Stage4: legacy AnimationFps=30 migrates cleanly to 60");

  // Legacy v1 compatibility (without AutoTimingOffsets, with legacy FontWeightName="半粗")
  string legacyPath = Path.Combine(tempRoot, "stage4-legacy-v1.json");
  string legacyJson = "{\"Version\":1,\"Enabled\":true,\"Locked\":false,\"Width\":800,\"Display\":{\"FontSize\":32,\"ForegroundHex\":\"#FFFFFF\",\"FontFamilyName\":\"Segoe UI\",\"FontWeightName\":\"半粗\",\"StrokeHex\":\"#0F0F12\",\"BackgroundOpacity\":0.2,\"StrokeEnabled\":true,\"ShadowEnabled\":true,\"AnimateLongLines\":true}}";
  File.WriteAllText(legacyPath, legacyJson, new UTF8Encoding(false));

  var legacyRes = new LyricsPreferencesStore(legacyPath).Load();
  Check(legacyRes.Status == LyricsPreferencesLoadStatus.Loaded, "PreferencesStore Stage4: legacy v1 loads cleanly");
  if (legacyRes.Status == LyricsPreferencesLoadStatus.Loaded) {
   var d = legacyRes.Preferences.Display;
   Check(d.LineCountMode == LyricsLineCountMode.Double &&
         d.Orientation == LyricsOrientation.Horizontal &&
         d.AdaptiveWidthEnabled &&
         d.AutoFadeOnPauseEnabled &&
         d.DuetAlignmentEnabled &&
         d.BackgroundVocalsEnabled &&
         d.AnimationFps == 120 &&
         d.FontWeightName == "粗体" &&
         legacyRes.Preferences.AutoTimingOffsets != null &&
         legacyRes.Preferences.AutoTimingOffsets.Count == 0 &&
         Math.Abs(d.VerticalHeight - LyricsDisplaySettings.DefaultVerticalHeight) < 0.01 &&
         double.IsNaN(legacyRes.Preferences.SettingsWindowLeft) &&
         double.IsNaN(legacyRes.Preferences.SettingsWindowTop),
    "PreferencesStore Stage4: legacy v1 defaults all new Stage 4 fields cleanly (incl. AnimationFps=120, 半粗->粗体, AutoTimingOffsets)");
  }
 }

 static void TestTrackResolverSingleAndDuet() {
  var doc = new LyricDocument {
   IsSynchronized = true,
   HasDuetAgents = true,
   Lines = new List<LyricLine> {
    new LyricLine(10, "梦灯笼", "Dream Lantern", "yumetourou") {
     AgentId = "v1", IsSecondaryAgent = false, BackgroundVocals = "(和声)"
    },
    new LyricLine(15, "下一句歌词", "Next lyric", "tsugi no gyou") {
     AgentId = "v2", IsSecondaryAgent = true, BackgroundVocals = ""
    }
   }
  };

  // Single mode without translation/romanization -> pure single track (ShowSecondary=false, Secondary="")
  var singlePure = LyricsTrackResolver.Resolve(doc, 0, false, false, LyricsLineCountMode.Single, true);
  Check(singlePure.Primary == "梦灯笼" && !singlePure.ShowSecondary && singlePure.Secondary == "" && !singlePure.ShowTertiary,
   "TrackResolver Single: hides next-lyric track when translation/romanization disabled");
  Check(singlePure.HasDuetAgents && singlePure.AgentId == "v1" && !singlePure.IsSecondaryAgent && singlePure.BackgroundVocals == "(和声)",
   "TrackResolver Single: surfaces duet agent metadata and BackgroundVocals when enabled");

  var singleNoBg = LyricsTrackResolver.Resolve(doc, 0, false, false, LyricsLineCountMode.Single, false);
  Check(singleNoBg.BackgroundVocals == "",
   "TrackResolver Single: clears BackgroundVocals when backgroundVocalsEnabled=false");

  // Single mode WITH translation enabled -> still shows current line's translation
  var singleTrans = LyricsTrackResolver.Resolve(doc, 0, true, false, LyricsLineCountMode.Single, true);
  Check(singleTrans.ShowSecondary && singleTrans.Secondary == "Dream Lantern",
   "TrackResolver Single: still displays active line translation when enabled and present");

  // Double mode -> shows next lyric when translation/romanization disabled
  var doubleMode = LyricsTrackResolver.Resolve(doc, 1, false, false, LyricsLineCountMode.Double, true);
  Check(doubleMode.ShowSecondary && doubleMode.IsSecondaryAgent && doubleMode.AgentId == "v2",
   "TrackResolver Double: keeps ShowSecondary=true and surfaces secondary duet agent");

  // Duet horizontal anchor resolution
  Check(LyricsLayoutMetrics.ResolveHorizontalAnchor(true, true, false) == LyricsHorizontalAnchor.Left,
   "Duet Alignment: primary agent aligns Left when DuetAlignmentEnabled && HasDuetAgents");
  Check(LyricsLayoutMetrics.ResolveHorizontalAnchor(true, true, true) == LyricsHorizontalAnchor.Right,
   "Duet Alignment: secondary agent aligns Right when DuetAlignmentEnabled && HasDuetAgents");
  Check(LyricsLayoutMetrics.ResolveHorizontalAnchor(true, false, false) == LyricsHorizontalAnchor.Center,
   "Duet Alignment: solo song remains Center");
  Check(LyricsLayoutMetrics.ResolveHorizontalAnchor(false, true, true) == LyricsHorizontalAnchor.Center,
   "Duet Alignment: disabled toggle forces Center");
 }

 static void TestVerticalLayoutAndMixedScript() {
  // 1. Mixed script classification: CJK upright (IsRotated=false), Latin/digits rotated 90 deg CW (IsRotated=true)
  var runs = VerticalTextLayoutEngine.SegmentRuns("晴天 Hello 2026 世界");
  Check(runs.Count >= 5, "VerticalTextLayoutEngine: segments mixed CJK + Latin + digits (" + runs.Count + " runs)");
  bool foundUprightCjk = runs.Any(r => r.Text == "晴" && !r.IsRotated) && runs.Any(r => r.Text == "界" && !r.IsRotated);
  bool foundRotatedLatin = runs.Any(r => r.Text.Contains("Hello") && r.Text.Contains("2026") && r.IsRotated);
  Check(foundUprightCjk, "VerticalTextLayoutEngine: keeps CJK characters upright (IsRotated=false)");
  Check(foundRotatedLatin, "VerticalTextLayoutEngine: groups contiguous Latin/digits rotated 90 deg (IsRotated=true)");

  // 2. Strict single-column no-wrap width stays single-column even for very long vertical line
  double colWidth = LyricsLayoutMetrics.ComputeVerticalColumnWidth(32, true);
  Check(colWidth > 32 && colWidth < 80, "VerticalLayout: ComputeVerticalColumnWidth(32) produces single-column width (" + colWidth + ")");

  var presenter = new LyricsTrackPresenter {
   Orientation = LyricsOrientation.Vertical,
   IsPrimaryTrack = true,
   RequestedFontSize = 32,
   AnimateLongLines = true
  };
  string longVertical = "故事的小黄花从出生那年就飘着童年的荡秋千随记忆一直晃到现在";
  var words = new List<LyricWord> {
   new LyricWord(0, 2, "故事的小黄花", 0, 6),
   new LyricWord(2, 4, "从出生那年就飘着", 6, 8),
   new LyricWord(4, 6, "童年的荡秋千", 14, 6),
   new LyricWord(6, 8, "随记忆一直晃到现在", 20, 10)
  };
  presenter.SetLyricLine(longVertical, words);
  presenter.Measure(new Size(colWidth + 20, 280));
  presenter.Arrange(new Rect(0, 0, colWidth + 20, 280));
  Check(presenter.DesiredSize.Width <= colWidth + 20,
   "VerticalLayout: long line stays strictly single-column without wrapping into multiple columns (desiredW=" + presenter.DesiredSize.Width.ToString("F1") + ")");
  Check(presenter.Presentation != null && presenter.Presentation.Mode == LyricsLongLineMode.Marquee && presenter.Presentation.Overflow > 100,
   "VerticalLayout: overflowing vertical line keeps font size and activates vertical scroll (overflow=" + (presenter.Presentation != null ? presenter.Presentation.Overflow.ToString("F1") : "null") + ")");

  // Scroll math: active-word vertical center tracking
  double scrollStart = KaraokeSweepMath.ComputeActiveWordShiftX(20, 280, 900, true);
  double scrollMid = KaraokeSweepMath.ComputeActiveWordShiftX(450, 280, 900, true);
  double scrollEnd = KaraokeSweepMath.ComputeActiveWordShiftX(880, 280, 900, true);
  Check(scrollStart == 0 && scrollMid < -100 && scrollEnd < scrollMid,
   "VerticalLayout: active-word center-tracking scroll advances monotonically (start=" + scrollStart + ", mid=" + scrollMid + ", end=" + scrollEnd + ")");

  // Vertical edge resize math
  Near(LyricsLayoutMetrics.ComputeVerticalModeHeightResize(460, 80, false), 540, 0.1,
   "VerticalResize: bottom edge drag increases VerticalHeight");
  Near(LyricsLayoutMetrics.ComputeVerticalModeHeightResize(460, -80, true), 540, 0.1,
   "VerticalResize: top edge upward drag increases VerticalHeight");
  Check(LyricsLayoutMetrics.ComputeVerticalModeHorizontalFontResize(30, 100, 20, false) > 30,
   "VerticalResize: right edge drag scales FontSize proportionally");
 }

 static void TestPureModeAdaptiveWidthAndWordSwell() {
  // Pure Mode max-width clamping
  double clampedMax = LyricsLayoutMetrics.ComputeAdaptiveWidth(1200, 760, 44);
  Near(clampedMax, 760, 0.01, "PureMode: desired width clamps strictly at userMaxWidth=760");
  double adaptedMid = LyricsLayoutMetrics.ComputeAdaptiveWidth(420, 760, 44);
  Check(adaptedMid >= 420 && adaptedMid < 760, "PureMode: shorter content adapts cleanly below userMaxWidth (" + adaptedMid + ")");
  double stepped = LyricsLayoutMetrics.StepAdaptiveWidth(500, 700, 0.05);
  Check(stepped > 500 && stepped < 700, "PureMode: StepAdaptiveWidth smoothly interpolates toward target (" + stepped + ")");

  // Word Swell cubic ease-out micro-scale + gentle lift
  double scale0 = KaraokeSweepMath.ComputeWordSwellScale(0.0);
  double scalePeak = KaraokeSweepMath.ComputeWordSwellScale(0.35);
  double scaleEnd = KaraokeSweepMath.ComputeWordSwellScale(1.0);
  Check(Math.Abs(scale0 - 1.0) < 0.001 && scalePeak > 1.02 && scalePeak <= 1.06 && Math.Abs(scaleEnd - 1.0) < 0.001,
   "WordSwell: scale rises smoothly up to ~1.05x and returns to 1.0 (peak=" + scalePeak.ToString("F3") + ")");
  double liftPeak = KaraokeSweepMath.ComputeWordSwellOffsetY(30, 0.35);
  Check(liftPeak < -0.5 && liftPeak >= -3.0,
   "WordSwell: gentle upward lift is bounded negative DIP (" + liftPeak.ToString("F2") + ")");
 }

 static void SaveElementPng(FrameworkElement element, double width, double height, Brush backdrop, string path) {
  var wrapper = new Border {
   Width = width,
   Height = height,
   Background = backdrop ?? Brushes.Transparent,
   Child = element
  };
  wrapper.Measure(new Size(width, height));
  wrapper.Arrange(new Rect(0, 0, width, height));
  wrapper.UpdateLayout();

  int pxW = Math.Max(1, (int)Math.Ceiling(width));
  int pxH = Math.Max(1, (int)Math.Ceiling(height));
  var rtb = new RenderTargetBitmap(pxW, pxH, 96, 96, PixelFormats.Pbgra32);
  rtb.Render(wrapper);

  var encoder = new PngBitmapEncoder();
  encoder.Frames.Add(BitmapFrame.Create(rtb));
  using (var fs = File.Create(path)) {
   encoder.Save(fs);
  }
 }

 static void CaptureStage4Screenshots(string outputDir) {
  Directory.CreateDirectory(outputDir);

  // 1. Bevel Settings Window (Page 0: 布局与显示, Page 1: 主题与配色)
  var settings = new LyricsSettingsPanel(() => { }, () => { }, d => { }, () => { }, () => { });
  var sampleDisplay = new LyricsDisplaySettings {
   FontSize = 32,
   LineCountMode = LyricsLineCountMode.Double,
   Orientation = LyricsOrientation.Horizontal,
   AdaptiveWidthEnabled = true,
   AutoFadeOnPauseEnabled = true,
   DuetAlignmentEnabled = true,
   BackgroundVocalsEnabled = true
  };
  settings.SetDisplaySettings(sampleDisplay);
  settings.SetLyricState("Apple Music 原生缓存", "已自动加载原生逐字缓存 (简体替换生效)", true, true, "含官方翻译与音译", true);
  settings.SetVersionSwitchState(true, "换一版歌词 (1/5)");
  settings.SetTimingState("默认 (0.0 秒)", true);

  string settingsLayoutPath = Path.Combine(outputDir, "stage4-bevel-settings-layout.png");
  settings.RenderPageToPng(0, settingsLayoutPath);
  Check(File.Exists(settingsLayoutPath) && new FileInfo(settingsLayoutPath).Length > 1024,
   "Screenshot captured: stage4-bevel-settings-layout.png");

  string settingsThemePath = Path.Combine(outputDir, "stage4-bevel-settings-theme.png");
  settings.RenderPageToPng(1, settingsThemePath);
  Check(File.Exists(settingsThemePath) && new FileInfo(settingsThemePath).Length > 1024,
   "Screenshot captured: stage4-bevel-settings-theme.png");

  // 2. Bevel Charcoal Capsule Toolbar (with SMTC playback controls enabled)
  var chrome = new LyricsOverlayChrome();
  chrome.SetPlaybackControlState(true, true, true, true, true);
  // Detach toolbarCapsule from toolbarSurface for clean direct screenshot on light desktop backdrop
  var capsule = chrome.ToolbarCapsule;
  var parentPanel = capsule.Parent as Panel;
  if (parentPanel != null) parentPanel.Children.Remove(capsule);
  capsule.Visibility = Visibility.Visible;
  chrome.Toolbar.Visibility = Visibility.Visible;
  string toolbarPath = Path.Combine(outputDir, "stage4-bevel-capsule-toolbar.png");
  SaveElementPng(capsule, 320, 76, new SolidColorBrush(Color.FromRgb(0xEB, 0xF0, 0xF8)), toolbarPath);
  Check(File.Exists(toolbarPath) && new FileInfo(toolbarPath).Length > 512,
   "Screenshot captured: stage4-bevel-capsule-toolbar.png");

  // 3. Horizontal Lyrics Overlay (with Karaoke Sweep + Background Vocals + Duet Left)
  var horizStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(24, 16, 24, 16) };
  var hPrimary = new LyricsTrackPresenter {
   IsPrimaryTrack = true,
   Orientation = LyricsOrientation.Horizontal,
   HorizontalAnchor = LyricsHorizontalAnchor.Center,
   RequestedFontSize = 34,
   WordFloatEnabled = true,
   WordGlowEnabled = true,
   StrokeEnabled = true,
   ShadowEnabled = true,
   BackgroundVocals = "(和声轻量化展示)"
  };
  hPrimary.SetLyricLine("故事的小黄花 从出生那年就飘着", new List<LyricWord> {
   new LyricWord(0, 1.5, "故事的小黄花", 0, 6),
   new LyricWord(1.5, 3.0, "从出生那年就飘着", 7, 8)
  });
  hPrimary.SetPlaybackTime(1.8);

  var hSecondary = new LyricsTrackPresenter {
   IsPrimaryTrack = false,
   Orientation = LyricsOrientation.Horizontal,
   HorizontalAnchor = LyricsHorizontalAnchor.Center,
   RequestedFontSize = 23,
   StrokeEnabled = true,
   ShadowEnabled = true,
   ForegroundBrush = new SolidColorBrush(Color.FromArgb(195, 244, 248, 255)),
   Text = "童年的荡秋千 随记忆一直晃到现在"
  };
  horizStack.Children.Add(hPrimary);
  horizStack.Children.Add(hSecondary);
  string horizPath = Path.Combine(outputDir, "stage4-lyrics-horizontal.png");
  SaveElementPng(horizStack, 760, 160, new SolidColorBrush(Color.FromRgb(0x18, 0x1A, 0x22)), horizPath);
  Check(File.Exists(horizPath) && new FileInfo(horizPath).Length > 1024,
   "Screenshot captured: stage4-lyrics-horizontal.png");

  // 4. Vertical Lyrics Overlay (strict single-column RTL: secondary left, primary right, CJK upright + Latin 90°)
  var vertPanel = new StackPanel {
   Orientation = Orientation.Horizontal,
   HorizontalAlignment = HorizontalAlignment.Center,
   VerticalAlignment = VerticalAlignment.Center,
   Margin = new Thickness(20)
  };
  var vSecondary = new LyricsTrackPresenter {
   IsPrimaryTrack = false,
   Orientation = LyricsOrientation.Vertical,
   RequestedFontSize = 22,
   StrokeEnabled = true,
   ShadowEnabled = true,
   ForegroundBrush = new SolidColorBrush(Color.FromArgb(195, 244, 248, 255)),
   Text = "风吹过 Summer 2026",
   Margin = new Thickness(0, 0, 12, 0)
  };
  var vPrimary = new LyricsTrackPresenter {
   IsPrimaryTrack = true,
   Orientation = LyricsOrientation.Vertical,
   RequestedFontSize = 32,
   WordFloatEnabled = true,
   WordGlowEnabled = true,
   StrokeEnabled = true,
   ShadowEnabled = true
  };
  vPrimary.SetLyricLine("晴天 Hello World 听见风声", new List<LyricWord> {
   new LyricWord(0, 1.0, "晴天", 0, 2),
   new LyricWord(1.0, 2.5, "Hello World", 3, 11),
   new LyricWord(2.5, 4.0, "听见风声", 15, 4)
  });
  vPrimary.SetPlaybackTime(2.0);
  vertPanel.Children.Add(vSecondary);
  vertPanel.Children.Add(vPrimary);
  string vertPath = Path.Combine(outputDir, "stage4-lyrics-vertical.png");
  SaveElementPng(vertPanel, 180, 460, new SolidColorBrush(Color.FromRgb(0x18, 0x1A, 0x22)), vertPath);
  Check(File.Exists(vertPath) && new FileInfo(vertPath).Length > 1024,
   "Screenshot captured: stage4-lyrics-vertical.png");
 }
}
