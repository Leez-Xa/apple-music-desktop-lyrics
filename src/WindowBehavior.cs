using System;
using System.Linq;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
namespace AMLyrics {
 public sealed partial class LyricsWindow {
  async Task ImportAsync() {
   if (importing || closing) return;
   var sample = media.Read();
   if (sample.Track == null || !PlaybackMath.IsFresh(sample, DateTime.UtcNow)) return;
   string key = sample.Track.Key;
   var dialog = new OpenFileDialog { Title = "为当前歌曲选择歌词（UTF-8 LRC / YRC / QRC / KRC / TTML / TXT）", Filter = "歌词文件 (*.lrc;*.yrc;*.qrc;*.krc;*.ttml;*.txt)|*.lrc;*.yrc;*.qrc;*.krc;*.ttml;*.txt|所有文件 (*.*)|*.*", CheckFileExists = true, Multiselect = false };
   importing = true;
   try {
    bool? dialogResult;
    if (settingsPanelInstance != null) settingsPanelInstance.SuppressDeactivateDismiss = true;
    try {
     dialogResult = dialog.ShowDialog(this);
    } finally {
     if (settingsPanelInstance != null) settingsPanelInstance.SuppressDeactivateDismiss = false;
    }
    if (dialogResult != true) return;
    var document = await LocalLyricsProvider.ReadFileAsync(dialog.FileName, CancellationToken.None);
    if (closing) return;
    var latest = media.Read();
    if (latest.Track == null || latest.Track.Key != key || !PlaybackMath.IsFresh(latest, DateTime.UtcNow)) {
     noticeKey = latest.Track == null ? "" : latest.Track.Key; notice = "歌曲已变化，请为当前歌曲重新导入"; return;
    }
    if (document.Lines.Count == 0) throw new InvalidDataException("文件中没有可显示的歌词。");
    local.Assign(key, document); notice = "";
    await lyrics.SelectAsync(latest.Track);
   } catch (Exception ex) {
    if (closing) return;
    noticeKey = key;
    notice = ex is System.Text.DecoderFallbackException ? "读取失败：请将歌词另存为 UTF-8 后重试" : "读取失败：" + ex.Message;
   } finally { importing = false; if (!closing) Refresh(); }
  }
  void ChangeTiming(double delta, bool reset) {
   var sample = media.Read();
   if (sample.Track == null || !PlaybackMath.IsFresh(sample, DateTime.UtcNow)) return;
   string pid = currentProviderId ?? "";
   if (reset) timing.Reset(sample.Track.Key, pid); else timing.Adjust(sample.Track.Key, pid, delta);
   autoCalibrator.Reset(sample.Track.Key, pid);
   sweepSmoother.Reset();
   SavePreferences();
   Refresh();
  }
  static string FormatOffsetSeconds(double value) {
   double abs = Math.Abs(value);
   double rounded1 = Math.Round(abs, 1);
   if (Math.Abs(abs - rounded1) < 0.005) return rounded1.ToString("0.0");
   return abs.ToString("0.00");
  }
  void RetryLyrics() {
   var sample = media.Read();
   if (sample.Track == null || !PlaybackMath.IsFresh(sample, DateTime.UtcNow)) return;
   notice = ""; versionNotice = ""; attempts = 1; retryAt = DateTime.UtcNow.AddSeconds(30);
   if (online != null) online.Invalidate(sample.Track, true);
   pendingSelection = lyrics.SelectAsync(sample.Track); Refresh();
  }
  async Task SwitchLyricsVersionAsync() {
   if (online == null || switchingVersion || closing) return;
   var sample = media.Read();
   if (sample.Track == null || !PlaybackMath.IsFresh(sample, DateTime.UtcNow)) return;
   var state = lyrics.Read();
   bool hasLocalOverride = state.Document != null && !string.IsNullOrEmpty(state.Document.Source) && state.Document.Source.StartsWith("本地", StringComparison.Ordinal);
   if (hasLocalOverride || state.Loading) return;
   var track = sample.Track;
   string key = track.Key;
   switchingVersion = true;
   versionNotice = "";
   Refresh();
   try {
    var switched = await online.SwitchCandidateAsync(track, CancellationToken.None);
    if (closing) return;
    var latest = media.Read();
    if (latest.Track == null || latest.Track.Key != key || !PlaybackMath.IsFresh(latest, DateTime.UtcNow)) return;
    var candidateState = online.ReadCandidateState(track);
    if (candidateState.TotalCount <= 1) {
     versionNoticeKey = key;
     versionNotice = "当前歌曲暂无其他可用词源版本";
    } else if (switched != null) {
     if (nativeLyricsInstance != null) nativeLyricsInstance.InvalidateEnrichedCache(key);
     lyrics.ReplaceDocument(key, switched);
     SavePreferences();
    }
   } catch (Exception ex) {
    if (!closing) {
     versionNoticeKey = key;
     versionNotice = "切换歌词版本失败：" + ex.Message;
    }
   } finally {
    switchingVersion = false;
    if (!closing) Refresh();
   }
  }
  internal TimeSpan TimerInterval { get { return timer.Interval; } }
  internal bool IsHighRefreshRenderActive { get { return renderingSubscribed; } }
  internal void SetHighRefreshRendering(bool active) {
   if (renderingSubscribed == active) return;
   renderingSubscribed = active;
   if (active) {
    lastRenderTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
    CompositionTarget.Rendering += OnCompositionRendering;
   } else {
    CompositionTarget.Rendering -= OnCompositionRendering;
   }
  }
  void OnCompositionRendering(object sender, EventArgs e) {
   if (closing || !IsVisible || !lastTrackIsPlaying || !current.NeedsHighRefreshRender) {
    SetHighRefreshRendering(false);
    return;
   }
   if (dragging) return;
   long nowTicks = System.Diagnostics.Stopwatch.GetTimestamp();
   double elapsedSeconds = (nowTicks - lastRenderTimestamp) / (double)System.Diagnostics.Stopwatch.Frequency;
   double minIntervalSeconds = displaySettings.AnimationFps <= 60 ? (1.0 / 62.0) : (1.0 / 125.0);
   if (elapsedSeconds < minIntervalSeconds) return;
   lastRenderTimestamp = nowTicks;

   if (media is TestMediaSource) return;
   double rawClock = playbackClock.ReadCurrentPosition();
   double targetPos = LyricTiming.PositionFromClock(rawClock, currentActiveOffset);
   double position = sweepSmoother.Advance(targetPos, currentPlaybackRate, true, playbackClock.WasRecentlySeeked(1.5));
   if (currentActiveDoc != null && currentActiveDoc.IsSynchronized && currentActiveDoc.Lines != null && currentActiveDoc.Lines.Count > 0) {
    int nextIndex = PlaybackMath.FindLine(currentActiveDoc.Lines, position);
    if (nextIndex != displayedLineIndex) {
     Refresh();
     return;
    }
   }
   current.SetPlaybackTime(position);
  }
  internal void UpdateTimerInterval(bool isPlaying, bool hasWordTiming) {
   lastTrackIsPlaying = isPlaying;
   bool shouldHighRefresh = IsVisible && !closing && isPlaying && hasWordTiming;
   SetHighRefreshRendering(shouldHighRefresh);
   TimeSpan desired = (IsVisible && isPlaying)
    ? TimeSpan.FromMilliseconds(50)
    : TimeSpan.FromMilliseconds(300);
   if (timer.Interval != desired) {
    timer.Interval = desired;
   }
  }
  void Empty(string heading, string detail, string state) {
   displayedLineIndex = -1;
   currentActiveDoc = null;
   cachedDocExtraTrackKey = "";
   cachedDocExtraDoc = null;
   cachedDocExtraLineCount = -1;
   cachedDocHasTranslation = false;
   cachedDocHasRomanization = false;
   current.ClearLineTimeWindow();
   ResetLineSwitchAnimation();
   current.BackgroundVocals = "";
   currentHasDuetAgents = false;
   current.HorizontalAnchor = LyricsHorizontalAnchor.Center;
   next.HorizontalAnchor = LyricsHorizontalAnchor.Center;
   third.HorizontalAnchor = LyricsHorizontalAnchor.Center;
   current.SetLyricLine(heading, null); next.SetLyricLine(detail, null); third.SetLyricLine("", null);
   bool showDetail = !string.IsNullOrEmpty(detail) && displaySettings.LineCountMode != LyricsLineCountMode.Single;
   ApplyTrackLayoutMode(showDetail, false); UpdateTimerInterval(false, false);
   currentStatusText = state; currentSourceText = "自动歌词 · 多源优选"; currentLanguageStatus = string.Empty;
   ApplyAdaptiveWidthStep(0);
  }
  void UpdateLanguageStatus(bool hasTrans, bool hasRom, NativeLyricsSnapshot snap) {
   if (hasTrans && hasRom) {
    currentLanguageStatus = "当前歌曲已加载：原文 + 音译 + 翻译" + (displaySettings.ShowTranslation && displaySettings.ShowRomanization ? "（紧凑三轨）" : "");
   } else if (hasTrans) {
    currentLanguageStatus = "当前歌曲已加载：原文 + 翻译（未检测到音译）";
   } else if (hasRom) {
    currentLanguageStatus = "当前歌曲已加载：原文 + 音译（未检测到翻译）";
   } else if (snap != null && snap.Availability == NativeLyricsAvailability.CloakedOtherDesktop) {
    currentLanguageStatus = "Apple Music 位于其他虚拟桌面，系统暂隐藏其界面树；切回同一桌面后将自动融合并缓存原生翻译/音译";
   } else if (snap != null && snap.Availability == NativeLyricsAvailability.PanelClosed) {
    currentLanguageStatus = "请在 Apple Music 中展开右侧“歌词”面板，以自动读取原生翻译/音译";
   } else {
    currentLanguageStatus = "当前歌曲暂无可用的翻译或音译（可在 Apple Music 展开歌词或导入多语 LRC）";
   }
  }
  void UpdateSettingsPanel(bool fresh, TrackSnapshot track, bool forceSync = false) {
   if (!forceSync && !IsSettingsPanelOpen) return;
   var panel = EnsureSettingsPanel();
   var state = lyrics.Read();
   string detail = string.IsNullOrWhiteSpace(currentDetailNotice) ? currentStatusText : currentDetailNotice;
   if (!string.IsNullOrWhiteSpace(hotkeyNotice)) detail = hotkeyNotice + (string.IsNullOrWhiteSpace(detail) ? string.Empty : "；" + detail);
   if (!string.IsNullOrWhiteSpace(configurationNotice)) detail = configurationNotice + (string.IsNullOrWhiteSpace(detail) ? string.Empty : "；" + detail);
   string timingSummary = currentTimingLabel == "默认" ? "默认（0.0 秒）" : currentTimingLabel;
   bool canSwitchVersion = false;
   string switchVersionLabel = "换一版歌词";
   bool hasLocalOverride = state.Document != null && !string.IsNullOrEmpty(state.Document.Source) && state.Document.Source.StartsWith("本地", StringComparison.Ordinal);
   if (online != null && fresh && track != null && !state.Loading && !switchingVersion && !hasLocalOverride) {
    var candidateState = online.ReadCandidateState(track);
    if (candidateState.HasSearchedAll && candidateState.TotalCount <= 1) {
     switchVersionLabel = "暂无其他版本";
     canSwitchVersion = false;
    } else if (candidateState.TotalCount > 1) {
     switchVersionLabel = string.Format("换一版歌词（{0}/{1}）", candidateState.CurrentIndex + 1, candidateState.TotalCount);
     canSwitchVersion = true;
    } else if (state.Document != null) {
     canSwitchVersion = true;
    }
   } else if (switchingVersion) {
    switchVersionLabel = "切换中...";
   }
   panel.SetDuetTrackActive(currentHasDuetAgents);
   panel.Apply(displaySettings, currentSourceText, detail, timingSummary,
    fresh && track != null && !state.Loading,
    !importing && fresh && track != null,
    fresh && track != null && state.Document != null && state.Document.IsSynchronized,
    currentLanguageStatus,
    canSwitchVersion,
    switchVersionLabel);
  }
  internal void Refresh() {
   if (closing) return;
   currentDetailNotice = string.Empty;
   currentLanguageStatus = string.Empty;
   var sample = media.Read();
   bool fresh = PlaybackMath.IsFresh(sample, DateTime.UtcNow);
   currentTimingLabel = "默认";
   if (!fresh || sample.Status != "Connected" || sample.Track == null) {
    if (selectedKey.Length > 0) { selectedKey = ""; lyrics.Clear(); playbackClock.Reset(); autoCalibrator.Reset("", ""); currentProviderId = ""; if (nativeLyricsInstance != null) nativeLyricsInstance.OnTrackChanged(""); }
    sweepSmoother.Reset();
    ResetLineSwitchAnimation();
    lastAnimatedTrackKey = "";
    lastAnimatedLineText = "";
    if (nativeLyricsInstance != null) { nativeLyricsInstance.SetLowIntensityPolling(false); nativeLyricsInstance.SetPollingPaused(false); }
    SetNativeCacheWatching(false);
    overlayChrome.SetPlaybackControlState(false, false, false, false, false);
    if (!(smokeMode && media is TestMediaSource)) UpdateAutoFadeState(DateTime.UtcNow, false, false);
    currentTrackHeading = "Apple Music 桌面歌词";
    if (!fresh) Empty("媒体连接中断", "正在重新连接；确认 Apple Music 仍在运行", "等待连接");
    else if (sample.Status == "Error") { Empty("媒体读取失败", "稍后自动重试；详情见提示", "获取失败"); currentDetailNotice = sample.Message ?? string.Empty; }
    else Empty("等待 Apple Music", "播放歌曲后，将自动获取并同步显示歌词", "等待播放");
    UpdateSettingsPanel(fresh, sample.Track);
    return;
   }
   var track = sample.Track;
   currentPlaybackRate = track.PlaybackRate > 0 ? track.PlaybackRate : 1.0;
   bool showSmtcControls = !(media is TestMediaSource) || sample.CanPrevious || sample.CanPlayPause || sample.CanNext;
   overlayChrome.SetPlaybackControlState(showSmtcControls, track.IsPlaying, sample.CanPrevious, sample.CanPlayPause, sample.CanNext);
   SetNativeCacheWatching(IsVisible && track.IsPlaying);
   if (!(smokeMode && media is TestMediaSource)) {
    bool pointerInside = IsPointerInsideActiveOverlay();
    UpdateAutoFadeState(DateTime.UtcNow, !track.IsPlaying, pointerInside);
   }
   currentTrackHeading = track.Title + (string.IsNullOrWhiteSpace(track.Artist) ? "" : "  /  " + track.Artist);
   if (selectedKey != track.Key || (selectedDuration <= 0 && track.DurationSeconds > 0)) {
    selectedKey = track.Key; selectedDuration = track.DurationSeconds; notice = ""; versionNotice = "";
    attempts = 1; retryAt = DateTime.UtcNow.AddSeconds(30);
    sweepSmoother.Reset();
    ResetLineSwitchAnimation();
    lastAnimatedTrackKey = "";
    lastAnimatedLineText = "";
    if (nativeLyricsInstance != null) nativeLyricsInstance.OnTrackChanged(track.Key);
    pendingSelection = lyrics.SelectAsync(track);
   }
   var state = lyrics.Read();
   bool hasFreshNativeLive = false;
   if (nativeLyricsInstance != null && state.Document == null && state.Error.Length == 0) {
    var probeNative = nativeLyricsInstance.ReadSnapshot();
    hasFreshNativeLive = probeNative != null &&
     probeNative.Availability == NativeLyricsAvailability.Available &&
     probeNative.Entries.Count > 0 &&
     nativeLyricsInstance.IsFreshForCurrentTrack(probeNative);
   }
   if (online != null && !state.Loading && state.Document == null && !hasFreshNativeLive && DateTime.UtcNow >= retryAt && attempts < 3) {
    attempts++; retryAt = DateTime.UtcNow.AddSeconds(60);
    online.Invalidate(track);
    pendingSelection = lyrics.SelectAsync(track); state = lyrics.Read();
   }
   string trackDisplay = LyricsTrackResolver.FormatTrackDisplay(track.Title, track.Artist);
   if (state.Loading) {
    if (nativeLyricsInstance != null) { nativeLyricsInstance.SetNeedLiveFallback(false); nativeLyricsInstance.SetPollingPaused(false); }
    string loadingHeading = string.IsNullOrWhiteSpace(trackDisplay) ? "正在自动获取歌词" : trackDisplay;
    Empty(loadingHeading, "", "自动匹配中");
    UpdateSettingsPanel(fresh, track);
    return;
   }
   if (state.Error.Length > 0) { if (nativeLyricsInstance != null) nativeLyricsInstance.SetPollingPaused(false); Empty("暂时无法获取歌词", state.Error + " 可点击重试。", "稍后自动重试"); currentDetailNotice = state.Error; UpdateSettingsPanel(fresh, track); return; }
   if (notice.Length > 0 && noticeKey == track.Key) { if (nativeLyricsInstance != null) nativeLyricsInstance.SetPollingPaused(false); Empty("歌词导入未完成", notice, "请重试导入"); UpdateSettingsPanel(fresh, track); return; }
   var doc = state.Document;
   bool hasLocalOverride = doc != null && !string.IsNullOrEmpty(doc.Source) && doc.Source.StartsWith("本地", StringComparison.Ordinal);
   LyricDocument enriched = null;
   if (doc != null && doc.IsSynchronized && nativeLyricsInstance != null && !hasLocalOverride) {
    enriched = nativeLyricsInstance.TryEnrich(track.Key, doc) ?? nativeLyricsInstance.TryGetCachedEnriched(track.Key);
    if (enriched != null) doc = enriched;
   }
   bool docHasRequestedExtra = false;
   if (doc != null && doc.Lines != null && doc.Lines.Count > 0) {
    if (!string.Equals(cachedDocExtraTrackKey, track.Key, StringComparison.Ordinal) ||
        !ReferenceEquals(cachedDocExtraDoc, doc) ||
        cachedDocExtraLineCount != doc.Lines.Count) {
     var probeTracks = LyricsTrackResolver.Resolve(doc, 0, displaySettings.ShowTranslation, displaySettings.ShowRomanization);
     cachedDocExtraTrackKey = track.Key;
     cachedDocExtraDoc = doc;
     cachedDocExtraLineCount = doc.Lines.Count;
     cachedDocHasTranslation = probeTracks.HasTranslation;
     cachedDocHasRomanization = probeTracks.HasRomanization;
    }
    docHasRequestedExtra =
     (displaySettings.ShowTranslation && cachedDocHasTranslation) ||
     (displaySettings.ShowRomanization && cachedDocHasRomanization);
   }
   bool wantsNativeFallback = !hasLocalOverride && (doc == null || !doc.IsSynchronized ||
    (enriched == null && (displaySettings.ShowTranslation || displaySettings.ShowRomanization) && !docHasRequestedExtra));
   if (wantsNativeFallback) {
    var native = EnsureNativeLyricsService();
    if (native != null) {
     native.SetActive(true);
     native.SetNeedLiveFallback(true);
     native.SetPollingPaused(false);
     var nativeSnap = native.ReadSnapshot();
     bool snapSupportsRequested = nativeSnap != null &&
      nativeSnap.Availability == NativeLyricsAvailability.Available &&
      nativeSnap.Entries.Count > 0 &&
      native.IsFreshForCurrentTrack(nativeSnap) &&
      (doc == null || !doc.IsSynchronized ||
       (displaySettings.ShowTranslation && nativeSnap.HasTranslation) ||
       (displaySettings.ShowRomanization && (nativeSnap.HasRomanization ||
        nativeSnap.Entries.Any(e => e != null && !e.IsInstrumental && KoreanRomanizer.ContainsHangul(e.Text)))));
     if (snapSupportsRequested) {
      var liveLines = NativeLyricsAligner.ToLiveLines(nativeSnap);
      var resolvedLive = LyricsTrackResolver.ResolveLines(liveLines, nativeSnap.ActiveIndex, displaySettings.ShowTranslation, displaySettings.ShowRomanization, displaySettings.LineCountMode, displaySettings.BackgroundVocalsEnabled, false);
      ApplyTrackLayoutMode(resolvedLive.ShowSecondary, resolvedLive.ShowTertiary);
      displayedLineIndex = nativeSnap.ActiveIndex;
      current.ClearLineTimeWindow();
      current.BackgroundVocals = resolvedLive.BackgroundVocals;
      currentHasDuetAgents = false;
      current.HorizontalAnchor = LyricsHorizontalAnchor.Center;
      next.HorizontalAnchor = LyricsHorizontalAnchor.Center;
      third.HorizontalAnchor = LyricsHorizontalAnchor.Center;
      current.SetLyricLine(resolvedLive.Primary, null);
      next.SetLyricLine(resolvedLive.Secondary, null);
      third.SetLyricLine(resolvedLive.Tertiary, null);
      UpdateTimerInterval(track.IsPlaying, false);
      currentSourceText = "Apple Music 原生歌词（实时跟随）";
      currentStatusText = track.IsPlaying ? "原生同步中" : "已暂停";
      UpdateLanguageStatus(resolvedLive.HasTranslation, resolvedLive.HasRomanization, nativeSnap);
      UpdateSettingsPanel(fresh, track);
      return;
     }
    }
   } else if (nativeLyricsInstance != null) {
    nativeLyricsInstance.SetNeedLiveFallback(false);
   }
   if (doc == null || doc.Lines.Count == 0) {
    if (nativeLyricsInstance != null) nativeLyricsInstance.SetPollingPaused(false);
    string noLyricsHeading = string.IsNullOrWhiteSpace(trackDisplay) ? "未找到匹配歌词" : trackDisplay;
    Empty(noLyricsHeading, "暂无匹配歌词", "已连接 Apple Music");
    if (nativeLyricsInstance != null) UpdateLanguageStatus(false, false, nativeLyricsInstance.ReadSnapshot());
    UpdateSettingsPanel(fresh, track);
    return;
   }
   currentSourceText = doc.Source;
   if (!doc.IsSynchronized) {
    if (nativeLyricsInstance != null) nativeLyricsInstance.SetPollingPaused(false);
    sweepSmoother.Reset();
    current.ClearLineTimeWindow();
    displayedLineIndex = -1;
    ApplyTrackLayoutMode(false);
    string firstOrig, firstRom, firstTrans;
    LyricsTrackResolver.ExtractParts(doc.Lines[0], out firstOrig, out firstRom, out firstTrans);
    current.SetLyricLine(firstOrig, null);
    if (doc.Lines.Count > 1) {
     string secondOrig, secondRom, secondTrans;
     LyricsTrackResolver.ExtractParts(doc.Lines[1], out secondOrig, out secondRom, out secondTrans);
     next.SetLyricLine(secondOrig, null);
    } else {
     next.SetLyricLine("此文件没有时间戳", null);
    }
    third.SetLyricLine("", null);
    UpdateTimerInterval(false, false);
    currentStatusText = "仅有非同步歌词";
    UpdateLanguageStatus(false, false, nativeLyricsInstance == null ? null : nativeLyricsInstance.ReadSnapshot());
    UpdateSettingsPanel(fresh, track);
    return;
   }
   if (!sample.TimelineReliable) {
    if (nativeLyricsInstance != null) nativeLyricsInstance.SetPollingPaused(false);
    sweepSmoother.Reset();
    current.ClearLineTimeWindow();
    ApplyTrackLayoutMode(false); third.SetLyricLine("", null);
    current.SetLyricLine("时间轴不可用", null); next.SetLyricLine("已加载同步歌词，等待可靠播放位置", null);
    UpdateTimerInterval(false, false);
    currentStatusText = "同步已暂停";
    UpdateSettingsPanel(fresh, track);
    return;
   }
   string providerId = string.IsNullOrWhiteSpace(doc.ProviderId) ? "" : doc.ProviderId.Trim().ToLowerInvariant();
   currentProviderId = providerId;
   bool missingRequestedExtra = (displaySettings.ShowTranslation || displaySettings.ShowRomanization) && !docHasRequestedExtra;
   bool isAppleCacheOrLocal = providerId == "apple_cache" || providerId == "local" || hasLocalOverride;
   bool needsNativeFusion = !isAppleCacheOrLocal && enriched == null &&
    ((displaySettings.ShowTranslation && !cachedDocHasTranslation) ||
     (displaySettings.ShowRomanization && !cachedDocHasRomanization));
   bool needsAutoCalibration = !isAppleCacheOrLocal &&
    !string.Equals(providerId, "amll", StringComparison.Ordinal) &&
    track.IsPlaying &&
    !timing.HasExplicitOffset(track.Key, providerId);
   if (wantsNativeFallback || needsNativeFusion || needsAutoCalibration) {
    var native = EnsureNativeLyricsService();
    if (native != null) {
     native.SetActive(true);
     native.SetPollingPaused(false);
    }
   }
   DateTime utcNow = DateTime.UtcNow;
   double rawClockPosition = (media is TestMediaSource)
    ? PlaybackMath.Position(sample, utcNow)
    : playbackClock.UpdateAndRead(sample, utcNow);
   var activeNative = nativeLyricsInstance;
   NativeLyricsSnapshot currentNativeSnap = activeNative == null ? null : activeNative.ReadSnapshot();
   if (activeNative != null && !hasLocalOverride && track.IsPlaying && currentNativeSnap != null && activeNative.IsFreshForCurrentTrack(currentNativeSnap)) {
    double snapAge = Math.Max(0.0, Math.Min(1.5, (utcNow - currentNativeSnap.CapturedAtUtc).TotalSeconds));
    double rawClockAtSnap = Math.Max(0.0, rawClockPosition - snapAge);
    double rememberedAuto;
    bool hasRememberedAuto = timing.TryReadAutoOffset(track.Key, providerId, out rememberedAuto);
    var suggestion = autoCalibrator.Observe(
     track.Key,
     providerId,
     doc,
     currentNativeSnap,
     rawClockAtSnap,
     playbackClock.WasRecentlySeeked(1.5),
     timing.HasExplicitOffset(track.Key, providerId),
     hasRememberedAuto,
     rememberedAuto);
    if (suggestion != null) {
     timing.SetAutoOffset(track.Key, providerId, suggestion.SuggestedAbsoluteOffset);
     SavePreferences();
    }
   }
   if (activeNative != null) {
    bool pauseNativePolling = !wantsNativeFallback && isAppleCacheOrLocal && !missingRequestedExtra;
    bool lowIntensityNative = !wantsNativeFallback &&
     (timing.HasExplicitOffset(track.Key, providerId) || timing.HasAutoOffset(track.Key, providerId) || isAppleCacheOrLocal || providerId == "amll") &&
     !missingRequestedExtra;
    activeNative.SetLowIntensityPolling(lowIntensityNative);
    activeNative.SetPollingPaused(pauseNativePolling);
   }
   double offset = timing.Read(track.Key, providerId);
   currentActiveOffset = offset;
   currentActiveDoc = doc;
   double targetPos = LyricTiming.PositionFromClock(rawClockPosition, offset);
   bool snapNow = (media is TestMediaSource) || !track.IsPlaying || playbackClock.WasRecentlySeeked(1.5);
   double position = sweepSmoother.Advance(targetPos, currentPlaybackRate, track.IsPlaying, snapNow);
   int prevDisplayedLineIndex = displayedLineIndex;
   string prevTrackForAnim = lastAnimatedTrackKey;
   string prevTextForAnim = lastAnimatedLineText;
   int index = PlaybackMath.FindLine(doc.Lines, position);
   displayedLineIndex = index;
   var resolved = LyricsTrackResolver.Resolve(doc, index, displaySettings.ShowTranslation, displaySettings.ShowRomanization, displaySettings.LineCountMode, displaySettings.BackgroundVocalsEnabled, trackDisplay);
   ApplyTrackLayoutMode(resolved.ShowSecondary, resolved.ShowTertiary);
   LyricLine activeLine = (index >= 0 && index < doc.Lines.Count) ? doc.Lines[index] : null;
   bool lineHasWords = activeLine != null && activeLine.HasWordTiming;
   currentHasDuetAgents = resolved.HasDuetAgents;
   LyricsHorizontalAnchor anchor = LyricsLayoutMetrics.ResolveHorizontalAnchor(displaySettings.DuetAlignmentEnabled, resolved.HasDuetAgents, resolved.IsSecondaryAgent);
   current.HorizontalAnchor = anchor;
   next.HorizontalAnchor = anchor;
   third.HorizontalAnchor = anchor;
   current.BackgroundVocals = resolved.BackgroundVocals;
   current.SetLyricLine(resolved.Primary, lineHasWords ? activeLine.Words : null);
   if (activeLine != null && !lineHasWords) {
    double lineStart = activeLine.TimestampSeconds;
    double nextLineStart = (index + 1 < doc.Lines.Count && doc.Lines[index + 1] != null)
     ? doc.Lines[index + 1].TimestampSeconds
     : double.NaN;
    double lineEnd;
    if (!double.IsNaN(activeLine.EndSeconds) && !double.IsInfinity(activeLine.EndSeconds) && activeLine.EndSeconds > lineStart) {
     lineEnd = (!double.IsNaN(nextLineStart) && !double.IsInfinity(nextLineStart) && nextLineStart > lineStart)
      ? Math.Min(activeLine.EndSeconds, nextLineStart)
      : activeLine.EndSeconds;
    } else if (!double.IsNaN(nextLineStart) && !double.IsInfinity(nextLineStart) && nextLineStart > lineStart) {
     lineEnd = nextLineStart;
    } else {
     lineEnd = track.DurationSeconds > lineStart
      ? track.DurationSeconds
      : (lineStart + KaraokeSweepMath.MaxTimedMarqueeDurationSeconds);
    }
    current.SetLineTimeWindow(lineStart, lineEnd);
    current.SetPlaybackTime(position);
   } else {
    current.ClearLineTimeWindow();
    if (lineHasWords) {
     current.SetPlaybackTime(position);
    }
   }
   next.SetLyricLine(resolved.Secondary, null);
   third.SetLyricLine(resolved.Tertiary, null);
   string currentPrimaryText = resolved.Primary ?? "";
   if (!track.IsPlaying) {
    ResetLineSwitchAnimation();
   } else if (string.Equals(prevTrackForAnim, track.Key, StringComparison.Ordinal) &&
    index >= 0 && index != prevDisplayedLineIndex &&
    !string.Equals(prevTextForAnim, currentPrimaryText, StringComparison.Ordinal)) {
    TriggerLineSwitchAnimation();
   }
   lastAnimatedTrackKey = track.Key;
   lastAnimatedLineText = currentPrimaryText;
   if (!(smokeMode && media is TestMediaSource)) {
    ApplyAdaptiveWidthStep(0);
   }
   UpdateTimerInterval(track.IsPlaying, current.NeedsHighRefreshRender);
   currentStatusText = track.IsPlaying ? "同步中" : "已暂停";
   double adjustment = Math.Round(offset - LyricTiming.GetDefaultLeadSeconds(providerId), 2);
   if (Math.Abs(adjustment) > 0.001) {
    string label = (adjustment > 0 ? "提前 " : "延后 ") + FormatOffsetSeconds(adjustment) + " 秒";
    currentTimingLabel = label;
   }
   if (!string.IsNullOrWhiteSpace(versionNotice) && versionNoticeKey == track.Key) {
    currentDetailNotice = versionNotice;
   }
   UpdateLanguageStatus(resolved.HasTranslation, resolved.HasRomanization, currentNativeSnap);
   UpdateSettingsPanel(fresh, track);
  }
  internal void SavePreview(string path, FrameworkElement surface = null) {
   surface = surface ?? this;
   surface.UpdateLayout();
   var image = new RenderTargetBitmap((int)Math.Ceiling(surface.ActualWidth), (int)Math.Ceiling(surface.ActualHeight), 96, 96, PixelFormats.Pbgra32);
   image.Render(surface); var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
   using (var stream = File.Create(path)) encoder.Save(stream);
  }
  static bool FitsTrackVertically(LyricsTrackPresenter track) {
   var drawing = VisualTreeHelper.GetDrawing(track);
   if (drawing == null) return false;
   Rect bounds = drawing.Bounds;
   return !bounds.IsEmpty && bounds.Top > 0 && bounds.Bottom < track.ActualHeight;
  }
  void CheckLyricLayout(string folder, string scenario, Action<bool,string> check) {
   overlayChrome.SetHovered(false);
   UpdateLayout();
   Point currentPosition = current.TranslatePoint(new Point(), contentRoot);
   Point nextPosition = next.TranslatePoint(new Point(), contentRoot);
   double windowHeight = ActualHeight;
   check(FitsTrackVertically(current) && FitsTrackVertically(next) && nextPosition.Y + next.ActualHeight <= windowHeight,
    "Window: both lyric drawings, including outline and shadow, fit the " + scenario + " tracks");
   check(nextPosition.Y - currentPosition.Y - current.ActualHeight >= LyricsLayoutMetrics.TrackGap - 1,
    "Window: track gap is reserved at " + scenario);
   SavePreview(Path.Combine(folder, "lyrics-" + scenario + "-idle.png"));
   overlayChrome.SetHovered(true);
   Dispatcher.Invoke(new Action(() => { }), System.Windows.Threading.DispatcherPriority.ContextIdle);
   UpdateLayout();
   var toolbar = overlayChrome.HoverToolbarSurface;
   double toolbarTop = toolbar.PointToScreen(new Point()).Y;
   double windowBottom = contentRoot.PointToScreen(new Point(0, contentRoot.ActualHeight)).Y;
   check(Math.Abs(toolbarTop - windowBottom) <= 4, "Window: the floating Bevel capsule toolbar appears below a non-docked overlay at " + scenario);
   check(ActualHeight == windowHeight && current.TranslatePoint(new Point(), contentRoot) == currentPosition && next.TranslatePoint(new Point(), contentRoot) == nextPosition,
    "Window: the independent toolbar leaves lyric positions unchanged at " + scenario);
   SavePreview(Path.Combine(folder, "lyrics-" + scenario + "-hover.png"));
   SavePreview(Path.Combine(folder, "lyrics-" + scenario + "-toolbar.png"), toolbar);
  }
  void CheckDockedLyrics(string folder, string scenario, Action<bool,string> check) {
   overlayChrome.SetHovered(false);
   Rect workArea = SystemParameters.WorkArea;
   Top = workArea.Top - 30;
   KeepWindowVisible();
   UpdateLayout();
   var ink = VisualTreeHelper.GetDrawing(current).Bounds;
   double firstInk = current.TranslatePoint(new Point(0, ink.Top), contentRoot).Y;
   double firstInkPixels = firstInk * VisualTreeHelper.GetDpi(current).DpiScaleY;
   check(Math.Abs(Top - workArea.Top) < 0.1 && firstInkPixels > 0 && firstInkPixels <= 2 && FitsTrackVertically(current) && FitsTrackVertically(next),
    "Window: first lyric ink is " + firstInkPixels.ToString("0.0") + " px from the work-area top without clipping at " + scenario);
   SavePreview(Path.Combine(folder, "lyrics-" + scenario + "-top-docked.png"));
   overlayChrome.SetHovered(true);
   Dispatcher.Invoke(new Action(() => { }), System.Windows.Threading.DispatcherPriority.ContextIdle);
   var toolbar = overlayChrome.HoverToolbarSurface;
   double windowBottom = contentRoot.PointToScreen(new Point(0, contentRoot.ActualHeight)).Y;
   double toolbarTop = toolbar.PointToScreen(new Point()).Y;
   check(Math.Abs(toolbarTop - windowBottom) <= 2 && Math.Abs(Top - workArea.Top) < 0.1,
    "Window: docked toolbar flips below without moving the lyrics at " + scenario);
   overlayChrome.SetHovered(false);
   Top = workArea.Top + 80;
   KeepWindowVisible();
   UpdateLayout();
  }
  void CheckColorPickers(Action<bool,string> check, string folder) {
   displaySettings.ForegroundHex = "#A0F0F1F2";
   displaySettings.StrokeHex = "#123456";
   ApplyDisplaySettings();
   Refresh();
   OpenSettings();
   Dispatcher.Invoke(new Action(() => { }), System.Windows.Threading.DispatcherPriority.ContextIdle);
   var foregroundPicker = ((Grid)settingsPanel.ForegroundColorBox.Parent).Children.OfType<Button>().Single();
   var strokePicker = ((Grid)settingsPanel.StrokeColorBox.Parent).Children.OfType<Button>().Single();
   int changes = 0;
   EventHandler onAppearanceChanged = (sender, args) => changes++;
   settingsPanel.AppearanceChanged += onAppearanceChanged;
   try {
    bool seeded = false;
    settingsPanel.ColorDialogPicker = (owner, initial) => {
     seeded = owner != IntPtr.Zero && initial.R == 240 && initial.G == 241 && initial.B == 242;
     return Color.FromRgb(18, 52, 86);
    };
    foregroundPicker.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    check(seeded && changes == 1 && displaySettings.ForegroundHex == "#A0123456" && displaySettings.StrokeHex == "#123456" &&
     ((SolidColorBrush)current.ForegroundBrush).Color == Color.FromArgb(160, 18, 52, 86),
     "Window: foreground picker starts from the saved color and applies only the chosen RGB while retaining alpha");
    settingsPanel.ColorDialogPicker = (owner, initial) => null;
    strokePicker.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    check(changes == 1 && displaySettings.StrokeHex == "#123456" && settingsPanel.IsOpen,
     "Window: cancelling color selection keeps the color and settings panel unchanged");
    settingsPanel.ColorDialogPicker = (owner, initial) => Color.FromRgb(171, 205, 239);
    strokePicker.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    check(changes == 2 && displaySettings.StrokeHex == "#ABCDEF" && displaySettings.ForegroundHex == "#A0123456" &&
     ((SolidColorBrush)current.StrokeBrush).Color == Color.FromRgb(171, 205, 239),
     "Window: stroke picker updates the outline without changing the foreground");
    settingsPanel.ColorDialogPicker = null;
    settingsPanel.CustomColorDialogPicker = (owner, initial, existing) => Tuple.Create<Color?, int[]>(null, new[] { 0x00336699 });
    foregroundPicker.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    check(changes == 3 && displaySettings.CustomColors.Length == 16 && displaySettings.CustomColors[0] == 0x00336699,
     "Window: adding a custom color updates and saves CustomColors even when the dialog is cancelled");
    int[] receivedExisting = null;
    settingsPanel.CustomColorDialogPicker = (owner, initial, existing) => {
     receivedExisting = existing;
     return Tuple.Create<Color?, int[]>(null, existing);
    };
    strokePicker.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    check(receivedExisting != null && receivedExisting.Length == 16 && receivedExisting[0] == 0x00336699 && changes == 3,
     "Window: reopening another color picker receives the saved CustomColors palette");
    displaySettings.CustomColors = new int[0];
    settingsPanel.ApplyAppearance(displaySettings);

    var pickerDialog = new LyricsColorPickerDialog(Color.FromRgb(255, 247, 250), new[] { 0x000000FF }, "选择字体颜色");
    try {
     pickerDialog.ShowActivated = false;
     pickerDialog.SetOwnerAndPosition(handle);
     check(pickerDialog.SelectedCustomSlotIndex == 1 &&
      pickerDialog.CustomSlotFrames[1].BorderBrush == Brushes.Black &&
      pickerDialog.CustomSlotFrames[0].BorderBrush != Brushes.Black,
      "Window: custom color picker defaults selection frame to first empty slot when slot 0 is occupied");

     pickerDialog.SetCurrentColor(Color.FromRgb(0, 0, 255));
     pickerDialog.ClickSaveCustomColor();
     int[] afterBlue = pickerDialog.GetUpdatedCustomColors();
     check(afterBlue.Length == 16 && afterBlue[0] == 0x000000FF && afterBlue[1] == 0x00FF0000 &&
      pickerDialog.SelectedCustomSlotIndex == 2 &&
      pickerDialog.CustomSlotFrames[2].BorderBrush == Brushes.Black,
      "Window: saving blue writes slot 1, keeps slot 0 red, and moves black frame to slot 2");

     pickerDialog.SetCurrentColor(Color.FromRgb(0, 204, 68));
     pickerDialog.ClickCustomSlot(5);
     check(pickerDialog.SelectedCustomSlotIndex == 5 &&
      pickerDialog.SelectedColor == Color.FromRgb(0, 204, 68) &&
      pickerDialog.CustomSlotFrames[5].BorderBrush == Brushes.Black,
      "Window: clicking empty slot 5 moves black frame without clearing current edited color");

     pickerDialog.ClickSaveCustomColor();
     int[] afterGreen = pickerDialog.GetUpdatedCustomColors();
     check(afterGreen.Length == 16 && afterGreen[5] == 0x0044CC00 &&
      pickerDialog.SelectedCustomSlotIndex == 6 &&
      pickerDialog.CustomSlotFrames[6].BorderBrush == Brushes.Black,
      "Window: saving green writes user-selected slot 5 and advances frame to slot 6");

     pickerDialog.ClickCustomSlot(0);
     check(pickerDialog.SelectedCustomSlotIndex == 0 &&
      pickerDialog.SelectedColor == Color.FromRgb(255, 0, 0) &&
      pickerDialog.ClearCustomColorButton.IsEnabled &&
      pickerDialog.CustomSlotFrames[0].BorderBrush == Brushes.Black &&
      pickerDialog.CustomSlotStatusText.Text.Contains("第 1 格"),
      "Window: clicking occupied slot 0 moves black frame, loads red, and enables clear button");

     pickerDialog.Show();
     pickerDialog.UpdateLayout();
     SavePreview(Path.Combine(folder, "lyrics-color-picker-preview.png"), pickerDialog);

     pickerDialog.ClickClearCustomColor();
     int[] afterClear = pickerDialog.GetUpdatedCustomColors();
     check(afterClear.Length == 16 && afterClear[0] == CustomColorPaletteState.EmptyColorRef &&
      pickerDialog.SelectedCustomSlotIndex == 0 &&
      !pickerDialog.ClearCustomColorButton.IsEnabled,
      "Window: clearing slot 0 resets it to empty and keeps selection frame at slot 0");
    } finally {
     pickerDialog.Close();
    }
    check(!pickerDialog.IsVisible, "Window: custom color picker closes cleanly without lingering");
   } finally {
    settingsPanel.AppearanceChanged -= onAppearanceChanged;
    settingsPanel.ColorDialogPicker = null;
    settingsPanel.CustomColorDialogPicker = null;
    CloseSettings();
   }
  }
  internal async Task SmokeAsync(string folder, Action<bool,string> check) {
   check(Topmost && MinWidth >= LyricsLayoutMetrics.MinimumAdaptiveWidth && MaxWidth == 1400 && MinHeight == 64 && MaxHeight == 260, "Window: topmost and bounded size");
   bool hasTimingHotkeys = InputBindings.OfType<System.Windows.Input.KeyBinding>().Any(b =>
    b.Modifiers == System.Windows.Input.ModifierKeys.Control &&
    (b.Key == System.Windows.Input.Key.Left || b.Key == System.Windows.Input.Key.Right || b.Key == System.Windows.Input.Key.D0));
   check(InputBindings.Count == 8 && !hasTimingHotkeys, "Window: keyboard shortcuts registered without timing hotkeys");
   check(settingsPanelInstance == null, "Window: startup defers creating settings panel until opened");
   check(System.Windows.Automation.AutomationProperties.GetName(settingsPanel).Length > 0, "Window: settings panel has accessible name");
   check(current.Text == "等待 Apple Music", "Window: disconnected state");
   var fake = media as TestMediaSource;
   if (fake == null) throw new InvalidOperationException("Smoke test requires test media source.");
   fake.Sample = TestMediaSource.Connected("界面验证 · 中文与长歌词", 12);
   fake.Sample.Track.IsPlaying = false;
   Refresh(); await pendingSelection; Refresh();
   check(current.Text == "界面验证 · 中文与长歌词 - 测试数据" && next.Text == "暂无匹配歌词" && settingsPanel.CanImport, "Window: connected without lyrics shows track title - artist with muted no-lyrics hint");
   local.Assign(fake.Sample.Track.Key, LrcParser.Parse("[00:10.00]你愛我還是他\n[00:15.00]\n[00:20.00]是不是真的他有比我好", "界面测试 · 本地 LRC"));
   fake.Sample = TestMediaSource.Connected("界面验证 · 中文与长歌词", 3);
   fake.Sample.Track.IsPlaying = false;
   await lyrics.SelectAsync(fake.Sample.Track); Refresh();
   check(current.Text == "界面验证 · 中文与长歌词 - 测试数据" && next.Text == "你愛我還是他", "Window: prelude displays track title - artist and previews first lyric line");
   fake.Sample = TestMediaSource.Connected("界面验证 · 中文与长歌词", 16);
   fake.Sample.Track.IsPlaying = false;
   Refresh();
   check(current.Text == "间奏" && next.Text == "是不是真的他有比我好", "Window: mid-song interlude retains 间奏 label");
   fake.Sample = TestMediaSource.Connected("界面验证 · 中文与长歌词", 12);
   fake.Sample.Track.IsPlaying = false;
   Refresh();
   check(current.Text == "你愛我還是他" && next.Text == "", "Window: synchronized traditional Chinese lyric line before blank interlude");
   local.Assign(fake.Sample.Track.Key, LrcParser.Parse("[00:00.00]界面验证\n[00:10.00]你愛我還是他\n[00:20.00]是不是真的他有比我好", "界面测试 · 本地 LRC"));
   await lyrics.SelectAsync(fake.Sample.Track); Refresh();
   check(current.Text == "你愛我還是他" && next.Text == "是不是真的他有比我好", "Window: synchronized traditional Chinese lyric pair");
   SetLocked(false);
   Width = LyricsLayoutMetrics.DefaultWidth;
   displaySettings.FontSize = LyricsLayoutMetrics.DefaultFontSize;
   displaySettings.FontFamilyName = "Segoe UI";
   displaySettings.FontWeightName = "常规";
   displaySettings.ForegroundHex = "#FFF7FA";
   displaySettings.StrokeHex = "#0F0F12";
   displaySettings.StrokeEnabled = displaySettings.ShadowEnabled = true;
   displaySettings.BackgroundOpacity = 0.65;
   ApplyDisplaySettings();
   CheckDockedLyrics(folder, "default", check);
   CheckLyricLayout(folder, "default", check);
   check(overlayChrome.Frame.IsVisible && overlayChrome.Toolbar.IsVisible &&
    ((SolidColorBrush)overlayChrome.Frame.Background).Color.A > 158, "Window: hover shows frame and controls with the saved backdrop opacity");
   check(overlayChrome.Toolbar.HorizontalAlignment == HorizontalAlignment.Center &&
    PresentationSource.FromVisual(overlayChrome.Toolbar) != PresentationSource.FromVisual(overlayChrome.Frame) &&
    overlayChrome.SettingsButton != null &&
    overlayChrome.LockButton != null &&
    overlayChrome.CloseButton != null &&
    overlayChrome.SettingsButton.Content is System.Windows.Shapes.Path &&
    overlayChrome.LockButton.Content is System.Windows.Shapes.Path &&
    overlayChrome.CloseButton.Content is System.Windows.Shapes.Path,
    "Window: Bevel capsule toolbar is centered with crisp vector Path icons");
   check(ShouldShowChrome(false, true), "Window: keyboard focus reveals chrome when unlocked and settings are closed");
   overlayChrome.SetHovered(false); overlayChrome.SetResizing(true); UpdateLayout();
   bool frameDuringResize = overlayChrome.Frame.IsVisible && !overlayChrome.Toolbar.IsVisible;
   overlayChrome.SetResizing(false); UpdateLayout();
   check(frameDuringResize && !overlayChrome.Frame.IsVisible, "Window: edge resizing keeps backdrop frame visible without hover toolbar and hides after release");
   overlayChrome.SetHovered(true); UpdateLayout();
   overlayChrome.SettingsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
   UpdateLayout();
   overlayChrome.SetHovered(false); UpdateLayout();
   check(overlayChrome.Frame.IsVisible && overlayChrome.Toolbar.IsVisible && overlayChrome.SettingsButton.IsVisible &&
    ShouldShowChrome(false, false) && ((SolidColorBrush)Background).Color.A == 0 && settingsPanel.IsOpen &&
    settingsPanel.TranslationCheckBox != null && settingsPanel.RomanizationCheckBox != null,
    "Window: opening settings keeps backdrop frame and toolbar buttons visible even when pointer leaves the lyric box");
   overlayChrome.SettingsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
   UpdateLayout();
   check(!settingsPanel.IsOpen && !overlayChrome.Frame.IsVisible && !overlayChrome.Toolbar.IsVisible,
    "Window: clicking settings button again closes settings and hides chrome when pointer is away");
   overlayChrome.SetHovered(true); UpdateLayout();
   overlayChrome.SettingsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
   UpdateLayout();
   overlayChrome.SetHovered(false); UpdateLayout();
   bool frameWhileSettingsOpen = settingsPanel.IsOpen && overlayChrome.Frame.IsVisible && overlayChrome.Toolbar.IsVisible;
   settingsPanel.AutoCloseOnDeactivate = true;
   try {
    settingsPanel.SuppressDeactivateDismiss = true;
    settingsPanel.SimulateDeactivatedForTest();
    UpdateLayout();
    bool stayedOpenWhenSuppressed = settingsPanel.IsOpen && overlayChrome.Frame.IsVisible;
    settingsPanel.SuppressDeactivateDismiss = false;
    settingsPanel.SimulateDeactivatedForTest();
    UpdateLayout();
    check(frameWhileSettingsOpen && stayedOpenWhenSuppressed &&
     !settingsPanel.IsOpen && !overlayChrome.Frame.IsVisible && !overlayChrome.Toolbar.IsVisible &&
     settingsPanel.WasJustDismissedByDeactivate(),
     "Window: non-topmost settings window respects SuppressDeactivateDismiss and auto-closes on deactivate while hiding overlay chrome");
   } finally {
    settingsPanel.SuppressDeactivateDismiss = false;
    settingsPanel.AutoCloseOnDeactivate = false;
   }
   SetLocked(true); overlayChrome.SetHovered(ShouldShowChrome(true, false)); UpdateLayout();
   check(overlayChrome.IsLocked && overlayChrome.Frame.Visibility == Visibility.Collapsed &&
    overlayChrome.Toolbar.Visibility == Visibility.Collapsed && overlayChrome.UnlockButton.Visibility == Visibility.Visible &&
    overlayChrome.UnlockButton.Content is System.Windows.Shapes.Path &&
    overlayChrome.UnlockButton.IsEnabled && hitTestBridge.IsClickThrough &&
    !leftResizeHandle.IsHitTestVisible && !rightResizeHandle.IsHitTestVisible &&
    !topResizeHandle.IsHitTestVisible && !bottomResizeHandle.IsHitTestVisible,
    "Window: locked state keeps main overlay click-through while showing a clickable popup unlock button");
   SavePreview(Path.Combine(folder, "lyrics-locked-preview.png"));
   overlayChrome.SetHovered(ShouldShowChrome(false, true)); UpdateLayout();
   check(!overlayChrome.UnlockButton.IsVisible && !overlayChrome.Toolbar.IsVisible && !overlayChrome.Frame.IsVisible,
    "Window: leaving a locked overlay hides the unlock button even with keyboard focus");
   HideWindow(); RestoreWindow();
   check(hitTestBridge.IsClickThrough, "Window: locked click-through persists across hide and restore");
   overlayChrome.SetHovered(ShouldShowChrome(true, false)); UpdateLayout();
   overlayChrome.UnlockButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
   UpdateLayout();
   check(!overlayChrome.IsLocked && overlayChrome.Frame.Visibility == Visibility.Visible &&
    overlayChrome.Toolbar.Visibility == Visibility.Visible && overlayChrome.UnlockButton.Visibility == Visibility.Collapsed &&
    overlayChrome.LockButton.IsEnabled && !hitTestBridge.IsClickThrough,
    "Window: clicking popup unlock restores the toolbar, lyric frame, and hit testing");
   ResizeLyrics(100); check(current.RequestedFontSize == 60, "Window: maximum font size");
   Width = LyricsLayoutMetrics.MinimumWidth;
   userMaxWidth = Width;
   CheckDockedLyrics(folder, "max-narrow", check);
   CheckLyricLayout(folder, "max-narrow", check);
   check(next.Presentation.FontSize < current.Presentation.FontSize, "Window: current and next line retain their font size hierarchy");
   double lyricHeightBeforeSettings = ActualHeight;
   OpenSettings();
   settingsPanel.SettingsWindow.UpdateLayout();
   UpdateLayout();
   Dispatcher.Invoke(new Action(() => { }), System.Windows.Threading.DispatcherPriority.ContextIdle);
   string[] pagePreviewNames = new[] {
    "lyrics-settings-preview.png",
    "lyrics-settings-theme-preview.png",
    "lyrics-settings-motion-preview.png",
    "lyrics-settings-lyrics-preview.png",
    "lyrics-settings-sync-preview.png"
   };
   double minPageH = double.MaxValue;
   double maxPageH = 0;
   bool allPageWidthsBounded = true;
   double anchoredSettingsTop = settingsPanel.SettingsWindow.Top;
   bool allPagesTopAnchored = true;
   for (int pageIdx = 0; pageIdx < pagePreviewNames.Length; pageIdx++) {
    settingsPanel.SelectPage(pageIdx);
    settingsPanel.SettingsWindow.UpdateLayout();
    UpdateLayout();
    Dispatcher.Invoke(new Action(() => { }), System.Windows.Threading.DispatcherPriority.ContextIdle);
    SavePreview(Path.Combine(folder, pagePreviewNames[pageIdx]), settingsPanel.PopupSurface);
    double pageW = settingsPanel.PopupSurface.ActualWidth;
    double pageH = settingsPanel.PopupSurface.ActualHeight;
    if (pageW <= 0 || pageW > 621) allPageWidthsBounded = false;
    if (pageH < minPageH) minPageH = pageH;
    if (pageH > maxPageH) maxPageH = pageH;
    if (Math.Abs(settingsPanel.SettingsWindow.Top - anchoredSettingsTop) > 1.0) allPagesTopAnchored = false;
   }
   settingsPanel.SelectPage(0);
   settingsPanel.SettingsWindow.UpdateLayout();
   UpdateLayout();
   check(allPageWidthsBounded && minPageH > 0 && (maxPageH - minPageH) >= 40 && maxPageH < 480 && allPagesTopAnchored,
    string.Format("Window: 5 settings pages adapt height to content (minH={0:0.0}, maxH={1:0.0}, diff={2:0.0}) within 620 DIP width and stay top-anchored",
     minPageH, maxPageH, maxPageH - minPageH));
   check(settingsPanel.IsOpen && settingsPanel.PopupSurface.ActualWidth > 0 && settingsPanel.PopupSurface.ActualWidth <= 621 &&
    settingsPanel.SettingsWindow != null && !settingsPanel.SettingsWindow.Topmost && settingsPanel.SettingsWindow.Owner == null &&
    settingsPanel.CanImport && settingsPanel.SwitchVersionButton != null && settingsPanel.EarlierLargeButton != null && settingsPanel.LaterLargeButton != null &&
    Math.Abs(ActualHeight - lyricHeightBeforeSettings) < 0.1,
    "Window: independent non-topmost Bevel settings window (<=620 DIP) opens cleanly without Owner or changing lyric height");
   settingsPanel.FontWeightLightButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
   UpdateLayout();
   bool lightWeightOk = displaySettings.FontWeightName == "细体" && current.LyricsFontWeight == FontWeights.Light;
   settingsPanel.FontWeightBoldButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
   UpdateLayout();
   bool boldWeightOk = displaySettings.FontWeightName == "粗体" && current.LyricsFontWeight == FontWeights.Bold;
   settingsPanel.FontWeightNormalButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
   UpdateLayout();
   bool normalWeightOk = displaySettings.FontWeightName == "常规" && current.LyricsFontWeight == FontWeights.Normal;
   displaySettings.FontWeightName = "半粗";
   ApplyDisplaySettings();
   UpdateLayout();
   bool legacySemiBoldNormalized = displaySettings.FontWeightName == "粗体" && current.LyricsFontWeight == FontWeights.Bold;
   displaySettings.FontWeightName = "常规";
   ApplyDisplaySettings();
   UpdateLayout();
   check(lightWeightOk && boldWeightOk && normalWeightOk && legacySemiBoldNormalized,
    "Window: 3-tier font weight capsule (Light/Normal/Bold) applies cleanly and normalizes legacy SemiBold to Bold");
   CloseSettings();
   Rect settingsWorkArea = SystemParameters.WorkArea;
   Top = settingsWorkArea.Top + 80; KeepWindowVisible(); UpdateLayout();
   overlayChrome.SetHovered(false);
   current.Text = "你愛我還是他你愛我還是他";
   UpdateLayout();
   check(current.Presentation.FontSize == 60 && current.Presentation.FontSize > next.Presentation.FontSize &&
    current.Presentation.Overflow > 0 &&
    current.Presentation.Mode == (SystemParameters.ClientAreaAnimation ? LyricsLongLineMode.Marquee : LyricsLongLineMode.Ellipsis) &&
    FitsTrackVertically(current),
    "Window: Method 1 preserves requested font size on overflowing line and scrolls without shrinking");
   current.Text = string.Concat(System.Linq.Enumerable.Repeat("你愛我還是他", 12));
   current.AnimateLongLines = false;
   UpdateLayout();
   check(current.Presentation.FontSize == 60 && current.Presentation.Mode == LyricsLongLineMode.Ellipsis && FitsTrackVertically(current), "Window: long lyrics ellipsize at requested font size when animation is off");
   current.AnimateLongLines = true;
   UpdateLayout();
   check(current.Presentation.FontSize == 60 && current.Presentation.Mode == (SystemParameters.ClientAreaAnimation ? LyricsLongLineMode.Marquee : LyricsLongLineMode.Ellipsis) && FitsTrackVertically(current),
    "Window: long lyrics respect the system animation setting");
   ResizeLyrics(-100);
   check(current.RequestedFontSize == 20 && next.Presentation.FontSize < current.Presentation.FontSize &&
    next.Presentation.FontSize >= LyricsLayoutMetrics.MinimumSecondaryFontSize,
    "Window: minimum font size 20 preserves secondary hierarchy");

   Width = LyricsLayoutMetrics.DefaultWidth;
   displaySettings.FontSize = LyricsLayoutMetrics.DefaultFontSize;
   ApplyDisplaySettings(); UpdateLayout(); KeepWindowVisible();
   double widthBeforeVerticalResize = Width;
   double bottomBeforeTopDrag = Top + ActualHeight;
   double heightBeforeTopDrag = ActualHeight;
   StartResizeSession(ResizeEdge.Top, new Point(0, 0));
   ApplyResizeDelta(0, -40);
   bool topDragFrameVisible = overlayChrome.Frame.IsVisible && !overlayChrome.Toolbar.IsVisible;
   FinishResize(true);
   check(topDragFrameVisible && !overlayChrome.Frame.IsVisible &&
    displaySettings.FontSize > LyricsLayoutMetrics.DefaultFontSize &&
    ActualHeight > heightBeforeTopDrag &&
    Math.Abs(Width - widthBeforeVerticalResize) < 0.1 &&
    Math.Abs((Top + ActualHeight) - bottomBeforeTopDrag) < 1.5,
    "Window: top-edge drag increases font size and height while anchoring bottom edge and preserving width");

   double topBeforeBottomDrag = Top;
   double sizeBeforeBottomDrag = displaySettings.FontSize;
   StartResizeSession(ResizeEdge.Bottom, new Point(0, 0));
   ApplyResizeDelta(0, -35);
   FinishResize(true);
   check(displaySettings.FontSize < sizeBeforeBottomDrag &&
    Math.Abs(Width - widthBeforeVerticalResize) < 0.1 &&
    Math.Abs(Top - topBeforeBottomDrag) < 1.5,
    "Window: bottom-edge drag shrinks font size and height while anchoring top edge and preserving width");

   double fontBeforeHorizontalDrag = displaySettings.FontSize;
   double leftBeforeLeftDrag = Left;
   StartResizeSession(ResizeEdge.Left, new Point(0, 0));
   ApplyResizeDelta(60, 0);
   FinishResize(true);
   check(Math.Abs(Width - (widthBeforeVerticalResize - 60)) < 0.5 &&
    Math.Abs(Left - (leftBeforeLeftDrag + 60)) < 0.5 &&
    Math.Abs(displaySettings.FontSize - fontBeforeHorizontalDrag) < 0.01,
    "Window: horizontal edge drag changes only width and left position without altering font size");

   Width = LyricsLayoutMetrics.DefaultWidth;
   displaySettings.FontSize = LyricsLayoutMetrics.DefaultFontSize;
   ApplyDisplaySettings(); KeepWindowVisible();
   var triSmokeDoc = new LyricDocument {
    IsSynchronized = true, Source = "三轨验证",
    Lines = new System.Collections.Generic.List<LyricLine> {
     new LyricLine(10, "夢灯籠", "梦灯笼", "yumetourou"),
     new LyricLine(20, "この声が届く", "这声音能传达到", "kono koe ga todoku")
    }
   };
   var triTrack = fake.Sample.Track;
   local.Assign(triTrack.Key, triSmokeDoc);
   await lyrics.SelectAsync(triTrack);
   fake.Sample.Track.PositionSeconds = 11.0;
   displaySettings.ShowTranslation = false; displaySettings.ShowRomanization = false; ApplyDisplaySettings(); Refresh(); UpdateLayout();
   check(current.Text == "夢灯籠" && next.Text == "この声が届く" && third.Visibility == Visibility.Collapsed && MaxHeight == LyricsLayoutMetrics.MaximumHeight,
    "Window: 2-track default renders original and next line with third track collapsed");
   displaySettings.ShowTranslation = true; displaySettings.ShowRomanization = false; ApplyDisplaySettings(); Refresh(); UpdateLayout();
   check(current.Text == "夢灯籠" && next.Text == "梦灯笼" && third.Visibility == Visibility.Collapsed && MaxHeight == LyricsLayoutMetrics.MaximumHeight,
    "Window: translation-only renders original and translation in 2-track mode");
   displaySettings.ShowTranslation = false; displaySettings.ShowRomanization = true; ApplyDisplaySettings(); Refresh(); UpdateLayout();
   check(current.Text == "夢灯籠" && next.Text == "yumetourou" && third.Visibility == Visibility.Collapsed && MaxHeight == LyricsLayoutMetrics.MaximumHeight,
    "Window: romanization-only renders original and romanization in 2-track mode");
   displaySettings.ShowTranslation = true; displaySettings.ShowRomanization = true; ApplyDisplaySettings(); Refresh(); UpdateLayout();
   check(current.Text == "夢灯籠" && next.Text == "yumetourou" && third.Text == "梦灯笼" &&
    third.Visibility == Visibility.Visible && MaxHeight == LyricsLayoutMetrics.MaximumThreeTrackHeight &&
    FitsTrackVertically(current) && FitsTrackVertically(next) && FitsTrackVertically(third),
    "Window: compact 3-track mode renders original, romanization, and translation without vertical clipping");
   displaySettings.ShowTranslation = false; displaySettings.ShowRomanization = false; ApplyDisplaySettings();
   local.Assign(fake.Sample.Track.Key, LrcParser.Parse("[00:00.00]界面验证\n[00:10.00]你愛我還是他\n[00:20.00]是不是真的他有比我好", "界面测试 · 本地 LRC"));
   await lyrics.SelectAsync(fake.Sample.Track);
   ResizeLyrics(-100);
   fake.Sample.Track.IsPlaying = false; fake.Sample.Track.PositionSeconds = 18.4;
   OpenSettings();
   ChangeTiming(0.1, false);
   check(displayedLineIndex == 2 && currentTimingLabel == "提前 0.1 秒" && settingsPanel.TimingStatusText.Contains("提前 0.1 秒") && !settingsPanel.TimingStatusText.Contains("1.5"),
    "Window: 0.1s calibration displays relative adjustment without exposing internal 1.5s baseline");
   ChangeTiming(0.5, false);
   check(currentTimingLabel == "提前 0.6 秒" && settingsPanel.TimingStatusText.Contains("提前 0.6 秒"),
    "Window: 0.5s calibration stacks cleanly on per-song offset");
   ChangeTiming(-0.6, false);
   check(displayedLineIndex == 1 && timing.Read(fake.Sample.Track.Key) == 1.5 && currentTimingLabel == "默认" && settingsPanel.TimingStatusText.Contains("默认（0.0 秒）") && !settingsPanel.TimingStatusText.Contains("1.5"),
    "Window: adjusting back to zero restores clean default status without 1.5s baseline");
   ChangeTiming(20, false);
   check(Math.Abs(timing.ReadRelative(fake.Sample.Track.Key) - 15.0) < 0.001 && currentTimingLabel == "提前 15.0 秒",
    "Window: per-song calibration clamps positive relative offset at +15.0s");
   ChangeTiming(-40, false);
   check(Math.Abs(timing.ReadRelative(fake.Sample.Track.Key) + 15.0) < 0.001 && currentTimingLabel == "延后 15.0 秒",
    "Window: per-song calibration clamps negative relative offset at -15.0s");
   ChangeTiming(0, true);
   check(displayedLineIndex == 1 && timing.Read(fake.Sample.Track.Key) == 1.5 && currentTimingLabel == "默认" && settingsPanel.TimingStatusText.Contains("默认（0.0 秒）"),
    "Window: reset shows default 0.0s while retaining the internal baseline");
   CloseSettings();
   fake.Sample.TimelineReliable = false; Refresh(); check(current.Text == "时间轴不可用", "Window: missing timeline state");
   fake.Sample.TimelineReliable = true; fake.Sample.Track.IsPlaying = false; Refresh(); check(currentStatusText == "已暂停", "Window: paused state");
   string[] untimedLines = {
    "櫻花覆蓋地面", "風輕輕吹過", "沿著河岸慢慢走過熟悉的街道",
    "還記得那天我們一起看見的晚霞", "那些沒有說完的話留在春天裡"
   };
   string untimedText = string.Join("\n", untimedLines);
   local.Assign(fake.Sample.Track.Key, LrcParser.Parse(untimedText, "文本测试"));
   await lyrics.SelectAsync(fake.Sample.Track); Refresh(); UpdateLayout();
   check(current.Text == untimedLines[0] && next.Text == untimedLines[1] && next.Presentation.Mode == LyricsLongLineMode.Fit,
    "Window: unsynchronized text displays only the first two lines without overflowing the next track");
   var untimedDocument = lyrics.Read().Document;
   check(currentStatusText == "仅有非同步歌词" && displayedLineIndex == -1 && untimedDocument != null && !untimedDocument.IsSynchronized &&
    string.Join("\n", untimedDocument.Lines.ConvertAll(line => line.Text)) == untimedText,
    "Window: unsynchronized text is labeled and preserves every source line");
   hotkeyRegistered = true; lockHotkeyRegistered = false; UpdateHotkeyNotice(); OpenSettings(); Refresh();
   check(settingsPanel.DetailText.Contains("Ctrl+Alt+Shift+L"), "Window: hotkey registration failure surfaces in settings details");
   CloseSettings();
   hotkeyRegistered = true; lockHotkeyRegistered = true; UpdateHotkeyNotice(); Refresh();
   fake.Sample = new MediaSample { Status = "Error", Message = "Test error" }; Refresh(); check(current.Text == "媒体读取失败", "Window: media error state");
   fake.Sample = new MediaSample { ReceivedAtUtc = DateTime.UtcNow.AddSeconds(-5) }; Refresh(); check(current.Text == "媒体连接中断", "Window: stale media state");
   CheckColorPickers(check, folder);
   HideWindow(); check(!IsVisible, "Window: hide"); RestoreWindow(); check(IsVisible, "Window: restore");

   var startupPreferences = new LyricsWindowPreferences {
    Enabled = false, Locked = true, Width = 637,
    Display = new LyricsDisplaySettings {
     FontSize = 37, ForegroundHex = "#4A91C3", FontFamilyName = "Consolas", FontWeightName = "粗体",
     StrokeHex = "#234567", BackgroundOpacity = 0.35, StrokeEnabled = false, ShadowEnabled = false, AnimateLongLines = false,
     ShowTranslation = true, ShowRomanization = true,
     CustomColors = new[] { 0x00336699, 0x00CC8844 }
    }
   };
   const string startupTrackKey = "smoke-startup-track";
   startupPreferences.TimingOffsets[startupTrackKey] = 2.4;
   string startupSettingsPath = Path.Combine(folder, "startup-preferences-" + Guid.NewGuid().ToString("N"), "settings.json");
   var startupStore = new LyricsPreferencesStore(startupSettingsPath);
   var saved = startupStore.Save(startupPreferences);
   check(saved.Succeeded, "Window: save isolated startup preferences with lyrics disabled");
   if (!saved.Succeeded) return;
   byte[] originalSettings = File.ReadAllBytes(startupSettingsPath);

   HideWindow();
   bool wasHidden = !IsVisible;
   LoadStartupPreferences(startupStore);
   check(wasHidden && IsVisible && startupStore.LastLoadStatus == LyricsPreferencesLoadStatus.Loaded,
    "Window: manual startup shows lyrics despite saved Enabled=false");
   UpdateLayout();
   var applied = ReadPreferencesForPersistence();
   var display = applied.Display;
   var expectedDisplay = startupPreferences.Display;
   double expectedWidth = startupPreferences.Width;
   double dpiScale = VisualTreeHelper.GetDpi(this).DpiScaleX;
   double widthErrorPixels = Math.Max(Math.Abs(applied.Width - expectedWidth), Math.Abs(ActualWidth - expectedWidth)) * dpiScale;
   bool widthPreserved = startupStore.Current.Width == expectedWidth && widthErrorPixels <= 1.000001;
   check(widthPreserved, widthPreserved ? "Window: manual startup preserves width within one device pixel" :
    string.Format("Window: manual startup preserves width (expected={0:R}, loaded={1:R}, applied={2:R}, actual={3:R}, dpiScale={4:R})",
     expectedWidth, startupStore.Current.Width, applied.Width, ActualWidth, dpiScale));

   double appliedTiming = timing.Read(startupTrackKey);
   double expectedTiming = startupPreferences.TimingOffsets[startupTrackKey];
   bool lockAndTimingPreserved = applied.Locked == startupPreferences.Locked && appliedTiming == expectedTiming;
   check(lockAndTimingPreserved, lockAndTimingPreserved ? "Window: manual startup preserves lock and track timing" :
    string.Format("Window: manual startup preserves lock and track timing (lock={0}, expected={1}; timing={2:R}, expected={3:R})",
     applied.Locked, startupPreferences.Locked, appliedTiming, expectedTiming));

   var foregroundBrush = current.ForegroundBrush as SolidColorBrush;
   Color? foregroundColor = foregroundBrush == null ? (Color?)null : foregroundBrush.Color;
   check(display.FontSize == expectedDisplay.FontSize && current.RequestedFontSize == expectedDisplay.FontSize &&
    display.ForegroundHex == expectedDisplay.ForegroundHex && foregroundColor == Color.FromRgb(0x4A, 0x91, 0xC3) &&
    display.FontFamilyName == expectedDisplay.FontFamilyName && display.FontWeightName == expectedDisplay.FontWeightName,
    "Window: manual startup preserves font and foreground color");
   check(display.StrokeHex == expectedDisplay.StrokeHex && display.BackgroundOpacity == expectedDisplay.BackgroundOpacity &&
    display.StrokeEnabled == expectedDisplay.StrokeEnabled && display.ShadowEnabled == expectedDisplay.ShadowEnabled && display.AnimateLongLines == expectedDisplay.AnimateLongLines &&
    display.ShowTranslation == expectedDisplay.ShowTranslation && display.ShowRomanization == expectedDisplay.ShowRomanization &&
    LyricsDisplaySettings.CustomColorsEqual(display.CustomColors, expectedDisplay.CustomColors),
    "Window: manual startup preserves stroke, opacity, custom colors and appearance switches");
   check(!startupStore.Current.Enabled && File.Exists(startupSettingsPath) && originalSettings.SequenceEqual(File.ReadAllBytes(startupSettingsPath)),
    "Window: manual startup leaves the source preferences unchanged and disabled");

   SetEnabled(false);
   check(!IsVisible && !fake.IsPolling && !timer.IsEnabled && fake.StopCount >= 1 && lyrics.Read().Document == null && !ReadPreferencesForPersistence().Enabled,
    "Window: SetEnabled(false) hides overlay, stops media polling, and clears cached lyrics");
   fake.Sample = TestMediaSource.Connected("切歌后旧歌词不可闪回", 15);
   int resetsBeforeEnable = fake.ResetCount;
   SetEnabled(true);
   check(IsVisible && fake.IsPolling && timer.IsEnabled && fake.ResetCount > resetsBeforeEnable &&
    ReadPreferencesForPersistence().Enabled && current.Text == "等待 Apple Music",
    "Window: SetEnabled(true) resets stale sample, restarts polling, and shows overlay without stale track flash");

   LoadStartupPreferences(startupStore, false, true);
   if (userEnabled) StartMediaPolling(false); else { timer.Stop(); StopMediaPolling(); }
   var autoHiddenState = ReadHostState();
   check(!autoHiddenState.Enabled && !autoHiddenState.Visible && !autoHiddenState.Polling,
    "Window: auto-launch keeps overlay hidden and polling stopped when Enabled=false");

   var autoEnabledPrefs = LyricsPreferencesStore.CreateDefaultPreferences();
   autoEnabledPrefs.Enabled = true;
   string autoEnabledPath = Path.Combine(folder, "auto-enabled-" + Guid.NewGuid().ToString("N"), "settings.json");
   var autoEnabledStore = new LyricsPreferencesStore(autoEnabledPath);
   check(autoEnabledStore.Save(autoEnabledPrefs).Succeeded, "Window: save isolated auto-launch Enabled=true preferences");
   LoadStartupPreferences(autoEnabledStore, false, true);
   if (userEnabled) { StartMediaPolling(false); timer.Start(); } else { timer.Stop(); StopMediaPolling(); }
   var autoVisibleState = ReadHostState();
   check(autoVisibleState.Enabled && autoVisibleState.Visible && autoVisibleState.Polling,
    "Window: auto-launch immediately shows overlay and starts polling when Enabled=true");
   StopMediaPolling();
   HideWindow();
   check(ReadPreferencesForPersistence().Enabled && !IsVisible && !fake.IsPolling,
    "Window: client-exit cleanup preserves Enabled=true while stopping polling");

   Rect workArea = SystemParameters.WorkArea;
   double expectedLeft = Math.Round(workArea.Left + 123);
   double expectedTop = Math.Round(workArea.Top);
   var positionedPrefs = LyricsPreferencesStore.CreateDefaultPreferences();
   positionedPrefs.Enabled = true;
   positionedPrefs.Left = expectedLeft;
   positionedPrefs.Top = expectedTop;
   string positionedPath = Path.Combine(folder, "positioned-" + Guid.NewGuid().ToString("N"), "settings.json");
   var positionedStore = new LyricsPreferencesStore(positionedPath);
   check(positionedStore.Save(positionedPrefs).Succeeded, "Window: save isolated non-center window position");
   var positioned = new LyricsWindow(new TestMediaSource(), new LocalLyricsProvider(), true, false, positionedPath) {
    ShowActivated = false,
    ShowInTaskbar = false
   };
   try {
    positioned.LoadStartupPreferences(new LyricsPreferencesStore(positionedPath), true, false);
    positioned.Show();
    positioned.UpdateLayout();
    check(positioned.WindowStartupLocation == WindowStartupLocation.Manual &&
     Math.Abs(positioned.Left - expectedLeft) <= 1.0 &&
     Math.Abs(positioned.Top - expectedTop) <= 1.0 &&
     positioned.current.AlignInkToTop,
     "Window: initial Show() restores saved non-center Left/Top without reverting to CenterScreen");
   } finally {
    positioned.Close();
   }
   check(!LyricsOverlayHover.IsHandleCloaked(IntPtr.Zero) && !LyricsOverlayHover.IsWindowCloaked(this),
    "Window: active overlay is not reported as DWM-cloaked");

   CheckKaraokeAndAdaptiveSettings(folder, fake, check);
  }
  static bool HasNonTextBoxScrollViewer(DependencyObject root) {
   if (root == null) return false;
   int count = VisualTreeHelper.GetChildrenCount(root);
   for (int i = 0; i < count; i++) {
    DependencyObject child = VisualTreeHelper.GetChild(root, i);
    var sv = child as ScrollViewer;
    if (sv != null && !(sv.TemplatedParent is System.Windows.Controls.Primitives.TextBoxBase)) return true;
    if (HasNonTextBoxScrollViewer(child)) return true;
   }
   return false;
  }
  void CheckKaraokeAndAdaptiveSettings(string folder, TestMediaSource fake, Action<bool,string> check) {
   RestoreWindow();
   var sweepLine = new LyricLine(10.0, "你好世界和平安康");
   for (int i = 0; i < 8; i++) {
    sweepLine.Words.Add(new LyricWord(10.0 + i, 11.0 + i, sweepLine.Text.Substring(i, 1), i, 1));
   }
   var sweepDoc = new LyricDocument {
    IsSynchronized = true,
    ProviderId = "qq",
    Source = "QQ 音乐（逐字） · 扫光测试",
    Lines = new System.Collections.Generic.List<LyricLine> {
     sweepLine,
     new LyricLine(20.0, "下一句静态副轨歌词")
    }
   };

   Width = LyricsLayoutMetrics.DefaultWidth;
   Top = SystemParameters.WorkArea.Top + 100;
   displaySettings.ColorPresetName = LyricsColorPresets.DefaultPresetName;
   displaySettings.HighlightStartHex = "#FF2A85";
   displaySettings.HighlightEndHex = "#00F0FF";
   displaySettings.ForegroundHex = "#F4F8FF";
   displaySettings.StrokeHex = "#140B24";
   displaySettings.StrokeEnabled = true;
   displaySettings.ShadowEnabled = true;
   displaySettings.BackgroundOpacity = 0;
   displaySettings.FontSize = 36;
   displaySettings.WordFloatEnabled = false;
   displaySettings.WordGlowEnabled = false;
   displaySettings.AnimationFps = 120;
   displaySettings.ShowTranslation = false;
   displaySettings.ShowRomanization = false;
   ApplyDisplaySettings();

   fake.Sample = TestMediaSource.Connected("卡拉OK扫光测试", 12.5);
   fake.Sample.Track.IsPlaying = false;
   local.Assign(fake.Sample.Track.Key, sweepDoc);
   pendingSelection = lyrics.SelectAsync(fake.Sample.Track);
   pendingSelection.GetAwaiter().GetResult();
   Refresh();
   UpdateLayout();

   check(current.HasActiveWordTiming && current.ComputedWordSpanCount == 8 && !next.HasActiveWordTiming,
    "Window: karaoke sweep computes word spans only for primary track");

   // Render offscreen at 50% line progress (12.5 + 1.5 = 14.0s) and verify left chromatic highlight vs right unplayed white + static secondary.
   var sweepBmp = new RenderTargetBitmap((int)Math.Ceiling(ActualWidth), (int)Math.Ceiling(ActualHeight), 96, 96, PixelFormats.Pbgra32);
   sweepBmp.Render(this);
   var sweepEncoder = new PngBitmapEncoder();
   sweepEncoder.Frames.Add(BitmapFrame.Create(sweepBmp));
   using (var stream = File.Create(Path.Combine(folder, "lyrics-karaoke-sweep-preview.png"))) {
    sweepEncoder.Save(stream);
   }
   int bmpW = sweepBmp.PixelWidth;
   int bmpH = sweepBmp.PixelHeight;
   byte[] pixels = new byte[bmpW * 4 * bmpH];
   sweepBmp.CopyPixels(pixels, bmpW * 4, 0);
   int splitY = (int)Math.Round(current.TranslatePoint(new Point(0, current.ActualHeight), contentRoot).Y);
   bool leftHasChromaticHighlight = false;
   bool rightHasWhiteUnplayed = false;
   bool rightFarHasChromaticHighlight = false;
   bool nextHasChromaticHighlight = false;
   for (int py = 0; py < bmpH; py++) {
    int rowOffset = py * bmpW * 4;
    for (int px = 0; px < bmpW; px++) {
     int idx = rowOffset + px * 4;
     byte b = pixels[idx];
     byte g = pixels[idx + 1];
     byte r = pixels[idx + 2];
     byte a = pixels[idx + 3];
     if (a < 180) continue;
     int chroma = Math.Max(Math.Abs(r - g), Math.Max(Math.Abs(r - b), Math.Abs(g - b)));
     if (py < splitY) {
      if (px < bmpW / 2 - 10 && chroma >= 45) leftHasChromaticHighlight = true;
      if (px > bmpW / 2 + 10 && r >= 220 && g >= 220 && b >= 220 && chroma <= 25) rightHasWhiteUnplayed = true;
      if (px > bmpW / 2 + 40 && chroma >= 45) rightFarHasChromaticHighlight = true;
     } else {
      if (chroma >= 45) nextHasChromaticHighlight = true;
     }
    }
   }
   check(leftHasChromaticHighlight && rightHasWhiteUnplayed && !rightFarHasChromaticHighlight && !nextHasChromaticHighlight,
    "Window: karaoke sweep renders dual-color highlight on left half, unplayed base on right half, and static secondary track");

   // 120 / 60 FPS VSync CompositionTarget.Rendering scheduling
   fake.Sample.Track.IsPlaying = true;
   Refresh();
   check(displaySettings.AnimationFps == 120 && IsHighRefreshRenderActive && TimerInterval == TimeSpan.FromMilliseconds(50),
    "Window: playing word-synced lyric activates VSync CompositionTarget.Rendering at 120 FPS default");
   OpenSettings();
   UpdateLayout();
   Dispatcher.Invoke(new Action(() => { }), System.Windows.Threading.DispatcherPriority.ContextIdle);
   settingsPanel.AnimationFpsCombo.SelectedIndex = 1;
   UpdateLayout();
   check(displaySettings.AnimationFps == 60 && IsHighRefreshRenderActive,
    "Window: switching AnimationFps to 60 FPS keeps VSync rendering active with 60 FPS pacing");
   fake.Sample.Track.IsPlaying = false;
   Refresh();
   check(!IsHighRefreshRenderActive && TimerInterval == TimeSpan.FromMilliseconds(300),
    "Window: pausing unsubscribes CompositionTarget.Rendering and throttles timer to 300ms");

   // Independent Bevel settings window + zero ScrollViewer + clean page layout
   settingsPanel.SelectPage(0);
   UpdateLayout();
   Dispatcher.Invoke(new Action(() => { }), System.Windows.Threading.DispatcherPriority.ContextIdle);
   SavePreview(Path.Combine(folder, "lyrics-settings-display-preview.png"), settingsPanel.PopupSurface);
   double surfaceH = settingsPanel.PopupSurface.ActualHeight;
   double surfaceW = settingsPanel.PopupSurface.ActualWidth;
   bool noScrollViewer = !HasNonTextBoxScrollViewer(settingsPanel.PopupSurface);
   check(noScrollViewer && surfaceW >= 600 && surfaceW <= 621 && surfaceH >= 320 && surfaceH < 480,
    string.Format("Window: independent Bevel settings window renders without ScrollViewer (noSV={0}, w={1:0}, h={2:0})", noScrollViewer, surfaceW, surfaceH));

   // Stroke checkbox + stroke color integrated enable/disable
   settingsPanel.SelectPage(1);
   UpdateLayout();
   settingsPanel.StrokeCheckBox.IsChecked = false;
   UpdateLayout();
   check(!displaySettings.StrokeEnabled && !current.StrokeEnabled &&
    !settingsPanel.StrokeColorBox.IsEnabled && !settingsPanel.StrokeColorPickerButton.IsEnabled,
    "Window: unchecking stroke disables stroke rendering and disables stroke color inputs");
   settingsPanel.StrokeCheckBox.IsChecked = true;
   UpdateLayout();
   check(displaySettings.StrokeEnabled && current.StrokeEnabled &&
    settingsPanel.StrokeColorBox.IsEnabled && settingsPanel.StrokeColorPickerButton.IsEnabled,
    "Window: re-checking stroke restores stroke rendering and enables stroke color inputs");

   // Preset selection and automatic switch to Custom
   settingsPanel.ColorPresetCombo.SelectedItem = "马卡龙甜心";
   UpdateLayout();
   check(displaySettings.HighlightStartHex == "#FF8FAB" && displaySettings.HighlightEndHex == "#72EFDD" &&
    current.HighlightStartColor == Color.FromRgb(0xFF, 0x8F, 0xAB) &&
    current.HighlightEndColor == Color.FromRgb(0x72, 0xEF, 0xDD),
    "Window: selecting a built-in color preset updates all colors and live presenter brushes immediately");
   settingsPanel.HighlightStartColorBox.Text = "#112233";
   UpdateLayout();
   check(string.Equals(settingsPanel.ColorPresetCombo.SelectedItem as string, LyricsColorPresets.CustomPresetName, StringComparison.Ordinal) &&
    displaySettings.ColorPresetName == LyricsColorPresets.CustomPresetName,
    "Window: editing a highlight color box automatically switches ColorPresetCombo to Custom");

   // Optional WordFloat (Word Swell) and WordGlow toggles without vertical clipping
   settingsPanel.SelectPage(2);
   UpdateLayout();
   settingsPanel.WordFloatCheckBox.IsChecked = true;
   settingsPanel.WordGlowCheckBox.IsChecked = true;
   UpdateLayout();
   check(displaySettings.WordFloatEnabled && displaySettings.WordGlowEnabled &&
    current.WordFloatEnabled && current.WordGlowEnabled && FitsTrackVertically(current),
    "Window: WordFloatEnabled and WordGlowEnabled toggles apply cleanly without vertical clipping");
   settingsPanel.WordFloatCheckBox.IsChecked = false;
   settingsPanel.WordGlowCheckBox.IsChecked = false;
   CloseSettings();

   // Long word-synced line active-word center tracking + vertical resize WordSpan sync
   var longWordLine = new LyricLine(10.0, string.Concat(System.Linq.Enumerable.Repeat("长句逐字扫光焦点跟随", 5)));
   int longChars = longWordLine.Text.Length;
   for (int i = 0; i < longChars; i++) {
    longWordLine.Words.Add(new LyricWord(10.0 + i * 0.4, 10.4 + i * 0.4, longWordLine.Text.Substring(i, 1), i, 1));
   }
   Width = LyricsLayoutMetrics.MinimumWidth;
   userMaxWidth = Width;
   displaySettings.AnimateLongLines = true;
   displaySettings.FontSize = 36;
   ApplyDisplaySettings();
   current.SetLyricLine(longWordLine.Text, longWordLine.Words);
   UpdateLayout();
   current.SetPlaybackTime(11.0);
   double shiftEarly = current.CurrentShiftX;
   current.SetPlaybackTime(10.0 + longChars * 0.22);
   double shiftMid = current.CurrentShiftX;
   current.SetPlaybackTime(10.0 + longChars * 0.4 + 1.0);
   double shiftEnd = current.CurrentShiftX;
   check(current.Presentation.Mode == (SystemParameters.ClientAreaAnimation ? LyricsLongLineMode.Marquee : LyricsLongLineMode.Ellipsis) &&
    (!SystemParameters.ClientAreaAnimation || (Math.Abs(shiftEarly) < 0.1 && shiftMid < 0 && shiftEnd <= shiftMid)),
    "Window: long word-synced line tracks active word at center and clamps cleanly at both ends");

   double progressBeforeResize = current.CurrentProgressX;
   StartResizeSession(ResizeEdge.Bottom, new Point(0, 0));
   ApplyResizeDelta(0, 30);
   FinishResize(true);
   UpdateLayout();
   check(displaySettings.FontSize > 36 && current.ComputedWordSpanCount == longChars &&
    current.CurrentProgressX > progressBeforeResize && FitsTrackVertically(current),
    "Window: vertical edge font resize recalculates WordSpans proportionally without clipping");

   // Stage 4 checks: Single line mode, Vertical orientation single-column no-wrap, Auto-Fade on Pause
   displaySettings.LineCountMode = LyricsLineCountMode.Single;
   displaySettings.ShowTranslation = false;
   displaySettings.ShowRomanization = false;
   ApplyDisplaySettings();
   Refresh();
   UpdateLayout();
   check(next.Visibility == Visibility.Collapsed && third.Visibility == Visibility.Collapsed,
    "Window: Stage 4 Single line mode hides next lyric track");

   displaySettings.Orientation = LyricsOrientation.Vertical;
   displaySettings.VerticalHeight = 420;
   displaySettings.FontSize = 28;
   ApplyDisplaySettings();
   current.SetLyricLine("夜空中最亮的星 Starlight 2026", null);
   UpdateLayout();
   check(SizeToContent == SizeToContent.Width && Math.Abs(Height - 420) < 1.0 &&
    current.Orientation == LyricsOrientation.Vertical && current.VerticalRunCount > 0,
    "Window: Stage 4 Vertical mode renders single-column mixed-script layout at configured VerticalHeight");
   SavePreview(Path.Combine(folder, "lyrics-vertical-preview.png"));

   DateTime pauseBase = DateTime.UtcNow;
   displaySettings.Orientation = LyricsOrientation.Horizontal;
   displaySettings.LineCountMode = LyricsLineCountMode.Double;
   displaySettings.AutoFadeOnPauseEnabled = true;
   ApplyDisplaySettings();
   UpdateAutoFadeState(pauseBase, true, false);
   UpdateAutoFadeState(pauseBase.AddSeconds(6.0), true, false);
   bool fadedWhenPaused = IsAutoFadedOut;
   UpdateAutoFadeState(pauseBase.AddSeconds(6.5), false, false);
   check(fadedWhenPaused && !IsAutoFadedOut,
    "Window: Stage 4 Auto-Fade on Pause fades out after 5s idle and wakes immediately on resume");

   // Stage 3: taskbar hidden while keeping tray icon
   check(!ShowInTaskbar, "Window: overlay hides taskbar button while keeping system tray entry");

   // Pure Mode stationary window + centered GPU backdrop frame adaptation + zero drift
   Rect wa = SystemParameters.WorkArea;
   displaySettings.Orientation = LyricsOrientation.Horizontal;
   displaySettings.LineCountMode = LyricsLineCountMode.Double;
   displaySettings.AdaptiveWidthEnabled = true;
   displaySettings.BackgroundOpacity = 0.0;
   displaySettings.ShowTranslation = false;
   displaySettings.ShowRomanization = false;
   displaySettings.FontSize = 30;
   userMaxWidth = 760;
   Width = 760;
   Left = Math.Round(wa.Left + (wa.Width - 760) / 2.0);
   Top = wa.Top + 120;
   ApplyDisplaySettings();
   UpdateLayout();
   double left0 = Left;
   double width0 = Width;
   current.SetLyricLine("短句", null);
   next.SetLyricLine("星", null);
   UpdateLayout();
   ApplyAdaptiveWidthStep(0.08);
   UpdateLayout();
   double shortW = overlayChrome.CurrentAdaptiveVisualWidth;
   double leftAfterShort = Left;
   double widthAfterShort = Width;
   var persistedWhileShort = ReadPreferencesForPersistence();
   current.SetLyricLine("这是一句非常长的歌词用于验证纯净模式居中黑框平滑展开且窗口绝对静止", null);
   next.SetLyricLine("下一句同样保持较长内容测试视觉黑框展开与绝对居中", null);
   UpdateLayout();
   ApplyAdaptiveWidthStep(0.08);
   UpdateLayout();
   double longW = overlayChrome.CurrentAdaptiveVisualWidth;
   double leftAfterLong = Left;
   double widthAfterLong = Width;
   check(IsPureAdaptiveWidthActive &&
    Math.Abs(leftAfterShort - left0) < 0.001 && Math.Abs(widthAfterShort - width0) < 0.001 &&
    Math.Abs(leftAfterLong - left0) < 0.001 && Math.Abs(widthAfterLong - width0) < 0.001 &&
    Math.Abs(persistedWhileShort.Left - left0) < 0.001 && Math.Abs(persistedWhileShort.Width - width0) < 0.001 &&
    !double.IsNaN(shortW) && !double.IsNaN(longW) && shortW < 500 && longW > shortW + 100,
    string.Format("Window: Pure Mode keeps top-level window stationary (0.00 DIP drift) while centered backdrop adapts (shortW={0:0.0}, longW={1:0.0})",
     shortW, longW));

   // Duet split alignment pauses Pure Mode shrinking so left/right duet lyrics stay inside the full-width frame
   current.SetLyricLine("前奏", null);
   next.SetLyricLine("There was something in the air", null);
   displaySettings.DuetAlignmentEnabled = true;
   currentHasDuetAgents = true;
   UpdateLayout();
   ApplyAdaptiveWidthStep(0.08);
   UpdateLayout();
   bool duetPausedAdaptive = !IsPureAdaptiveWidthActive && double.IsNaN(overlayChrome.CurrentAdaptiveVisualWidth);
   displaySettings.DuetAlignmentEnabled = false;
   ApplyAdaptiveWidthStep(0.08);
   UpdateLayout();
   bool duetDisabledResumesAdaptive = IsPureAdaptiveWidthActive && !double.IsNaN(overlayChrome.CurrentAdaptiveVisualWidth) && overlayChrome.CurrentAdaptiveVisualWidth < Width;
   displaySettings.DuetAlignmentEnabled = true;
   currentHasDuetAgents = false;
   ApplyAdaptiveWidthStep(0.08);
   UpdateLayout();
   bool nonDuetResumesAdaptive = IsPureAdaptiveWidthActive && !double.IsNaN(overlayChrome.CurrentAdaptiveVisualWidth) && overlayChrome.CurrentAdaptiveVisualWidth < Width;
   check(duetPausedAdaptive && duetDisabledResumesAdaptive && nonDuetResumesAdaptive,
    string.Format("Window: Duet split alignment pauses Pure Mode shrinking and resumes on non-duet or toggle-off (paused={0}, offResumed={1}, nonDuetResumed={2})",
     duetPausedAdaptive, duetDisabledResumesAdaptive, nonDuetResumesAdaptive));

   // 2-track to 3-track + BackgroundVocals height growth keeps hover toolbar outside bottom edge
   bool resumeTimerAfterThreeTrackCheck = timer.IsEnabled;
   timer.Stop();
   double twoTrackBottom = 0;
   double twoTrackToolbarTop = 0;
   double threeTrackBottom = 0;
   double threeTrackToolbarTop = 0;
   try {
    CloseSettings();
    displaySettings.AdaptiveWidthEnabled = false;
    displaySettings.BackgroundOpacity = 0.0;
    displaySettings.ShowTranslation = false;
    displaySettings.ShowRomanization = false;
    displaySettings.BackgroundVocalsEnabled = false;
    userMaxWidth = LyricsLayoutMetrics.DefaultWidth;
    Width = LyricsLayoutMetrics.DefaultWidth;
    Left = Math.Round(wa.Left + (wa.Width - Width) / 2.0);
    Top = wa.Top + 120;
    ApplyDisplaySettings();
    ApplyTrackLayoutMode(true, false);
    current.BackgroundVocals = "";
    current.SetLyricLine("夢灯籠", null);
    next.SetLyricLine("この声が届く", null);
    third.SetLyricLine("", null);
    UpdateLayout();
    overlayChrome.SetHovered(true);
    Dispatcher.Invoke(new Action(() => { }), System.Windows.Threading.DispatcherPriority.ContextIdle);
    UpdateLayout();
    twoTrackBottom = contentRoot.PointToScreen(new Point(0, contentRoot.ActualHeight)).Y;
    twoTrackToolbarTop = overlayChrome.HoverToolbarSurface.PointToScreen(new Point()).Y;
    displaySettings.ShowTranslation = true;
    displaySettings.ShowRomanization = true;
    displaySettings.BackgroundVocalsEnabled = true;
    ApplyDisplaySettings();
    ApplyTrackLayoutMode(true, true);
    current.BackgroundVocals = "(背景和声测试 Background Vocals)";
    current.SetLyricLine("夢灯籠", null);
    next.SetLyricLine("yumetourou", null);
    third.SetLyricLine("梦灯笼", null);
    UpdateLayout();
    Dispatcher.Invoke(new Action(() => { }), System.Windows.Threading.DispatcherPriority.ContextIdle);
    UpdateLayout();
    threeTrackBottom = contentRoot.PointToScreen(new Point(0, contentRoot.ActualHeight)).Y;
    threeTrackToolbarTop = overlayChrome.HoverToolbarSurface.PointToScreen(new Point()).Y;
    overlayChrome.SetHovered(false);
    current.BackgroundVocals = "";
    displaySettings.ShowTranslation = false;
    displaySettings.ShowRomanization = false;
    ApplyDisplaySettings();
   } finally {
    if (resumeTimerAfterThreeTrackCheck) timer.Start();
   }
   check(twoTrackToolbarTop >= twoTrackBottom - 2 && threeTrackBottom > twoTrackBottom + 15 &&
    threeTrackToolbarTop >= threeTrackBottom - 2,
    string.Format("Window: hover toolbar repositions below grown 3-track + BackgroundVocals overlay without overlapping lyrics (2T bottom={0:0.0}/tb={1:0.0}, 3T bottom={2:0.0}/tb={3:0.0})",
     twoTrackBottom, twoTrackToolbarTop, threeTrackBottom, threeTrackToolbarTop));

   // Vertical orientation auto-disables Pure Mode AdaptiveWidthSwitch and remembers previous horizontal choice on return
   displaySettings.Orientation = LyricsOrientation.Horizontal;
   displaySettings.AdaptiveWidthEnabled = true;
   ApplyDisplaySettings();
   settingsPanel.ApplyAppearance(displaySettings);
   bool horizOnStart = settingsPanel.AdaptiveWidthSwitch.IsEnabled && settingsPanel.AdaptiveWidthSwitch.IsChecked == true;
   settingsPanel.OrientationVerticalButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
   UpdateLayout();
   bool vertFromOn = settingsPanel.AdaptiveWidthSwitch.IsChecked == false && !settingsPanel.AdaptiveWidthSwitch.IsEnabled;
   settingsPanel.OrientationHorizontalButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
   UpdateLayout();
   bool horizRestoredOn = settingsPanel.AdaptiveWidthSwitch.IsEnabled && settingsPanel.AdaptiveWidthSwitch.IsChecked == true;

   settingsPanel.AdaptiveWidthSwitch.IsChecked = false;
   UpdateLayout();
   bool horizOffStart = settingsPanel.AdaptiveWidthSwitch.IsEnabled && settingsPanel.AdaptiveWidthSwitch.IsChecked == false;
   settingsPanel.OrientationVerticalButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
   UpdateLayout();
   bool vertFromOff = settingsPanel.AdaptiveWidthSwitch.IsChecked == false && !settingsPanel.AdaptiveWidthSwitch.IsEnabled;
   settingsPanel.OrientationHorizontalButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
   UpdateLayout();
   bool horizRestoredOff = settingsPanel.AdaptiveWidthSwitch.IsEnabled && settingsPanel.AdaptiveWidthSwitch.IsChecked == false;
   check(horizOnStart && vertFromOn && horizRestoredOn && horizOffStart && vertFromOff && horizRestoredOff,
    "Window: Vertical mode unchecks and disables AdaptiveWidthSwitch and switching back to Horizontal remembers the prior ON/OFF choice");

   // Duet track + DuetAlignmentEnabled auto-disables Pure Mode switch in settings panel and remembers prior ON/OFF choice
   displaySettings.Orientation = LyricsOrientation.Horizontal;
   displaySettings.AdaptiveWidthEnabled = true;
   displaySettings.DuetAlignmentEnabled = true;
   ApplyDisplaySettings();
   settingsPanel.SetDuetTrackActive(false);
   settingsPanel.ApplyAppearance(displaySettings);
   bool duetOnBefore = settingsPanel.AdaptiveWidthSwitch.IsEnabled && settingsPanel.AdaptiveWidthSwitch.IsChecked == true;
   settingsPanel.SetDuetTrackActive(true);
   bool duetDisabledFromOn = !settingsPanel.AdaptiveWidthSwitch.IsEnabled && settingsPanel.AdaptiveWidthSwitch.IsChecked == false;
   settingsPanel.SetDuetTrackActive(false);
   bool duetRestoredOn = settingsPanel.AdaptiveWidthSwitch.IsEnabled && settingsPanel.AdaptiveWidthSwitch.IsChecked == true;
   settingsPanel.AdaptiveWidthSwitch.IsChecked = false;
   bool duetOffBefore = settingsPanel.AdaptiveWidthSwitch.IsEnabled && settingsPanel.AdaptiveWidthSwitch.IsChecked == false;
   settingsPanel.SetDuetTrackActive(true);
   bool duetDisabledFromOff = !settingsPanel.AdaptiveWidthSwitch.IsEnabled && settingsPanel.AdaptiveWidthSwitch.IsChecked == false;
   settingsPanel.SetDuetTrackActive(false);
   bool duetRestoredOff = settingsPanel.AdaptiveWidthSwitch.IsEnabled && settingsPanel.AdaptiveWidthSwitch.IsChecked == false;
   check(duetOnBefore && duetDisabledFromOn && duetRestoredOn && duetOffBefore && duetDisabledFromOff && duetRestoredOff,
    "Window: Duet track unchecks and disables AdaptiveWidthSwitch and remembers prior ON/OFF choice on return");

   // Route B single-window strip mode keeps top-level window stationary during horizontal resize and persists exact visual bounds
   displaySettings.Orientation = LyricsOrientation.Horizontal;
   displaySettings.AdaptiveWidthEnabled = false;
   ApplyDisplaySettings();
   Width = 680;
   userMaxWidth = 680;
   Left = 240;
   UpdateLayout();
   EnterStripMode();
   UpdateLayout();
   double stripWinLeft0 = Left;
   double stripWinWidth0 = Width;
   StartResizeSession(ResizeEdge.Left, new Point(0, 0));
   ApplyResizeDelta(40, 0);
   double leftDuringDrag1 = Left;
   double widthDuringDrag1 = Width;
   double frameW1 = overlayChrome.Frame.Width;
   ApplyResizeDelta(-50, 0);
   double leftDuringDrag2 = Left;
   double widthDuringDrag2 = Width;
   double frameW2 = overlayChrome.Frame.Width;
   FinishResize(true);
   var stripPersisted = ReadPreferencesForPersistence();
   ExitStripMode();
   Width = stripPersisted.Width;
   Left = stripPersisted.Left;
   check(Math.Abs(leftDuringDrag1 - stripWinLeft0) < 0.001 && Math.Abs(widthDuringDrag1 - stripWinWidth0) < 0.001 &&
    Math.Abs(leftDuringDrag2 - stripWinLeft0) < 0.001 && Math.Abs(widthDuringDrag2 - stripWinWidth0) < 0.001 &&
    frameW2 > frameW1 + 80 &&
    Math.Abs(stripPersisted.Width - 730) < 0.5 && Math.Abs(stripPersisted.Left - 190) < 0.5 &&
    !stripModeActive && MaxWidth == LyricsLayoutMetrics.MaximumWidth && tracks.HorizontalAlignment == HorizontalAlignment.Stretch,
    string.Format("Window: Route B strip horizontal resize keeps top-level window stationary and persists exact visual bounds (f1={0:0.0}, f2={1:0.0}, finalW={2:0.0}, finalL={3:0.0})",
     frameW1, frameW2, stripPersisted.Width, stripPersisted.Left));

   // Pure line-synced long lyric timed one-way scroll (head hold -> linear travel -> tail hold, no reverse, secondary stays quiet)
   Width = LyricsLayoutMetrics.MinimumWidth;
   userMaxWidth = Width;
   displaySettings.Orientation = LyricsOrientation.Horizontal;
   displaySettings.LineCountMode = LyricsLineCountMode.Double;
   displaySettings.AdaptiveWidthEnabled = false;
   displaySettings.AnimateLongLines = true;
   displaySettings.ShowTranslation = false;
   displaySettings.ShowRomanization = false;
   displaySettings.FontSize = 36;
   ApplyDisplaySettings();
   ApplyTrackLayoutMode(true, false);
   string longTimedPrimary = string.Concat(System.Linq.Enumerable.Repeat("纯逐行超长歌词按时长单程滚动测试", 3));
   string longTimedSecondary = string.Concat(System.Linq.Enumerable.Repeat("副轨超长预览歌词安静停在句首不乱滚", 3));
   current.SetLyricLine(longTimedPrimary, null);
   current.SetLineTimeWindow(10.0, 15.0);
   next.SetLyricLine(longTimedSecondary, null);
   UpdateLayout();
   double timedMaxShift = Math.Max(0.0, current.Presentation.Overflow + (displaySettings.StrokeEnabled ? 2.0 : 0.0));
   current.SetPlaybackTime(10.2);
   double timedHead = current.CurrentShiftX;
   current.SetPlaybackTime(12.5);
   double timedMid = current.CurrentShiftX;
   current.SetPlaybackTime(14.6);
   double timedTail = current.CurrentShiftX;
   current.SetPlaybackTime(14.9);
   double timedEnd = current.CurrentShiftX;
   bool secondaryQuiet = Math.Abs(next.CurrentShiftX) < 0.001;
   bool timedScrollOk = !SystemParameters.ClientAreaAnimation || (
    current.HasTimedLineScroll && current.NeedsHighRefreshRender &&
    timedMaxShift > 20.0 &&
    Math.Abs(timedHead) < 0.001 &&
    timedMid < -1.0 && timedMid > -timedMaxShift + 1.0 &&
    Math.Abs(timedTail - (-timedMaxShift)) <= 1.0 &&
    Math.Abs(timedEnd - timedTail) <= 0.001);
   current.ClearLineTimeWindow();
   check(timedScrollOk && secondaryQuiet,
    string.Format("Window: timed line-synced long lyric scrolls one-way with head/tail hold and never reverses while secondary stays quiet (max={0:0.0}, head={1:0.0}, mid={2:0.0}, tail={3:0.0}, end={4:0.0}, next={5:0.0})",
     timedMaxShift, timedHead, timedMid, timedTail, timedEnd, next.CurrentShiftX));
  }
 }
 public sealed class TestMediaSource : IMediaSource, IMediaSourceLifecycle {
  public MediaSample Sample = new MediaSample();
  public bool IsPolling { get; private set; }
  public int StartCount { get; private set; }
  public int StopCount { get; private set; }
  public int ResetCount { get; private set; }
  public void StartPolling() { IsPolling = true; StartCount++; }
  public void StopPolling() { IsPolling = false; StopCount++; Sample = new MediaSample(); }
  public void ResetSample() { ResetCount++; Sample = new MediaSample(); }
  public MediaSample Read() { return Sample; }
  public void Dispose() { StopPolling(); }
  public static MediaSample Connected(string title, double position) {
   return new MediaSample { Status = "Connected", TimelineReliable = true, Track = new TrackSnapshot {
    SourceAppId = "AppleMusic.Test", IsAppleMusic = true, Title = title, Artist = "测试数据", PositionSeconds = position,
    DurationSeconds = 180, IsPlaying = true, CapturedAtUtc = DateTime.UtcNow
   } };
  }
 }
}
