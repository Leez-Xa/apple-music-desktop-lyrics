using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.Media.Control;

namespace AMLyrics {
 /// <summary>
 /// Event-driven WinRT SMTC media source for Apple Music with low-frequency fallback refresh and zero child processes.
 /// </summary>
 public sealed class NativeSmtcMediaSource : IMediaSource, IMediaSourceLifecycle, IMediaPlaybackController {
  const int CommandDebounceMs = 250;

  readonly object gate = new object();
  MediaSample latest = new MediaSample();
  DateTime lastCommandAtUtc = DateTime.MinValue;
  SmtcWorker activeWorker;
  bool polling;
  bool disposed;

  public NativeSmtcMediaSource() : this(true) {}

  public NativeSmtcMediaSource(bool startImmediately) {
   if (startImmediately) StartPolling();
  }

  public static bool IsSupported() {
   try {
    return Type.GetType("Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager, Windows.Media.Control, ContentType=WindowsRuntime", false) != null &&
           Type.GetType("Windows.Media.Control.GlobalSystemMediaTransportControlsSession, Windows.Media.Control, ContentType=WindowsRuntime", false) != null;
   } catch {
    return false;
   }
  }

  public bool IsPolling {
   get {
    lock (gate) return polling && !disposed;
   }
  }

  public void StartPolling() {
   lock (gate) {
    if (disposed || polling) return;
    polling = true;
    latest = new MediaSample();
    if (!IsSupported()) {
     latest = new MediaSample { Status = "Error", Message = "当前系统不支持原生 WinRT 媒体控制。" };
     return;
    }
    var worker = new SmtcWorker(this);
    activeWorker = worker;
    worker.Start();
   }
  }

  public void StopPolling() {
   SmtcWorker workerToStop;
   lock (gate) {
    polling = false;
    workerToStop = activeWorker;
    activeWorker = null;
    latest = new MediaSample();
   }
   if (workerToStop != null) workerToStop.Stop();
  }

  public void ResetSample() {
   lock (gate) {
    latest = new MediaSample();
   }
  }

  public MediaSample Read() {
   lock (gate) {
    return latest;
   }
  }

  public bool SendMediaCommand(string command) {
   if (string.IsNullOrWhiteSpace(command)) return false;
   string normalized = command.Trim().ToLowerInvariant();
   if (normalized == "previous") normalized = "prev";
   else if (normalized == "playpause") normalized = "toggle";
   if (normalized != "prev" && normalized != "toggle" && normalized != "next") return false;

   SmtcWorker worker;
   lock (gate) {
    if (disposed || !polling || activeWorker == null) return false;
    if (latest == null || latest.Status != "Connected" || latest.Track == null || !latest.Track.IsAppleMusic) return false;
    if (normalized == "toggle" && !latest.CanPlayPause) return false;
    if (normalized == "prev" && !latest.CanPrevious) return false;
    if (normalized == "next" && !latest.CanNext) return false;
    if (!activeWorker.HasSession()) return false;

    DateTime now = DateTime.UtcNow;
    if ((now - lastCommandAtUtc).TotalMilliseconds < CommandDebounceMs) return false;
    lastCommandAtUtc = now;
    worker = activeWorker;
   }

   return worker.SendCommand(normalized);
  }

  public void Dispose() {
   SmtcWorker workerToStop;
   lock (gate) {
    if (disposed) return;
    disposed = true;
    polling = false;
    workerToStop = activeWorker;
    activeWorker = null;
   }
   if (workerToStop != null) workerToStop.Stop();
  }

  void Publish(SmtcWorker caller, MediaSample sample) {
   lock (gate) {
    if (!disposed && polling && activeWorker == caller && sample != null) {
     latest = sample;
    }
   }
  }

  // Isolates WinRT SMTC types from the outer class so IsSupported() never triggers TypeLoadException.
  sealed class SmtcWorker {
   const int FallbackIntervalMs = 1000;
   const int WinRtAsyncTimeoutMs = 2000;
   const double MetadataRefreshMs = 2000.0;
   const int FlagWake = 1;
   const int FlagPropsDirty = 2;

   readonly NativeSmtcMediaSource owner;
   readonly object sessionGate = new object();
   readonly ManualResetEventSlim wakeEvent = new ManualResetEventSlim(false);
   readonly Thread thread;

