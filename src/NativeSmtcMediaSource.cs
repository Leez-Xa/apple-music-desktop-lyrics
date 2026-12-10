using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.Media.Control;

namespace AMLyrics {
 /// <summary>
 /// Single-threaded WinRT SMTC media source for Apple Music with serialized polling/commands and zero child processes.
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

  static class WinRtAsTaskBridge {
   static readonly MethodInfo OpenAsTaskMethod = ResolveAsTaskMethod();

   static MethodInfo ResolveAsTaskMethod() {
    try {
     MethodInfo[] methods = typeof(WindowsRuntimeSystemExtensions).GetMethods(BindingFlags.Public | BindingFlags.Static);
     for (int i = 0; i < methods.Length; i++) {
      MethodInfo m = methods[i];
      if (!string.Equals(m.Name, "AsTask", StringComparison.Ordinal) || !m.IsGenericMethodDefinition) continue;
      if (m.GetGenericArguments().Length != 1) continue;
      ParameterInfo[] ps = m.GetParameters();
      if (ps.Length != 1) continue;
      if (ps[0].ParameterType.IsGenericType && ps[0].ParameterType.Name == "IAsyncOperation`1") {
       return m;
      }
     }
    } catch {
    }
    return null;
   }

   internal static class Cache<T> {
    static readonly Func<IAsyncOperation<T>, Task<T>> Invoker = BuildInvoker();

    static Func<IAsyncOperation<T>, Task<T>> BuildInvoker() {
     if (OpenAsTaskMethod == null) return null;
     try {
      MethodInfo closed = OpenAsTaskMethod.MakeGenericMethod(typeof(T));
      return (Func<IAsyncOperation<T>, Task<T>>)Delegate.CreateDelegate(typeof(Func<IAsyncOperation<T>, Task<T>>), closed);
     } catch {
      return null;
     }
    }

    public static Task<T> AsTask(IAsyncOperation<T> operation) {
     if (Invoker != null) return Invoker(operation);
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
     return tcs.Task;
    }
   }
  }

  // Isolates WinRT SMTC types from the outer class so IsSupported() never triggers TypeLoadException.
  // All WinRT calls (polling + playback commands) are serialized on a single MTA worker thread with no WinRT event subscriptions,
  // avoiding cross-thread COM/callback reentrancy bugs in Windows.Media.MediaControl.dll.
  sealed class SmtcWorker {
   const int PollIntervalMs = 200;
   const int WinRtAsyncTimeoutMs = 2000;
   const int RcwCleanupPollInterval = 300;
   const double MetadataRefreshMs = 500.0;

   sealed class PendingCommand {
    public readonly string Command;
    public readonly TaskCompletionSource<bool> Completion = new TaskCompletionSource<bool>();

    public PendingCommand(string command) {
     Command = command;
    }
   }

   readonly NativeSmtcMediaSource owner;
   readonly object commandGate = new object();
   readonly Queue<PendingCommand> commandQueue = new Queue<PendingCommand>();
   readonly ManualResetEventSlim wakeEvent = new ManualResetEventSlim(false);
   readonly Thread thread;

   GlobalSystemMediaTransportControlsSessionManager manager;
   string cachedTitle = "";
   string cachedArtist = "";
   string cachedAlbum = "";
   bool hasCachedProperties;
   string cachedSource = "";
   string previousTrackSig = "";
   DateTime metadataReadAt = DateTime.MinValue;
   double previousPosition;
   double previousDuration;
   int pollCount;
   bool trackChangedThisPoll;

   int hasActiveSession;
   int stopRequested;

   public SmtcWorker(NativeSmtcMediaSource owner) {
    this.owner = owner;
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
    DrainPendingCommandsAsFailed();
    SignalWake();
    bool joined = true;
    if (thread.IsAlive && Thread.CurrentThread != thread) {
     joined = thread.Join(2500);
    }
    if (joined) {
     wakeEvent.Dispose();
    }
   }

   public bool HasSession() {
    return Interlocked.CompareExchange(ref hasActiveSession, 0, 0) != 0;
   }

