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
   TestSweepTimeSmoother();
   TestTimedLineScrollShift();
   TestLyricsAutoCalibrator();
   TestNativeLyricsLowIntensityPolling();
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

  static void TestSweepTimeSmoother() {
   // 1. Positive offset catch-up: monotonic, speed within [0.45x, 1.85x], converges within 0.8s without overshoot
   double mono = 100.0;
   var smoother = new SweepTimeSmoother(() => mono);
   smoother.SnapTo(10.0);
   Check(!smoother.IsConverging, "SweepTimeSmoother: not converging immediately after SnapTo");

   double dt = 0.02;
   double prev = smoother.CurrentPosition;
   bool monoOk = true;
   bool speedOk = true;
   bool noOvershoot = true;
   double target = 10.15;
   for (int i = 1; i <= 40; i++) { // 40 * 0.02s = 0.80s
    mono += dt;
    target += dt;
    double next = smoother.Advance(target, 1.0, true, false);
    double step = next - prev;
    if (next < prev - 1e-9) monoOk = false;
    if (step < dt * SweepTimeSmoother.MinSpeedFactor - 1e-9 || step > dt * SweepTimeSmoother.MaxSpeedFactor + 1e-9) speedOk = false;
    if (next > target + 1e-9) noOvershoot = false;
    prev = next;
   }
   Check(monoOk, "SweepTimeSmoother: positive catch-up advances monotonically");
   Check(speedOk, "SweepTimeSmoother: positive catch-up speed stays within [0.45x, 1.85x]");
   Check(noOvershoot, "SweepTimeSmoother: positive catch-up does not overshoot target");
   Check(Math.Abs(prev - target) < SweepTimeSmoother.LockDeadbandSeconds && !smoother.IsConverging,
    "SweepTimeSmoother: positive catch-up converges and locks within 0.8s");

   // Large positive offset (0.80s) verifies 1.85x speed cap
   mono = 200.0;
   smoother.SnapTo(10.0);
   mono += 0.02;
   double cappedStep = smoother.Advance(10.80, 1.0, true, false) - 10.0;
   Check(Math.Abs(cappedStep - 0.02 * SweepTimeSmoother.MaxSpeedFactor) < 1e-6 && smoother.IsConverging,
    "SweepTimeSmoother: large positive offset clamps step to 1.85x and sets IsConverging");

   // 2. Negative offset correction: gentle slowdown >= 0.45x, never goes backward, smooth convergence
   mono = 300.0;
   smoother.SnapTo(10.50);
   prev = smoother.CurrentPosition;
   double negTarget = 10.10;
   bool negNoBackward = true;
   bool negMinSpeedOk = true;
   bool negNoOvershoot = true;
   for (int i = 1; i <= 50; i++) {
    mono += dt;
    negTarget += dt;
    double next = smoother.Advance(negTarget, 1.0, true, false);
    double step = next - prev;
    if (next < prev - 1e-9) negNoBackward = false;
    if (step < dt * SweepTimeSmoother.MinSpeedFactor - 1e-9 || step > dt * SweepTimeSmoother.MaxSpeedFactor + 1e-9) negMinSpeedOk = false;
    if (next < negTarget - 1e-9) negNoOvershoot = false;
    prev = next;
   }
   Check(negNoBackward, "SweepTimeSmoother: negative offset correction never moves backward");
   Check(negMinSpeedOk, "SweepTimeSmoother: negative offset correction speed stays >= 0.45x");
   Check(negNoOvershoot, "SweepTimeSmoother: negative offset correction does not undershoot target");
   Check(Math.Abs(prev - negTarget) < 0.02, "SweepTimeSmoother: negative offset smoothly converges");

   // 3. Immediate snap on >= 2.5s jump, paused state (isPlaying=false), and snapImmediate=true
   mono = 400.0;
   smoother.SnapTo(20.0);
   mono += dt;
   double snapLarge = smoother.Advance(22.55, 1.0, true, false);
   Check(Math.Abs(snapLarge - 22.55) < 1e-9 && !smoother.IsConverging,
    "SweepTimeSmoother: >= 2.5s offset snaps immediately");

   mono += dt;
   double snapPaused = smoother.Advance(23.10, 1.0, false, false);
   Check(Math.Abs(snapPaused - 23.10) < 1e-9 && !smoother.IsConverging,
    "SweepTimeSmoother: isPlaying=false snaps immediately");

   smoother.Advance(23.10, 1.0, true, false);
   mono += dt;
   double snapFlag = smoother.Advance(23.60, 1.0, true, true);
   Check(Math.Abs(snapFlag - 23.60) < 1e-9 && !smoother.IsConverging,
    "SweepTimeSmoother: snapImmediate=true snaps immediately");

   // 4. Deadband < 0.004s locks precisely and clears IsConverging
   mono = 500.0;
   smoother.SnapTo(30.0);
   mono += dt;
   double deadbandTarget = 30.0 + dt + 0.002;
   double locked = smoother.Advance(deadbandTarget, 1.0, true, false);
   Check(Math.Abs(locked - deadbandTarget) < 1e-9 && !smoother.IsConverging,
    "SweepTimeSmoother: < 0.004s error locks precisely and clears IsConverging");
  }

  static void TestTimedLineScrollShift() {
   // 1. No overflow or invalid inputs return 0.0
   Check(KaraokeSweepMath.ComputeTimedLineScrollShift(12.0, 10.0, 15.0, 500.0, 400.0, true) == 0.0,
    "ComputeTimedLineScrollShift: no overflow returns 0.0");
   Check(KaraokeSweepMath.ComputeTimedLineScrollShift(12.0, 15.0, 10.0, 500.0, 700.0, true) == 0.0,
    "ComputeTimedLineScrollShift: invalid window (end <= start) returns 0.0");
   Check(KaraokeSweepMath.ComputeTimedLineScrollShift(double.NaN, 10.0, 15.0, 500.0, 700.0, true) == 0.0,
    "ComputeTimedLineScrollShift: NaN playbackSeconds returns 0.0");
   Check(KaraokeSweepMath.ComputeTimedLineScrollShift(10.02, 10.0, 10.03, 500.0, 700.0, true) == 0.0,
    "ComputeTimedLineScrollShift: < 0.05s duration returns 0.0");

   // 2. 2s short line: headHold=0.20s, tailHold=0.24s, travel=1.56s, maxShift=202 (with stroke)
   double max2 = 202.0;
   double s2Head = KaraokeSweepMath.ComputeTimedLineScrollShift(10.19, 10.0, 12.0, 500.0, 700.0, true);
   double s2Mid = KaraokeSweepMath.ComputeTimedLineScrollShift(10.98, 10.0, 12.0, 500.0, 700.0, true); // 0.20 + 0.78 = 0.98 -> progress=0.5
   double s2Tail = KaraokeSweepMath.ComputeTimedLineScrollShift(11.77, 10.0, 12.0, 500.0, 700.0, true);
   Check(s2Head == 0.0, "ComputeTimedLineScrollShift: 2s line holds at 0 during 0.20s headHold");
   Check(Math.Abs(s2Mid - (-max2 * 0.5)) < 0.01, "ComputeTimedLineScrollShift: 2s line reaches 50% at midpoint");
   Check(Math.Abs(s2Tail - (-max2)) < 0.01, "ComputeTimedLineScrollShift: 2s line reaches -maxShift at 0.24s tailHold");

   // 3. 5s long line: headHold=0.50s, tailHold=0.60s, travel=3.90s, strict monotonic one-way
   double max5 = 200.0; // strokeEnabled=false -> exact contentSpan - viewportSpan
   Check(KaraokeSweepMath.ComputeTimedLineScrollShift(10.49, 10.0, 15.0, 500.0, 700.0, false) == 0.0,
    "ComputeTimedLineScrollShift: 5s line holds at 0 during 0.50s headHold");
   double s5Quarter = KaraokeSweepMath.ComputeTimedLineScrollShift(11.475, 10.0, 15.0, 500.0, 700.0, false); // 0.50 + 0.975 = 1.475 -> 25%
   double s5ThreeQuarter = KaraokeSweepMath.ComputeTimedLineScrollShift(13.425, 10.0, 15.0, 500.0, 700.0, false); // 0.50 + 2.925 = 3.425 -> 75%
   Check(Math.Abs(s5Quarter - (-50.0)) < 0.05 && Math.Abs(s5ThreeQuarter - (-150.0)) < 0.05,
    "ComputeTimedLineScrollShift: 5s line progresses linearly through mid travel");
   bool oneWayOk = true;
   double prevShift = 0.0;
   for (int i = 0; i <= 100; i++) {
    double t = 10.0 + i * 0.05;
    double cur = KaraokeSweepMath.ComputeTimedLineScrollShift(t, 10.0, 15.0, 500.0, 700.0, false);
    if (cur > prevShift + 1e-9 || cur < -max5 - 1e-9 || cur > 1e-9) oneWayOk = false;
    prevShift = cur;
   }
   Check(oneWayOk && Math.Abs(prevShift - (-max5)) < 1e-6,
    "ComputeTimedLineScrollShift: 5s line is strictly one-way non-increasing and stays at -maxShift");

   // 4. 20s interlude/final line capped at 9.0s (headHold=0.80s, tailHold=1.00s)
   double s20At9 = KaraokeSweepMath.ComputeTimedLineScrollShift(19.0, 10.0, 30.0, 500.0, 700.0, false);
   double s20At85 = KaraokeSweepMath.ComputeTimedLineScrollShift(18.5, 10.0, 30.0, 500.0, 700.0, false);
   Check(Math.Abs(s20At85 - (-max5)) < 1e-6 && Math.Abs(s20At9 - (-max5)) < 1e-6,
    "ComputeTimedLineScrollShift: 20s line caps at 9.0s and finishes at -maxShift");

   // 5. 0.5s ultra-short line compresses holds to preserve >= 70% travel (total hold = 0.15s, travel = 0.35s)
   double s05Mid = KaraokeSweepMath.ComputeTimedLineScrollShift(10.25, 10.0, 10.5, 500.0, 700.0, false);
   Check(s05Mid < -80.0 && s05Mid > -120.0,
    "ComputeTimedLineScrollShift: 0.5s ultra-short line compresses holds and scrolls smoothly in middle");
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

   // Low-intensity recheck mode (hasRememberedAutoOffset=true)
   var recheckDoc = new LyricDocument {
    IsSynchronized = true,
    ProviderId = "qq",
    Lines = new List<LyricLine> {
     new LyricLine(10.0, "第一句歌词"),
     new LyricLine(15.0, "第二句歌词"),
     new LyricLine(20.0, "第三句歌词"),
     new LyricLine(25.0, "第四句歌词")
    }
   };
   Func<int, NativeLyricsSnapshot> recheckSnap = idx => new NativeLyricsSnapshot {
    Availability = NativeLyricsAvailability.Available,
    ActiveIndex = idx,
    Entries = new List<NativeLyricEntry> {
     new NativeLyricEntry { Text = "第一句歌词" },
     new NativeLyricEntry { Text = "第二句歌词" },
     new NativeLyricEntry { Text = "第三句歌词" },
     new NativeLyricEntry { Text = "第四句歌词" }
    }
   };

   // 2 consistent transitions do NOT trigger suggestion when hasRememberedAutoOffset=true
   cal.Reset("TrackRecheck", "qq");
   Check(cal.Observe("TrackRecheck", "qq", recheckDoc, recheckSnap(0), 9.0, false, false, true, 1.0) == null,
    "AutoCalibrator recheck: initial index returns null");
   Check(cal.Observe("TrackRecheck", "qq", recheckDoc, recheckSnap(1), 13.5, false, false, true, 1.0) == null,
    "AutoCalibrator recheck: 1st transition returns null");
   Check(cal.Observe("TrackRecheck", "qq", recheckDoc, recheckSnap(2), 18.5, false, false, true, 1.0) == null,
    "AutoCalibrator recheck: 2 consistent transitions do not trigger suggestion");
   // 3rd consistent transition with spread <= 0.30s and divergence >= 0.25s triggers updated suggestion
   var recheckHit = cal.Observe("TrackRecheck", "qq", recheckDoc, recheckSnap(3), 23.48, false, false, true, 1.0);
   Check(recheckHit != null && recheckHit.SampleCount == 3 && Math.Abs(recheckHit.SuggestedAbsoluteOffset - 1.5) < 0.01,
    "AutoCalibrator recheck: 3 consistent transitions with >= 0.25s divergence emit updated suggestion");

   // 3 consistent transitions with divergence < 0.25s silently return null
   cal.Reset("TrackRecheckSmall", "qq");
   cal.Observe("TrackRecheckSmall", "qq", recheckDoc, recheckSnap(0), 9.0, false, false, true, 1.5);
   cal.Observe("TrackRecheckSmall", "qq", recheckDoc, recheckSnap(1), 13.4, false, false, true, 1.5);
   cal.Observe("TrackRecheckSmall", "qq", recheckDoc, recheckSnap(2), 18.4, false, false, true, 1.5);
   var recheckSmall = cal.Observe("TrackRecheckSmall", "qq", recheckDoc, recheckSnap(3), 23.4, false, false, true, 1.5);
   Check(recheckSmall == null,
    "AutoCalibrator recheck: 3 consistent transitions with < 0.25s divergence silently return null");
  }

  static void TestNativeLyricsLowIntensityPolling() {
   using (var svc = new AppleMusicNativeLyricsService()) {
    Check(!svc.IsLowIntensityPolling, "AppleMusicNativeLyricsService: defaults to IsLowIntensityPolling=false");
    svc.SetLowIntensityPolling(true);
    Check(svc.IsLowIntensityPolling, "AppleMusicNativeLyricsService: SetLowIntensityPolling(true) enables low-intensity mode");
    svc.SetLowIntensityPolling(false);
    Check(!svc.IsLowIntensityPolling, "AppleMusicNativeLyricsService: SetLowIntensityPolling(false) restores normal mode");
   }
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