   readonly TypedEventHandler<GlobalSystemMediaTransportControlsSessionManager, SessionsChangedEventArgs> sessionsChangedHandler;
   readonly TypedEventHandler<GlobalSystemMediaTransportControlsSession, MediaPropertiesChangedEventArgs> mediaPropsChangedHandler;
   readonly TypedEventHandler<GlobalSystemMediaTransportControlsSession, PlaybackInfoChangedEventArgs> playbackInfoChangedHandler;
   readonly TypedEventHandler<GlobalSystemMediaTransportControlsSession, TimelinePropertiesChangedEventArgs> timelinePropsChangedHandler;

   GlobalSystemMediaTransportControlsSessionManager manager;
   GlobalSystemMediaTransportControlsSession subscribedSession;
   GlobalSystemMediaTransportControlsSession currentSession;
   GlobalSystemMediaTransportControlsSessionMediaProperties cachedProperties;
   string cachedSource = "";
   string previousTrackSig = "";
   DateTime metadataReadAt = DateTime.MinValue;
   double previousPosition;
   double previousDuration;

   int pendingFlags;
   int stopRequested;

   public SmtcWorker(NativeSmtcMediaSource owner) {
    this.owner = owner;
    sessionsChangedHandler = OnSessionsChanged;
    mediaPropsChangedHandler = OnMediaPropertiesChanged;
    playbackInfoChangedHandler = OnPlaybackInfoChanged;
    timelinePropsChangedHandler = OnTimelinePropertiesChanged;
    thread = new Thread(WorkerLoop) {
     IsBackground = true,
     Name = "AMNativeSmtc"
    };
    thread.SetApartmentState(ApartmentState.MTA);
   }

   public void Start() {
    thread.Start();
   }

   public void Stop() {
    if (Interlocked.Exchange(ref stopRequested, 1) != 0) return;
    SignalWake(FlagWake);
    bool joined = true;
    if (thread.IsAlive && Thread.CurrentThread != thread) {
     joined = thread.Join(2500);
    }
    if (joined) {
     wakeEvent.Dispose();
    }
   }

   public bool HasSession() {
    lock (sessionGate) {
     return currentSession != null;
    }
   }

   public bool SendCommand(string normalized) {
    GlobalSystemMediaTransportControlsSession session;
    lock (sessionGate) {
     session = currentSession;
    }
    if (session == null || Interlocked.CompareExchange(ref stopRequested, 0, 0) != 0) return false;

    try {
     IAsyncOperation<bool> op;
     if (normalized == "toggle") op = session.TryTogglePlayPauseAsync();
     else if (normalized == "prev") op = session.TrySkipPreviousAsync();
     else if (normalized == "next") op = session.TrySkipNextAsync();
     else return false;

     bool invoked = AwaitWinRt(op, WinRtAsyncTimeoutMs);
     if (invoked) {
      SignalWake((normalized == "prev" || normalized == "next") ? (FlagWake | FlagPropsDirty) : FlagWake);
     }
     return invoked;
    } catch {
     return false;
    }
   }

   void OnSessionsChanged(GlobalSystemMediaTransportControlsSessionManager sender, SessionsChangedEventArgs args) {
    if (Interlocked.CompareExchange(ref stopRequested, 0, 0) != 0) return;
    SignalWake(FlagWake | FlagPropsDirty);
   }

   void OnMediaPropertiesChanged(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args) {
    if (Interlocked.CompareExchange(ref stopRequested, 0, 0) != 0) return;
    SignalWake(FlagWake | FlagPropsDirty);
   }

   void OnPlaybackInfoChanged(GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs args) {
    if (Interlocked.CompareExchange(ref stopRequested, 0, 0) != 0) return;
    SignalWake(FlagWake);
   }

   void OnTimelinePropertiesChanged(GlobalSystemMediaTransportControlsSession sender, TimelinePropertiesChangedEventArgs args) {
    if (Interlocked.CompareExchange(ref stopRequested, 0, 0) != 0) return;
    SignalWake(FlagWake);
   }

   void SignalWake(int flag) {
    AddPendingFlag(flag);
    try {
     wakeEvent.Set();
    } catch (ObjectDisposedException) {
    }
   }