   public bool SendCommand(string normalized) {
    if (Interlocked.CompareExchange(ref stopRequested, 0, 0) != 0) return false;
    var pending = new PendingCommand(normalized);
    lock (commandGate) {
     if (Interlocked.CompareExchange(ref stopRequested, 0, 0) != 0) return false;
     commandQueue.Enqueue(pending);
    }
    SignalWake();
    try {
     if (pending.Completion.Task.Wait(WinRtAsyncTimeoutMs + 500)) {
      return pending.Completion.Task.Result;
     }
    } catch {
    }
    return false;
   }

   void SignalWake() {
    try {
     wakeEvent.Set();
    } catch (ObjectDisposedException) {
    }
   }

   void DrainPendingCommandsAsFailed() {
    List<PendingCommand> drained = null;
    lock (commandGate) {
     if (commandQueue.Count > 0) {
      drained = new List<PendingCommand>(commandQueue.Count);
      while (commandQueue.Count > 0) drained.Add(commandQueue.Dequeue());
     }
    }
    if (drained != null) {
     for (int i = 0; i < drained.Count; i++) {
      drained[i].Completion.TrySetResult(false);
     }
    }
   }

   bool HasPendingCommands() {
    lock (commandGate) {
     return commandQueue.Count > 0;
    }
   }

   PendingCommand TryDequeueCommand() {
    lock (commandGate) {
     return commandQueue.Count > 0 ? commandQueue.Dequeue() : null;
    }
   }

   void WorkerLoop() {
    try {
     while (Interlocked.CompareExchange(ref stopRequested, 0, 0) == 0) {
      wakeEvent.Reset();
      RefreshOnce();
      MaybeCollectWinRtRcws();

      if (Interlocked.CompareExchange(ref stopRequested, 0, 0) != 0) break;
      if (HasPendingCommands()) continue;

      try {
       wakeEvent.Wait(PollIntervalMs);
      } catch (ObjectDisposedException) {
       break;
      }
     }
    } finally {
     Interlocked.Exchange(ref hasActiveSession, 0);
     DrainPendingCommandsAsFailed();
     manager = null;
     ClearCachedTrackState();
    }
   }

