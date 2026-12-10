using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using AMLyrics;
class OnlineTests {
 static int failures, count;
 static void Check(bool ok, string name) { count++; Console.WriteLine((ok ? "PASS " : "FAIL ") + name); if (!ok) failures++; }
 static int Main() { try { Run().GetAwaiter().GetResult(); } catch (Exception ex) { Console.WriteLine(ex); return 2; } Console.WriteLine(count + " online checks; " + failures + " failed."); return failures == 0 ? 0 : 1; }
 static TrackSnapshot Track() { return new TrackSnapshot { Title = "Original Song", Artist = "Original Artist — Original Album", DurationSeconds = 100 }; }
 static LrclibRecord Record() { return new LrclibRecord { id = 1, trackName = "Original Song", artistName = "Original Artist", albumName = "Original Album", duration = 100, syncedLyrics = "[00:00]Original test line one\n[00:05]Original test line two" }; }
 static HttpResponseMessage Json(object value) { return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(new JavaScriptSerializer().Serialize(value), System.Text.Encoding.UTF8, "application/json") }; }
 static async Task Run() {
  var metadata = LyricsMetadata.FromTrack(Track());
  Check(metadata.Artist == "Original Artist" && metadata.Album == "Original Album", "Metadata: splits Apple Music combined artist and album");
  var track = Track(); track.Album = "Explicit Album";
  Check(LyricsMetadata.FromTrack(track).Artist == track.Artist, "Metadata: preserves explicit album metadata");
  Check(LyricsMetadata.ChineseScript("孫燕姿", false) == "孙燕姿", "Chinese: traditional to simplified without invalid Unicode");
  Check(LyricsMetadata.ChineseScript("我怀念的", true) == "我懷念的", "Chinese: simplified to traditional");
  Check(LyricsMetadata.Normalize("Ａ Song！") == LyricsMetadata.Normalize("a song"), "Matching: width, punctuation and case normalize");
  Check(LyricsMetadata.NormalizeArtist("孫燕姿 (Yanzi Sun)") == LyricsMetadata.NormalizeArtist("孙燕姿"), "Matching: Chinese romanized artist alias");
  var wrong = Record(); wrong.duration = 130;
  Check(LrclibLyricsProvider.SelectRecord(new[] { wrong }, metadata) == null, "Matching: wrong-duration live version rejected");
  wrong = Record(); wrong.artistName = "Cover Artist";
  Check(LrclibLyricsProvider.SelectRecord(new[] { wrong }, metadata) == null, "Matching: cover artist rejected");
  wrong = Record(); wrong.trackName = "Another Song";
  Check(LrclibLyricsProvider.SelectRecord(new[] { wrong }, metadata) == null, "Matching: wrong title rejected");
  wrong = Record(); wrong.instrumental = true;
  Check(LrclibLyricsProvider.SelectRecord(new[] { wrong }, metadata) == null, "Matching: instrumental record not fabricated into lyrics");
  var plain = Record(); plain.syncedLyrics = null; plain.plainLyrics = "Original untimed test line";
  var synchronized = Record(); synchronized.albumName = "Alternate Album";
  Check(LrclibLyricsProvider.SelectRecord(new[] { plain, synchronized }, metadata) == synchronized, "Matching: synchronized lyrics preferred to untimed text");
  var exactAlbum = Record();
  Check(LrclibLyricsProvider.SelectRecord(new[] { synchronized, exactAlbum }, metadata) == exactAlbum, "Matching: matching album breaks ties");
  var handler = new Handler((request, token) => {
   Check(request.RequestUri.Scheme == "https" && request.RequestUri.Host == "lrclib.net" && request.Method == HttpMethod.Get, "Privacy: HTTPS GET only to approved LRCLIB host");
   Check(request.Headers.UserAgent.ToString().Contains("AMDesktopLyrics"), "HTTP: identified application user agent");
   Check(!request.Headers.Contains("Authorization") && !request.Headers.Contains("Cookie"), "Privacy: no account, token or cookie headers");
   string query = Uri.UnescapeDataString(request.RequestUri.Query);
   Check(query.Contains("artist_name=Original Artist") && !query.Contains("Original Artist —"), "HTTP: sends normalized artist metadata");
   return Task.FromResult(Json(Record()));
  });
  using (var provider = new LrclibLyricsProvider(handler)) {
   var document = await provider.GetAsync(Track(), CancellationToken.None);
   Check(document.IsSynchronized && document.Lines.Count == 2 && document.Source.StartsWith("LRCLIB"), "Provider: automatic remote LRC parses to real timed document");
   var cached = await provider.GetAsync(Track(), CancellationToken.None);
   Check(cached == document && handler.Count == 1, "Cache: successful track does not request again");
  }
  handler = new Handler((request, token) => Task.FromResult(request.RequestUri.AbsolutePath == "/api/get" ? new HttpResponseMessage(HttpStatusCode.NotFound) : Json(new[] { Record() })));
  using (var provider = new LrclibLyricsProvider(handler)) {
   Check((await provider.GetAsync(Track(), CancellationToken.None)).IsSynchronized && handler.Count == 2, "Provider: exact miss falls back to search");
  }
  handler = new Handler((request, token) => {
   string query = Uri.UnescapeDataString(request.RequestUri.Query);
   if (request.RequestUri.AbsolutePath == "/api/get") return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
   if (query.Contains("我懷念的")) return Task.FromResult(Json(new[] { new LrclibRecord { trackName = "我懷念的", artistName = "孫燕姿 (Yanzi Sun)", albumName = "逆光", duration = 289, syncedLyrics = "[00:00]原创测试甲\n[00:02]原创测试乙" } }));
   return Task.FromResult(Json(new LrclibRecord[0]));
  });
  using (var provider = new LrclibLyricsProvider(handler)) {
   var song = new TrackSnapshot { Title = "我怀念的", Artist = "孙燕姿 — 逆光", DurationSeconds = 289 };
   Check((await provider.GetAsync(song, CancellationToken.None)).IsSynchronized && handler.Count == 3, "Provider: simplified miss finds traditional title and artist alias");
  }
  handler = new Handler((request, token) => Task.FromResult(request.RequestUri.AbsolutePath == "/api/get" ? new HttpResponseMessage(HttpStatusCode.NotFound) : Json(new LrclibRecord[0])));
  using (var provider = new LrclibLyricsProvider(handler)) {
   Check(await provider.GetAsync(Track(), CancellationToken.None) == null, "Provider: no match is an explicit empty result");
   int requests = handler.Count; await provider.GetAsync(Track(), CancellationToken.None);
   Check(handler.Count == requests, "Cache: temporary no-match cache prevents repeated searches");
   provider.Invalidate(Track()); await provider.GetAsync(Track(), CancellationToken.None);
   Check(handler.Count > requests, "Cache: explicit retry invalidates a cached miss");
  }
  handler = new Handler((request, token) => Task.FromResult(Json(plain)));
  using (var provider = new LrclibLyricsProvider(handler)) {
   // Return the correct wire shape on each endpoint.
   handler.Callback = (request, token) => Task.FromResult(request.RequestUri.AbsolutePath == "/api/get" ? Json(plain) : Json(new[] { plain }));
   Check(!(await provider.GetAsync(Track(), CancellationToken.None)).IsSynchronized, "Provider: plain lyrics remain explicitly unsynchronized");
  }
  handler = new Handler((request, token) => { throw new TaskCanceledException("timeout"); });
  using (var provider = new LrclibLyricsProvider(handler)) {
   try { await provider.GetAsync(Track(), CancellationToken.None); Check(false, "Timeout: produces recoverable error"); }
   catch (TimeoutException) { Check(true, "Timeout: produces recoverable error"); }
  }
  handler = new Handler(async (request, token) => { await Task.Delay(5000, token); return Json(Record()); });
  using (var provider = new LrclibLyricsProvider(handler)) using (var cancel = new CancellationTokenSource(80)) {
   try { await provider.GetAsync(Track(), cancel.Token); Check(false, "Cancellation: track switch cancels pending HTTP"); }
   catch (OperationCanceledException) { Check(true, "Cancellation: track switch cancels pending HTTP"); }
  }
   var candA = new LrclibRecord { id = 101, trackName = "Original Song", artistName = "Original Artist", albumName = "Original Album", duration = 100, syncedLyrics = "[00:01]Version A" };
   var candB = new LrclibRecord { id = 202, trackName = "Original Song", artistName = "Original Artist", albumName = "Original Album", duration = 100.2, syncedLyrics = "[00:01]Version B\n[00:05]Line two" };
   var candC = new LrclibRecord { id = 303, trackName = "Original Song", artistName = "Original Artist", albumName = "Other Album", duration = 100, syncedLyrics = "[00:01]Version C" };
   var candDup = new LrclibRecord { id = 404, trackName = "Original Song", artistName = "Original Artist", albumName = "Other Album", duration = 100.1, syncedLyrics = " [00:01]Version A \r\n" };
   var candExtra = new LrclibRecord { id = 505, trackName = "Original Song", artistName = "Original Artist", albumName = "Third Album", duration = 100.5, syncedLyrics = "[00:01]Version D" };
   var ranked = LrclibLyricsProvider.SelectCandidates(new[] { candExtra, candC, candDup, candA, candB, candB }, metadata);
   Check(ranked.Count == 3 && ranked[0].id == 101 && ranked[1].id == 202 && ranked[2].id == 303,
    "Candidates: caps at top 3, deduplicates by id and lyric content, and ranks exact album + closest duration first");
   var wholeSec = new LrclibRecord { id = 601, trackName = "Original Song", artistName = "Original Artist", albumName = "Original Album", duration = 100, syncedLyrics = "[00:01]Line 1\n[00:05]Line 2" };
   var fracSec = new LrclibRecord { id = 602, trackName = "Original Song", artistName = "Original Artist", albumName = "Original Album", duration = 100, syncedLyrics = "[00:01.25]Line 1\n[00:05.50]Line 2" };
   var precisionRanked = LrclibLyricsProvider.SelectCandidates(new[] { wholeSec, fracSec }, metadata);
   Check(precisionRanked.Count == 2 && precisionRanked[0].id == 602,
    "Candidates: prefers fractional-second timestamps over whole-second timestamps on ties");
   var dupMetaSameContent = new LrclibRecord { id = 610, trackName = "Original Song", artistName = "Original Artist", albumName = "Original Album", duration = 100, syncedLyrics = "[ti:Original Song]\n[by:uploader]\n[00:01.00]Line 1\n[00:05.00]Line 2" };
   var plainCandidate = new LrclibRecord { id = 611, trackName = "Original Song", artistName = "Original Artist", albumName = "Original Album", duration = 100, plainLyrics = "Line 1\nLine 2" };
   var truthfullyUnderThree = LrclibLyricsProvider.SelectCandidates(new[] { wholeSec, fracSec, dupMetaSameContent, plainCandidate }, metadata);
   Check(truthfullyUnderThree.Count == 2 && truthfullyUnderThree[0].id == 602 && truthfullyUnderThree[1].id == 610,
    "Candidates: collapses LRC header/timestamp-format duplicates and returns 2 versions instead of padding with duplicate or plain text");
   string fullLines = string.Join("\n", Enumerable.Range(1, 12).Select(i => string.Format("[00:{0:00}.00]Line {1}", i * 3, i)));
   var fullSynced = new LrclibRecord { id = 620, trackName = "Original Song", artistName = "Original Artist", albumName = "Original Album", duration = 100, syncedLyrics = fullLines };
   var stubSynced = new LrclibRecord { id = 621, trackName = "Original Song", artistName = "Original Artist", albumName = "Original Album", duration = 100, syncedLyrics = "[00:01.00]Credit only\n[00:05.00]End" };
   var qualityOnly = LrclibLyricsProvider.SelectCandidates(new[] { fullSynced, stubSynced }, metadata);
   Check(qualityOnly.Count == 1 && qualityOnly[0].id == 620,
    "Candidates: rejects short broken stubs when full synced lyrics exist and returns fewer than 3 honestly");
   handler = new Handler((request, token) => Task.FromResult(
    request.RequestUri.AbsolutePath == "/api/get"
     ? new HttpResponseMessage(HttpStatusCode.NotFound)
     : Json(new[] {
        new LrclibRecord { id = 701, trackName = "情歌", artistName = "梁静茹", albumName = "静茹＆情歌", duration = 260, syncedLyrics = "[00:01.10]Version 1" },
        new LrclibRecord { id = 702, trackName = "情歌", artistName = "梁静茹", albumName = "静茹＆情歌", duration = 260.1, syncedLyrics = "[00:01.20]Version 2" },
        new LrclibRecord { id = 703, trackName = "情歌", artistName = "梁静茹", albumName = "精选", duration = 260, syncedLyrics = "[00:01.30]Version 3" },
        new LrclibRecord { id = 704, trackName = "情歌", artistName = "梁静茹", albumName = "精选2", duration = 260.4, syncedLyrics = "[00:01.40]Version 4" }
       })));
   using (var provider = new LrclibLyricsProvider(handler)) {
    var topDoc = await provider.GetAsync(new TrackSnapshot { Title = "情歌", Artist = "梁静茹 — 静茹＆情歌", DurationSeconds = 260 }, CancellationToken.None);
    var topState = provider.ReadCandidateState(new TrackSnapshot { Title = "情歌", Artist = "梁静茹 — 静茹＆情歌", DurationSeconds = 260 });
    Check(topDoc != null && topDoc.Lines[0].Text == "Version 1" && topState.TotalCount == 3 && handler.Count == 2,
     "Candidates: skips redundant Traditional /api/search once 3 distinct synced versions are found");
   }
   handler = new Handler((request, token) => Task.FromResult(
    request.RequestUri.AbsolutePath == "/api/get"
     ? Json(candA)
     : Json(new[] { candC, candB, candA })));
   using (var provider = new LrclibLyricsProvider(handler)) {
    var firstDoc = await provider.GetAsync(Track(), CancellationToken.None);
    var stateBefore = provider.ReadCandidateState(Track());
    Check(firstDoc.Lines[0].Text == "Version A" && handler.Count == 1 && !stateBefore.HasSearchedAll && stateBefore.TotalCount == 1,
     "Candidates: initial GetAsync uses single /api/get request");
    var secondDoc = await provider.SwitchCandidateAsync(Track(), CancellationToken.None);
    var stateAfter = provider.ReadCandidateState(Track());
    Check(secondDoc.Lines[0].Text == "Version B" && stateAfter.HasSearchedAll && stateAfter.TotalCount == 3 && stateAfter.CurrentIndex == 1 && secondDoc.Source.Contains("版本 2/3"),
     "Candidates: SwitchCandidateAsync lazily loads /api/search and advances to version 2/3");
    var thirdDoc = await provider.SwitchCandidateAsync(Track(), CancellationToken.None);
    Check(thirdDoc.Lines[0].Text == "Version C" && thirdDoc.Source.Contains("版本 3/3"),
     "Candidates: SwitchCandidateAsync cycles to version 3/3");
    var wrappedDoc = await provider.SwitchCandidateAsync(Track(), CancellationToken.None);
    Check(wrappedDoc.Lines[0].Text == "Version A" && wrappedDoc.Source.Contains("版本 1/3"),
     "Candidates: SwitchCandidateAsync wraps around to version 1/3");
    var savedIds = provider.ReadPreferredIds();
    Check(savedIds.ContainsKey(Track().Key) && savedIds[Track().Key] == 101,
     "Candidates: records preferred record id per track");
    provider.SetPreferredId(Track().Key, 202);
    provider.Invalidate(Track());
    var restoredDoc = await provider.GetAsync(Track(), CancellationToken.None);
    Check(restoredDoc.Lines[0].Text == "Version B" && restoredDoc.Source.Contains("版本 2/3"),
     "Candidates: preferred record id selects chosen version after cache invalidation or restart");
   }
   handler = new Handler((request, token) => Task.FromResult(
    request.RequestUri.AbsolutePath == "/api/get"
     ? Json(candA)
     : Json(new[] { candA })));
   using (var provider = new LrclibLyricsProvider(handler)) {
    await provider.GetAsync(Track(), CancellationToken.None);
    var singleDoc = await provider.SwitchCandidateAsync(Track(), CancellationToken.None);
    var singleState = provider.ReadCandidateState(Track());
    Check(singleDoc != null && singleDoc.Lines[0].Text == "Version A" && singleState.HasSearchedAll && singleState.TotalCount == 1,
     "Candidates: single-candidate track remains stable after SwitchCandidateAsync");
   }
  await RunMultiSourceTests();

  handler = new Handler((request, token) => {
   var response = new HttpResponseMessage((HttpStatusCode)429);
   response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(1));
   return Task.FromResult(response);
  });
  using (var provider = new LrclibLyricsProvider(handler)) {
   for (int attempt = 0; attempt < 2; attempt++) {
    try { await provider.GetAsync(Track(), CancellationToken.None); Check(false, "Rate limit: enforced"); }
    catch (InvalidOperationException) { Check(true, "Rate limit: enforced"); }
   }
   Check(handler.Count == 1, "Rate limit: Retry-After blocks a second request");
  }
 }
 static async Task RunMultiSourceTests() {
  var song = new TrackSnapshot { SourceAppId = "AppleMusic", Title = "七里香", Artist = "周杰伦", Album = "七里香", DurationSeconds = 299 };
  string qrcInner = "[1000,2000]窗(1000,400)外(1400,600)麻(2000,500)雀(2500,500)";
  string qrcXmlPayload = "<?xml version=\"1.0\" encoding=\"utf-8\"?><QrcInfos><LyricInfo><Lyric_1 LyricType=\"1\" LyricContent=\"" + qrcInner + "\"/></LyricInfo></QrcInfos>";
  string qrcHex = QrcParser.EncryptHexForTest(qrcXmlPayload);
  var qqHandler = new Handler((request, token) => {
   string abs = request.RequestUri.AbsolutePath;
   if (abs.Contains("client_search_cp")) {
    return Task.FromResult(Json(new {
     data = new {
      song = new {
       list = new object[] {
        new { songid = 99901, songmid = "wrongmid", songname = "七里香 (Live)", interval = 350, albumname = "Live", singer = new[] { new { name = "周杰伦" } } },
        new { songid = 12345, songmid = "001qrx", songname = "七里香", interval = 299, albumname = "七里香", singer = new[] { new { name = "周杰伦" } } }
       }
      }
     }
    }));
   }
   if (abs.Contains("lyric_download.fcg")) {
    string xml = "<root><content><![CDATA[" + qrcHex + "]]></content><contentts><![CDATA[[00:01.00]Sparrow outside the window]]></contentts><contentroma></contentroma></root>";
    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(xml, System.Text.Encoding.UTF8, "application/xml") });
   }
   return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
  });

  var neHandler = new Handler((request, token) => {
   string abs = request.RequestUri.AbsolutePath;
   if (abs.Contains("search/get")) {
    return Task.FromResult(Json(new {
     result = new {
      songs = new object[] {
       new { id = 88801, name = "七里香", duration = 299000, album = new { name = "七里香" }, artists = new[] { new { name = "周杰伦" } } }
      }
     }
    }));
   }
   if (abs.Contains("song/lyric")) {
    return Task.FromResult(Json(new {
     yrc = new { lyric = "[1000,2000](1000,500,0)窗(1500,500,0)外(2000,500,0)的(2500,500,0)麻(3000,500,0)雀" },
     tlyric = new { lyric = "[00:01.00]Outside sparrow" },
     romalrc = new { lyric = "[00:01.00]chuang wai" }
    }));
   }
   return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
  });

  var lrclibA = new LrclibRecord { id = 77701, trackName = "七里香", artistName = "周杰伦", albumName = "七里香", duration = 299, syncedLyrics = "[00:01.00]LRCLIB Version 1" };
  var lrclibB = new LrclibRecord { id = 77702, trackName = "七里香", artistName = "周杰伦", albumName = "七里香", duration = 299.1, syncedLyrics = "[00:01.10]LRCLIB Version 2\n[00:05.00]Second line" };
  var lrclibC = new LrclibRecord { id = 77703, trackName = "七里香", artistName = "周杰伦", albumName = "精选", duration = 299, syncedLyrics = "[00:01.20]LRCLIB Version 3" };
  var lrclibHandler = new Handler((request, token) => Task.FromResult(
   request.RequestUri.AbsolutePath == "/api/get" ? Json(lrclibA) : Json(new[] { lrclibC, lrclibB, lrclibA })));

  using (var qq = new QqMusicLyricsProvider(qqHandler))
  using (var ne = new NetEaseLyricsProvider(neHandler))
  using (var lrc = new LrclibOnlineSourceAdapter(new LrclibLyricsProvider(lrclibHandler), true))
  using (var multi = new MultiSourceLyricsProvider(new IOnlineLyricsSource[] { qq, ne, lrc }, TimeSpan.FromSeconds(5))) {
   var doc1 = await multi.GetAsync(song, CancellationToken.None);
   var state1 = multi.ReadCandidateState(song);
   Check(doc1 != null && doc1.ProviderId == "qq" && doc1.IsWordSynchronized &&
    doc1.Lines[0].Translation == "Sparrow outside the window" &&
    doc1.Source.Contains("QQ 音乐（逐字）") && doc1.Source.Contains("版本 1/5") &&
    state1.TotalCount == 5 && state1.CurrentIndex == 0 && state1.HasSearchedAll,
    "MultiSource: selects QQ QRC word-synced Top 1 and exposes all source plus LRCLIB Top-3 candidates");

   var doc2 = await multi.SwitchCandidateAsync(song, CancellationToken.None);
   var state2 = multi.ReadCandidateState(song);
   Check(doc2 != null && doc2.ProviderId == "netease" && doc2.IsWordSynchronized &&
    doc2.Lines[0].Romanization == "chuang wai" &&
    doc2.Source.Contains("网易云音乐（逐字）") && doc2.Source.Contains("版本 2/5") &&
    state2.CurrentIndex == 1 && state2.TotalCount == 5,
    "MultiSource: SwitchCandidateAsync cycles cleanly to NetEase YRC 2/5");

   var doc3 = await multi.SwitchCandidateAsync(song, CancellationToken.None);
   Check(doc3 != null && doc3.ProviderId == "lrclib" && !doc3.IsWordSynchronized &&
    doc3.Lines[0].Text == "LRCLIB Version 1" && doc3.Source.Contains("LRCLIB（逐行）") && doc3.Source.Contains("版本 3/5"),
    "MultiSource: SwitchCandidateAsync reaches LRCLIB version 1/3");

   var doc4 = await multi.SwitchCandidateAsync(song, CancellationToken.None);
   Check(doc4 != null && doc4.ProviderId == "lrclib" && doc4.Lines[0].Text == "LRCLIB Version 2" && doc4.Source.Contains("版本 4/5"),
    "MultiSource: SwitchCandidateAsync reaches LRCLIB version 2/3");

   var doc5 = await multi.SwitchCandidateAsync(song, CancellationToken.None);
   Check(doc5 != null && doc5.ProviderId == "lrclib" && doc5.Lines[0].Text == "LRCLIB Version 3" && doc5.Source.Contains("版本 5/5") &&
    lrc.Provider.ReadPreferredIds()[song.Key] == 77703,
    "MultiSource: SwitchCandidateAsync reaches LRCLIB version 3/3 and persists its record id");

   var docWrap = await multi.SwitchCandidateAsync(song, CancellationToken.None);
   Check(docWrap != null && docWrap.ProviderId == "qq" && docWrap.Source.Contains("版本 1/5"),
    "MultiSource: SwitchCandidateAsync wraps back to 1/5");

   multi.SetPreferredSource(song.Key, "netease");
   multi.Invalidate(song);
   var restored = await multi.GetAsync(song, CancellationToken.None);
   Check(restored != null && restored.ProviderId == "netease" && restored.Source.Contains("版本 2/5"),
    "MultiSource: PreferredSources restores user-chosen source after cache invalidation");

   multi.SetPreferredSource(song.Key, "lrclib");
   multi.Invalidate(song);
   var restoredLrclib = await multi.GetAsync(song, CancellationToken.None);
   Check(restoredLrclib != null && restoredLrclib.ProviderId == "lrclib" && restoredLrclib.Lines[0].Text == "LRCLIB Version 3" && restoredLrclib.Source.Contains("版本 5/5"),
    "MultiSource: preferred LRCLIB record restores version 3/3 after cache invalidation");

   multi.Invalidate(song, true);
   var prefsAfterClear = multi.ReadPreferredSources();
   var idsAfterClear = lrc.Provider.ReadPreferredIds();
   var resetDoc = await multi.GetAsync(song, CancellationToken.None);
   Check(!prefsAfterClear.ContainsKey(song.Key) && !idsAfterClear.ContainsKey(song.Key) &&
    resetDoc != null && resetDoc.ProviderId == "qq" && resetDoc.Source.Contains("版本 1/5"),
    "MultiSource: Invalidate(track, true) clears preferredSources and lrclib preferredIds and restores default priority");

   for (int i = 0; i < 135; i++) {
    multi.SetPreferredSource("cap-track-" + i, "netease");
    lrc.Provider.SetPreferredId("cap-track-" + i, 1000 + i);
   }
   var cappedSources = multi.ReadPreferredSources();
   var cappedIds = lrc.Provider.ReadPreferredIds();
   Check(cappedSources.Count == 128 && !cappedSources.ContainsKey("cap-track-0") && cappedSources.ContainsKey("cap-track-134"),
    "MultiSource: caps preferredSources at 128 and evicts oldest entries");
   Check(cappedIds.Count == 128 && !cappedIds.ContainsKey("cap-track-0") && cappedIds.ContainsKey("cap-track-134") && cappedIds["cap-track-134"] == 1134,
    "LrclibLyricsProvider: caps preferredIds at 128 and evicts oldest entries");
  }

  int retryCalls = 0;
  var retrySource = new StubOnlineSource("qq", "QQ 音乐", (t, ct) => {
   retryCalls++;
   if (retryCalls == 1) return Task.FromResult<LyricDocument>(null);
   var retryDoc = LrcParser.Parse("[00:01.00]Recovered", "");
   retryDoc.ProviderId = "qq";
   return Task.FromResult(retryDoc);
  });
  using (var retryProvider = new MultiSourceLyricsProvider(new IOnlineLyricsSource[] { retrySource }, TimeSpan.FromSeconds(2))) {
   Check(await retryProvider.GetAsync(song, CancellationToken.None) == null && retryCalls == 1,
    "Retry: first no-match is cached");
   Check(await retryProvider.GetAsync(song, CancellationToken.None) == null && retryCalls == 1,
    "Retry: ordinary lookup does not bypass the temporary no-match cache");
   retryProvider.Invalidate(song);
   var recovered = await retryProvider.GetAsync(song, CancellationToken.None);
   Check(recovered != null && retryCalls == 2,
    "Retry: explicit retry invalidates the no-match cache and requests again");
  }

  var slowFailingSource = new StubOnlineSource("qq", "QQ 音乐", async (t, ct) => {
   await Task.Delay(5000, ct);
   return null;
  });
  var okNetEase = new StubOnlineSource("netease", "网易云音乐", (t, ct) => {
   var d = YrcParser.Parse("[1000,1000](1000,500,0)测(1500,500,0)试", "");
   d.ProviderId = "netease";
   return Task.FromResult(d);
  });
  var okLrclib = new StubOnlineSource("lrclib", "LRCLIB", (t, ct) => {
   var d = LrcParser.Parse("[00:01.00]测试行", "");
   d.ProviderId = "lrclib";
   return Task.FromResult(d);
  });
  using (var twoHit = new MultiSourceLyricsProvider(new IOnlineLyricsSource[] { slowFailingSource, okNetEase, okLrclib }, TimeSpan.FromMilliseconds(150))) {
   var d = await twoHit.GetAsync(song, CancellationToken.None);
   var s = twoHit.ReadCandidateState(song);
   Check(d != null && d.ProviderId == "netease" && s.TotalCount == 2 && d.Source.Contains("版本 1/2"),
    "MultiSource: isolates timed-out source and exposes exact 1/2 count without padding");
  }

  var singleHit = new StubOnlineSource("lrclib", "LRCLIB", (t, ct) => {
   var d = LrcParser.Parse("[00:01.00]单源结果", "");
   d.ProviderId = "lrclib";
   return Task.FromResult(d);
  });
  var throwingHit = new StubOnlineSource("qq", "QQ 音乐", (t, ct) => { throw new HttpRequestException("mock error"); });
  using (var oneHit = new MultiSourceLyricsProvider(new IOnlineLyricsSource[] { throwingHit, singleHit }, TimeSpan.FromSeconds(2))) {
   var d = await oneHit.GetAsync(song, CancellationToken.None);
   var s = oneHit.ReadCandidateState(song);
   Check(d != null && d.ProviderId == "lrclib" && s.TotalCount == 1 && s.HasSearchedAll && !d.Source.Contains("版本 "),
    "MultiSource: isolates source exception and reports TotalCount=1 when only 1 source hits");
  }
 }
 sealed class StubOnlineSource : IOnlineLyricsSource {
  readonly Func<TrackSnapshot, CancellationToken, Task<LyricDocument>> fn;
  public string ProviderId { get; private set; }
  public string DisplayName { get; private set; }
  public StubOnlineSource(string providerId, string displayName, Func<TrackSnapshot, CancellationToken, Task<LyricDocument>> fn) {
   ProviderId = providerId;
   DisplayName = displayName;
   this.fn = fn;
  }
  public Task<LyricDocument> FetchBestAsync(TrackSnapshot track, CancellationToken cancellationToken) { return fn(track, cancellationToken); }
  public void Dispose() { }
 }
 class Handler : HttpMessageHandler {
  public Func<HttpRequestMessage,CancellationToken,Task<HttpResponseMessage>> Callback;
  public int Count;
  public Handler(Func<HttpRequestMessage,CancellationToken,Task<HttpResponseMessage>> callback) { Callback = callback; }
  protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) { Count++; return Callback(request,token); }
 }
}