   void AddPendingFlag(int flag) {
    while (true) {
     int current = Interlocked.CompareExchange(ref pendingFlags, 0, 0);
     int updated = current | flag;
     if (updated == current) return;
     if (Interlocked.CompareExchange(ref pendingFlags, updated, current) == current) return;
    }
   }

   void WorkerLoop() {
    try {
     while (Interlocked.CompareExchange(ref stopRequested, 0, 0) == 0) {
      wakeEvent.Reset();
      int flags = Interlocked.Exchange(ref pendingFlags, 0);
      RefreshOnce(flags);

      if (Interlocked.CompareExchange(ref stopRequested, 0, 0) != 0) break;
      if (Interlocked.CompareExchange(ref pendingFlags, 0, 0) != 0) continue;

      try {
       wakeEvent.Wait(FallbackIntervalMs);
      } catch (ObjectDisposedException) {
       break;
      }
     }
    } finally {
     DetachSession();
     DetachManager();
    }
   }

   void RefreshOnce(int flags) {
    if (Interlocked.CompareExchange(ref stopRequested, 0, 0) != 0) return;

    try {
     if (manager == null) {
      var requested = AwaitWinRt(GlobalSystemMediaTransportControlsSessionManager.RequestAsync(), WinRtAsyncTimeoutMs);
      if (requested == null) {
       owner.Publish(this, new MediaSample { Status = "Error", Message = "无法获取系统媒体会话管理器。" });
       return;
      }
      manager = requested;
      try {
       manager.SessionsChanged += sessionsChangedHandler;
      } catch {
      }
     }

     IReadOnlyList<GlobalSystemMediaTransportControlsSession> sessions = manager.GetSessions();
     GlobalSystemMediaTransportControlsSession session = SelectAppleMusicSession(sessions);
     if (session == null) {
      DetachSession();
      ClearCachedTrackState();
      owner.Publish(this, new MediaSample {
       Status = "Waiting",
       Message = "等待 Apple Music",
       CanPlayPause = false,
       CanPrevious = false,
       CanNext = false
      });
      return;
     }

     bool sessionChanged = !object.Equals(subscribedSession, session);
     if (sessionChanged) {
      AttachSession(session);
      cachedProperties = null;
     }

     MediaSample sample;
     try {
      sample = ReadSessionSample(session, (flags & FlagPropsDirty) != 0 || sessionChanged);
     } catch (Exception ex) {
      // If the selected session just exited mid-read, re-check manager sessions before surfacing an error.
      if (TryRecoverFromSessionReadFailure(session)) return;
      throw new InvalidOperationException(ex.Message, ex);
     }

     owner.Publish(this, sample);
    } catch (Exception ex) {
     DetachSession();
     DetachManager();
     ClearCachedTrackState();
     owner.Publish(this, new MediaSample {
      Status = "Error",
      Message = ex.Message
     });
    }
   }

   bool TryRecoverFromSessionReadFailure(GlobalSystemMediaTransportControlsSession failedSession) {
    if (manager == null) return false;
    try {
     IReadOnlyList<GlobalSystemMediaTransportControlsSession> sessions = manager.GetSessions();
     GlobalSystemMediaTransportControlsSession nextSession = SelectAppleMusicSession(sessions);
     if (nextSession == null) {
      DetachSession();
      ClearCachedTrackState();
      owner.Publish(this, new MediaSample {
       Status = "Waiting",
       Message = "等待 Apple Music",
       CanPlayPause = false,
       CanPrevious = false,
       CanNext = false
      });
      return true;
     }
     if (!object.Equals(nextSession, failedSession)) {
      AttachSession(nextSession);
      cachedProperties = null;
      owner.Publish(this, ReadSessionSample(nextSession, true));
      return true;
     }
    } catch {
    }
    return false;
   }