   void RefreshOnce() {
    if (Interlocked.CompareExchange(ref stopRequested, 0, 0) != 0) return;

    try {
     if (manager == null) {
      var requested = AwaitWinRt(GlobalSystemMediaTransportControlsSessionManager.RequestAsync(), WinRtAsyncTimeoutMs);
      if (requested == null) {
       Interlocked.Exchange(ref hasActiveSession, 0);
       DrainPendingCommandsAsFailed();
       owner.Publish(this, new MediaSample { Status = "Error", Message = "无法获取系统媒体会话管理器。" });
       return;
      }
      manager = requested;
     }

     IReadOnlyList<GlobalSystemMediaTransportControlsSession> sessions = manager.GetSessions();
     GlobalSystemMediaTransportControlsSession session = SelectAppleMusicSession(sessions);
     if (session == null) {
      Interlocked.Exchange(ref hasActiveSession, 0);
      DrainPendingCommandsAsFailed();
      if (!string.IsNullOrEmpty(previousTrackSig)) trackChangedThisPoll = true;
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

     Interlocked.Exchange(ref hasActiveSession, 1);

     bool forceMetadata = false;
     int drainedCommands = 0;
     while (drainedCommands < 8 && Interlocked.CompareExchange(ref stopRequested, 0, 0) == 0) {
      PendingCommand pending = TryDequeueCommand();
      if (pending == null) break;
      drainedCommands++;
      bool invoked = InvokeSessionCommand(session, pending.Command);
      pending.Completion.TrySetResult(invoked);
      if (invoked && (pending.Command == "prev" || pending.Command == "next")) {
       ClearCachedProperties();
       forceMetadata = true;
      }
     }

     MediaSample sample;
     try {
      sample = ReadSessionSample(session, forceMetadata);
     } catch (Exception ex) {
      if (TryRecoverFromSessionReadFailure(session)) return;
      throw new InvalidOperationException(ex.Message, ex);
     }

     owner.Publish(this, sample);
    } catch (Exception ex) {
     Interlocked.Exchange(ref hasActiveSession, 0);
     DrainPendingCommandsAsFailed();
     manager = null;
     if (!string.IsNullOrEmpty(previousTrackSig)) trackChangedThisPoll = true;
     ClearCachedTrackState();
     owner.Publish(this, new MediaSample {
      Status = "Error",
      Message = ex.Message
     });
    }
   }

   bool InvokeSessionCommand(GlobalSystemMediaTransportControlsSession session, string normalized) {
    if (session == null || Interlocked.CompareExchange(ref stopRequested, 0, 0) != 0) return false;
    try {
     IAsyncOperation<bool> op;
     if (normalized == "toggle") op = session.TryTogglePlayPauseAsync();
     else if (normalized == "prev") op = session.TrySkipPreviousAsync();
     else if (normalized == "next") op = session.TrySkipNextAsync();
     else return false;
     return AwaitWinRt(op, WinRtAsyncTimeoutMs);
    } catch {
     return false;
    }
   }

   bool TryRecoverFromSessionReadFailure(GlobalSystemMediaTransportControlsSession failedSession) {
    if (manager == null) return false;
    try {
     IReadOnlyList<GlobalSystemMediaTransportControlsSession> sessions = manager.GetSessions();
     GlobalSystemMediaTransportControlsSession nextSession = SelectAppleMusicSession(sessions);
     if (nextSession == null) {
      Interlocked.Exchange(ref hasActiveSession, 0);
      if (!string.IsNullOrEmpty(previousTrackSig)) trackChangedThisPoll = true;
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
      ClearCachedProperties();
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
        !hasCachedProperties ||
        !string.Equals(cachedSource, source, StringComparison.Ordinal) ||
        newTrackBoundary ||
        durationChanged ||
        (DateTime.UtcNow - metadataReadAt).TotalMilliseconds >= MetadataRefreshMs) {
     GlobalSystemMediaTransportControlsSessionMediaProperties properties = AwaitWinRt(session.TryGetMediaPropertiesAsync(), WinRtAsyncTimeoutMs);
     if (properties != null) {
      cachedTitle = properties.Title ?? "";
      cachedArtist = properties.Artist ?? "";
      cachedAlbum = properties.AlbumTitle ?? "";
      hasCachedProperties = true;
     } else {
      ClearCachedProperties();
     }
     cachedSource = source;
     metadataReadAt = DateTime.UtcNow;
    }

    string title = cachedTitle;
    string artist = cachedArtist;
    string album = cachedAlbum;
    string trackSig = title + "\0" + artist;

    GlobalSystemMediaTransportControlsSessionPlaybackInfo playback = session.GetPlaybackInfo();
    bool trackChanged = !string.IsNullOrEmpty(previousTrackSig) && !string.Equals(trackSig, previousTrackSig, StringComparison.Ordinal);
    if (trackChanged) trackChangedThisPoll = true;
    GlobalSystemMediaTransportControlsSessionTimelineProperties timeline = trackChanged
     ? session.GetTimelineProperties()
     : earlyTimeline;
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

   static T AwaitWinRt<T>(IAsyncOperation<T> operation, int timeoutMs) {
    if (operation == null) throw new ArgumentNullException("operation");
    Task<T> task = WinRtAsTaskBridge.Cache<T>.AsTask(operation);
    if (!task.Wait(timeoutMs)) {
     try { operation.Cancel(); } catch {}
     throw new TimeoutException("Windows media request timed out.");
    }
    return task.GetAwaiter().GetResult();
   }

   void MaybeCollectWinRtRcws() {
    pollCount++;
    bool shouldCollect = trackChangedThisPoll || pollCount >= RcwCleanupPollInterval;
    trackChangedThisPoll = false;
    if (!shouldCollect) return;
    pollCount = 0;
    GC.Collect(1, GCCollectionMode.Optimized, false);
   }

   void ClearCachedProperties() {
    cachedTitle = "";
    cachedArtist = "";
    cachedAlbum = "";
    hasCachedProperties = false;
   }

   void ClearCachedTrackState() {
    ClearCachedProperties();
    cachedSource = "";
    previousTrackSig = "";
    metadataReadAt = DateTime.MinValue;
    previousPosition = 0.0;
    previousDuration = 0.0;
   }
  }
 }
}
