using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AMLyrics;

namespace AMLyricsTests {
 sealed class StubHandler : HttpMessageHandler {
  readonly Func<HttpRequestMessage, HttpResponseMessage> responder;
  public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) { this.responder = responder; }
  protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
   return Task.FromResult(responder(request));
  }
 }

 static class Program {
  static int passed;
  static int failed;
  static void Check(bool cond, string name) {
   if (cond) { passed++; Console.WriteLine("PASS " + name); }
   else { failed++; Console.WriteLine("FAIL " + name); }
  }

  static int Main() {
   TestPlaybackClock();
   TestLyricsAutoCalibrator();
   TestProviderScopedTiming();
   TestKrcAndBalancedMatching();
   TestAmllAndFiveSourcePriority().GetAwaiter().GetResult();
   Console.WriteLine(string.Format("{0} Stage 3 checks; {1} failed.", passed + failed, failed));
   return failed == 0 ? 0 : 1;
  }

  static MediaSample MakeSample(string title, double pos, bool playing, DateTime updatedUtc, DateTime capturedUtc, double duration = 200.0) {
   return new MediaSample {
    Status = "Connected",
    TimelineReliable = true,
    TimelineUpdatedUtc = updatedUtc,
    RawPositionSeconds = pos,
    ReceivedAtUtc = capturedUtc,
    Track = new TrackSnapshot {
     SourceAppId = "AppleMusic.Test",
     IsAppleMusic = true,
     Title = title,
     Artist = "测试歌手",
     PositionSeconds = pos,
     DurationSeconds = duration,
     PlaybackRate = 1.0,
     IsPlaying = playing,
     CapturedAtUtc = capturedUtc
    }
   };
  }

  static void TestPlaybackClock() {
   double mono = 100.0;
   var clock = new PlaybackClock(() => mono);
   DateTime t0 = DateTime.UtcNow;
   DateTime u0 = t0.AddSeconds(-1);

   double p0 = clock.UpdateAndRead(MakeSample("SongA", 10.0, true, u0, t0), t0);
   Check(Math.Abs(p0 - 10.0) < 0.01, "PlaybackClock: initial anchor matches reported position");

   // Duplicate TimelineUpdatedUtc with noisy reported position is ignored (pure monotonic 1.0x)
   mono = 101.0;
   double p1 = clock.UpdateAndRead(MakeSample("SongA", 11.45, true, u0, t0), t0);
   Check(Math.Abs(p1 - 11.0) < 0.01, "PlaybackClock: ignores duplicate TimelineUpdatedUtc jitter");

   // Single-shot micro glitch (< 0.35s) does not snap
   mono = 102.0;
   double p2 = clock.UpdateAndRead(MakeSample("SongA", 12.25, true, u0.AddSeconds(2), t0), t0);
   Check(Math.Abs(p2 - 12.0) < 0.01, "PlaybackClock: ignores single small SMTC glitch");

   // 3 consecutive same-sign drift samples trigger smooth PLL slew (<= 0.06s)
   mono = 103.0;
   clock.UpdateAndRead(MakeSample("SongA", 13.25, true, u0.AddSeconds(3), t0), t0);
   mono = 104.0;
   double p4 = clock.UpdateAndRead(MakeSample("SongA", 14.25, true, u0.AddSeconds(4), t0), t0);
   Check(p4 > 14.01 && p4 <= 14.07, "PlaybackClock: 3-sample drift streak applies bounded smooth slew");

   // Hard Seek (>= 1.0s) snaps immediately and flags WasRecentlySeeked
   mono = 105.0;
   double pSeek = clock.UpdateAndRead(MakeSample("SongA", 50.0, true, u0.AddSeconds(5), t0), t0);
   Check(Math.Abs(pSeek - 50.0) < 0.01 && clock.WasRecentlySeeked(1.5), "PlaybackClock: >= 1.0s seek re-anchors immediately and sets seek guard");

   // Stale track switch protection: new song with same old TimelineUpdatedUtc and > 3.0s clamps to 0.0
   mono = 106.0;
   double pSwitch = clock.UpdateAndRead(MakeSample("SongB", 51.0, true, u0.AddSeconds(5), t0), t0);
   Check(Math.Abs(pSwitch - 0.0) < 0.01, "PlaybackClock: stale track-switch position clamps to 0.0");

   // Pause freezes monotonic advancement
   mono = 107.0;
   clock.UpdateAndRead(MakeSample("SongB", 1.0, false, u0.AddSeconds(7), t0), t0);
   mono = 112.0;
   double pPaused = clock.UpdateAndRead(MakeSample("SongB", 1.0, false, u0.AddSeconds(7), t0), t0);
   Check(Math.Abs(pPaused - 1.0) < 0.01, "PlaybackClock: paused state freezes position");

   // Integer-floored SMTC ticks on ~1.026s cadence must NOT drag monotonic clock backward
   clock.Reset();
   double intMono = 200.0;
   var intClock = new PlaybackClock(() => intMono);
   DateTime baseUtc = DateTime.UtcNow;
   Func<int, double, MediaSample> makeIntTick = (rawSec, elapsedWall) => {
    DateTime tu = baseUtc.AddSeconds(elapsedWall);
    DateTime cap = tu.AddMilliseconds(40);
    return new MediaSample {
     Status = "Connected",
     TimelineReliable = true,
     TimelineUpdatedUtc = tu,
     RawPositionSeconds = rawSec,
     ReceivedAtUtc = cap,
     Track = new TrackSnapshot {
      SourceAppId = "AppleMusic.Test", IsAppleMusic = true, Title = "FloorSong", Artist = "A",
      PositionSeconds = rawSec + 0.04, DurationSeconds = 200.0, PlaybackRate = 1.0, IsPlaying = true, CapturedAtUtc = cap
     }
    };
   };
   intClock.UpdateAndRead(makeIntTick(10, 0.0), baseUtc.AddMilliseconds(40));
   double driftedPos = 0.0;
   for (int step = 1; step <= 12; step++) {
    double wall = step * 1.026;
    intMono = 200.0 + wall;
    driftedPos = intClock.UpdateAndRead(makeIntTick(10 + step, wall), baseUtc.AddSeconds(wall).AddMilliseconds(40));
   }
   double expectedSmooth = 10.04 + 12 * 1.026;
   Check(Math.Abs(driftedPos - expectedSmooth) < 0.05,
    "PlaybackClock: 1.026s integer-floor SMTC ticks do not slew clock backward into floor trough");
  }

  static void TestLyricsAutoCalibrator() {
   var cal = new LyricsAutoCalibrator();
   var doc = new LyricDocument {
    IsSynchronized = true,
    ProviderId = "qq",
    Lines = new List<LyricLine> {
     new LyricLine(10.0, "第一句歌词"),
     new LyricLine(15.0, "第二句歌词"),
     new LyricLine(20.0, "第三句歌词")
    }
   };
   Func<int, NativeLyricsSnapshot> snap = idx => new NativeLyricsSnapshot {
    Availability = NativeLyricsAvailability.Available,
    ActiveIndex = idx,
    Entries = new List<NativeLyricEntry> {
     new NativeLyricEntry { Text = "第一句歌词" },
     new NativeLyricEntry { Text = "第二句歌词" },
     new NativeLyricEntry { Text = "第三句歌词" }
    }
   };

   // Initial observation sets baseline index
   Check(cal.Observe("Track1", "qq", doc, snap(0), 9.2, false, false) == null, "AutoCalibrator: initial index emits no premature suggestion");
   // Strict +1 transition: residual = 15.0 - 14.2 = +0.80
   Check(cal.Observe("Track1", "qq", doc, snap(1), 14.2, false, false) == null, "AutoCalibrator: single transition waits for confirmation");
   // Second +1 transition: residual = 20.0 - 19.15 = +0.85 -> median ~0.80/0.85
   var s = cal.Observe("Track1", "qq", doc, snap(2), 19.15, false, false);
   Check(s != null && Math.Abs(s.SuggestedAbsoluteOffset - 0.85) <= 0.06, "AutoCalibrator: converges on 2 consistent transitions");
   // Respects user explicit offset
   cal.Reset("Track1", "qq");
   cal.Observe("Track1", "qq", doc, snap(0), 9.2, false, true);
   Check(cal.Observe("Track1", "qq", doc, snap(1), 14.2, false, true) == null, "AutoCalibrator: never overrides explicit user offset");
   // Skips AMLL and apple_cache native masters
   Check(cal.Observe("Track1", "amll", doc, snap(1), 14.2, false, false) == null, "AutoCalibrator: skips amll native master");
   Check(cal.Observe("Track1", "apple_cache", doc, snap(1), 14.2, false, false) == null, "AutoCalibrator: skips apple_cache native master");
  }

  static void TestProviderScopedTiming() {
   var timing = new LyricTiming();
   Check(Math.Abs(timing.Read("K1", "amll") - LyricTiming.NativeDefaultLeadSeconds) < 0.001, "LyricTiming: amll defaults to 1.2s SMTC lead");
   Check(Math.Abs(timing.Read("K1", "apple_cache") - LyricTiming.NativeDefaultLeadSeconds) < 0.001, "LyricTiming: apple_cache defaults to 1.2s SMTC lead");
   Check(Math.Abs(timing.Read("K1", "qq") - 1.5) < 0.001, "LyricTiming: qq defaults to 1.5s lead");
   timing.SetAbsolute("K1", "qq", 2.4);
   Check(Math.Abs(timing.Read("K1", "qq") - 2.4) < 0.001 && Math.Abs(timing.Read("K1", "netease") - 1.5) < 0.001,
    "LyricTiming: provider-scoped offsets are isolated across sources");
  }

  static void TestKrcAndBalancedMatching() {
   string langJson = "{\"content\":[{\"type\":1,\"lyricContent\":[[\"Hello world\"]]},{\"type\":0,\"lyricContent\":[[\"ni hao\"]]}]}";
   string krc = "[language:" + Convert.ToBase64String(Encoding.UTF8.GetBytes(langJson)) + "]\n[1000,2000]<0,1000,0>你<1000,1000,0>好";
   string enc = KrcParser.EncryptBase64ForTest(krc);
   var doc = KrcParser.Parse(enc, "酷狗");
   Check(doc != null && doc.IsWordSynchronized && doc.Lines.Count == 1 && doc.Lines[0].Words.Count == 2 &&
    Math.Abs(doc.Lines[0].Words[1].StartSeconds - 2.0) < 0.01 && doc.Lines[0].Translation == "Hello world",
    "KrcParser: decrypts XOR+zlib KRC, resolves relative word offsets, and attaches translation");

   var target = LyricsMetadata.FromTrack(new TrackSnapshot { Title = "晴天 (Remastered 2020)", Artist = "周杰伦 & 费玉清", DurationSeconds = 269.0 });
   bool exact; int tier;
   bool matched = OnlineMatchScorer.IsTrackMatch("晴天", "周杰伦", 274.0, target, false, out exact, out tier);
   Check(matched && tier == 2, "OnlineMatchScorer: balanced tiered matching accepts multi-artist + suffix strip + 5s Tier-2 tolerance");
  }

  static async Task TestAmllAndFiveSourcePriority() {
   string indexLine = "{\"rawLyricFile\":\"test.ttml\",\"metadata\":[[\"musicName\",[\"Demo Song\"]],[\"artists\",[\"Demo Artist\"]]]}\n";
   string ttml = "<tt xmlns=\"http://www.w3.org/ns/ttml\"><body><div><p begin=\"00:01.000\" end=\"00:03.000\"><span begin=\"00:01.000\" end=\"00:02.000\">Hi</span><span begin=\"00:02.000\" end=\"00:03.000\"> there</span></p></div></body></tt>";
   var amllHandler = new StubHandler(req => {
    string body = req.RequestUri.AbsoluteUri.EndsWith(".jsonl") ? indexLine : ttml;
    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "text/plain") };
   });
   using (var amll = new AmllTtmlLyricsProvider(amllHandler, "https://example.test/index.jsonl", "https://example.test/raw/"))
   using (var multi = new MultiSourceLyricsProvider(new IOnlineLyricsSource[] { amll })) {
    var track = new TrackSnapshot { SourceAppId = "AppleMusic.Test", IsAppleMusic = true, Title = "Demo Song", Artist = "Demo Artist", DurationSeconds = 180 };
    var doc = await multi.GetAsync(track, CancellationToken.None);
    Check(doc != null && doc.ProviderId == "amll" && doc.IsWordSynchronized && doc.Lines.Count == 1,
     "AmllTtmlLyricsProvider: resolves GitHub JSONL index and parses TTML word-synced document");
   }
  }
 }
}