   MediaSample ReadSessionSample(GlobalSystemMediaTransportControlsSession session, bool forceMetadata) {
    GlobalSystemMediaTransportControlsSessionTimelineProperties earlyTimeline = session.GetTimelineProperties();
    string source = session.SourceAppUserModelId ?? "";
    double earlyPos = earlyTimeline != null ? earlyTimeline.Position.TotalSeconds : 0.0;
    double earlyDur = earlyTimeline != null ? earlyTimeline.EndTime.TotalSeconds : 0.0;
    bool newTrackBoundary = earlyPos < 0.5 && previousPosition > 2.0;
    bool durationChanged = Math.Abs(earlyDur - previousDuration) > 0.5;

    if (forceMetadata ||
        cachedProperties == null ||
        !string.Equals(cachedSource, source, StringComparison.Ordinal) ||
        newTrackBoundary ||
        durationChanged ||
        (DateTime.UtcNow - metadataReadAt).TotalMilliseconds >= MetadataRefreshMs) {
     cachedProperties = AwaitWinRt(session.TryGetMediaPropertiesAsync(), WinRtAsyncTimeoutMs);
     cachedSource = source;
     metadataReadAt = DateTime.UtcNow;
    }

    GlobalSystemMediaTransportControlsSessionMediaProperties properties = cachedProperties;
    string title = properties != null ? (properties.Title ?? "") : "";
    string artist = properties != null ? (properties.Artist ?? "") : "";
    string album = properties != null ? (properties.AlbumTitle ?? "") : "";
    string trackSig = title + "\0" + artist;

    GlobalSystemMediaTransportControlsSessionPlaybackInfo playback = session.GetPlaybackInfo();
    GlobalSystemMediaTransportControlsSessionTimelineProperties timeline = session.GetTimelineProperties();
    if (!string.IsNullOrEmpty(previousTrackSig) && !string.Equals(trackSig, previousTrackSig, StringComparison.Ordinal)) {
     timeline = session.GetTimelineProperties();
    }
    previousTrackSig = trackSig;

    DateTimeOffset now = DateTimeOffset.UtcNow;
    DateTimeOffset lastUpdated = timeline != null ? timeline.LastUpdatedTime : DateTimeOffset.MinValue;
    double age = (now - lastUpdated).TotalSeconds;
    double duration = timeline != null ? timeline.EndTime.TotalSeconds : 0.0;
    double rawPosition = timeline != null ? timeline.Position.TotalSeconds : 0.0;
    previousPosition = rawPosition;
    previousDuration = duration;

    string playbackStatusText = playback != null ? playback.PlaybackStatus.ToString() : "";
    bool playing = playback != null && playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
    GlobalSystemMediaTransportControlsSessionPlaybackControls controls = playback != null ? playback.Controls : null;
    bool canPlayPause = controls != null && (controls.IsPlayPauseToggleEnabled || controls.IsPlayEnabled || controls.IsPauseEnabled);
    bool canPrevious = controls != null && controls.IsPreviousEnabled;
    bool canNext = controls != null && controls.IsNextEnabled;

    double rate = 1.0;
    if (playback != null && playback.PlaybackRate.HasValue) {
     double r = playback.PlaybackRate.Value;
     if (!double.IsNaN(r) && !double.IsInfinity(r)) rate = r;
    }

    bool reliable = duration > 0.0 &&
                    rawPosition >= 0.0 &&
                    rawPosition <= (duration + 1.0) &&
                    age >= -1.0 &&
                    lastUpdated.Year > 2000;

    double position = ComputePlaybackPosition(rawPosition, duration, age, playing, rate, reliable);
    DateTime capturedAtUtc = now.UtcDateTime;
    DateTime timelineUpdatedUtc = (lastUpdated == DateTimeOffset.MinValue || lastUpdated.Year <= 1) ? DateTime.MinValue : lastUpdated.UtcDateTime;

    var sample = new MediaSample {
     Status = "Connected",
     Message = "",
     TimelineReliable = reliable,
     PlaybackStatus = playbackStatusText,
     CanPlayPause = canPlayPause,
     CanPrevious = canPrevious,
     CanNext = canNext,
     ReceivedAtUtc = capturedAtUtc,
     TimelineUpdatedUtc = timelineUpdatedUtc,
     RawPositionSeconds = rawPosition,
     Track = new TrackSnapshot {
      Title = title,
      Artist = artist,
      Album = album,
      SourceAppId = source,
      PositionSeconds = position,
      DurationSeconds = duration,
      PlaybackRate = rate,
      CapturedAtUtc = capturedAtUtc,
      IsPlaying = playing,
      IsAppleMusic = source.IndexOf("AppleMusic", StringComparison.OrdinalIgnoreCase) >= 0
     }
    };

    if (!sample.Track.IsAppleMusic || string.IsNullOrWhiteSpace(sample.Track.Title)) {
     sample.Track = null;
     sample.Status = "Waiting";
     sample.Message = "等待 Apple Music 播放歌曲";
     sample.PlaybackStatus = "";
     sample.CanPlayPause = false;
     sample.CanPrevious = false;
     sample.CanNext = false;
     sample.TimelineReliable = false;
    }

    return sample;
   }

   static GlobalSystemMediaTransportControlsSession SelectAppleMusicSession(IReadOnlyList<GlobalSystemMediaTransportControlsSession> sessions) {
    if (sessions == null || sessions.Count == 0) return null;
    GlobalSystemMediaTransportControlsSession firstApple = null;
    for (int i = 0; i < sessions.Count; i++) {
     GlobalSystemMediaTransportControlsSession candidate = sessions[i];
     if (candidate == null) continue;
     string appId = candidate.SourceAppUserModelId ?? "";
     if (appId.IndexOf("AppleMusic", StringComparison.OrdinalIgnoreCase) < 0) continue;
     if (firstApple == null) firstApple = candidate;
     try {
      GlobalSystemMediaTransportControlsSessionPlaybackInfo info = candidate.GetPlaybackInfo();
      if (info != null && info.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing) {
       return candidate;
      }
     } catch {
     }
    }
    return firstApple;
   }

   static double ComputePlaybackPosition(double position, double duration, double age, bool playing, double rate, bool reliable) {
    if (playing && reliable) position += Math.Max(0.0, age) * rate;
    return Math.Max(0.0, Math.Min(duration, position));
   }

   // Uses WinRT IAsyncOperation.Completed instead of .AsTask() because csc.exe compiles against Windows.Foundation.winmd without SDK Windows.winmd.
   static T AwaitWinRt<T>(IAsyncOperation<T> operation, int timeoutMs) {
    if (operation == null) throw new ArgumentNullException("operation");
    var tcs = new TaskCompletionSource<T>();
    operation.Completed = delegate(IAsyncOperation<T> asyncInfo, AsyncStatus asyncStatus) {
     try {
      if (asyncStatus == AsyncStatus.Completed) {
       tcs.TrySetResult(asyncInfo.GetResults());
      } else if (asyncStatus == AsyncStatus.Canceled) {
       tcs.TrySetCanceled();
      } else {
       Exception err = asyncInfo.ErrorCode;
       tcs.TrySetException(err ?? new InvalidOperationException("Windows media async operation failed: " + asyncStatus));
      }
     } catch (Exception ex) {
      tcs.TrySetException(ex);
     }
    };
    if (!tcs.Task.Wait(timeoutMs)) {
     try { operation.Cancel(); } catch {}
     throw new TimeoutException("Windows media request timed out.");
    }
    return tcs.Task.GetAwaiter().GetResult();
   }

   void AttachSession(GlobalSystemMediaTransportControlsSession session) {
    DetachSession();
    subscribedSession = session;
    lock (sessionGate) {
     currentSession = session;
    }
    if (session != null) {
     try { session.MediaPropertiesChanged += mediaPropsChangedHandler; } catch {}
     try { session.PlaybackInfoChanged += playbackInfoChangedHandler; } catch {}
     try { session.TimelinePropertiesChanged += timelinePropsChangedHandler; } catch {}
    }
   }

   void DetachSession() {
    GlobalSystemMediaTransportControlsSession session = subscribedSession;
    subscribedSession = null;
    lock (sessionGate) {
     currentSession = null;
    }
    if (session != null) {
     try { session.MediaPropertiesChanged -= mediaPropsChangedHandler; } catch {}
     try { session.PlaybackInfoChanged -= playbackInfoChangedHandler; } catch {}
     try { session.TimelinePropertiesChanged -= timelinePropsChangedHandler; } catch {}
    }
   }

   void DetachManager() {
    GlobalSystemMediaTransportControlsSessionManager current = manager;
    manager = null;
    if (current != null) {
     try { current.SessionsChanged -= sessionsChangedHandler; } catch {}
    }
   }

   void ClearCachedTrackState() {
    cachedProperties = null;
    cachedSource = "";
    previousTrackSig = "";
    metadataReadAt = DateTime.MinValue;
    previousPosition = 0.0;
    previousDuration = 0.0;
   }
  }
 }
}
