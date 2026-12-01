using System;
using System.Diagnostics;

namespace AMLyrics {
 public sealed class PlaybackClock {
  const double StaleTrackSwitchPositionThreshold = 3.0;
  const double PauseJumpThreshold = 0.35;
  const double HardReanchorErrorSeconds = 1.0;
  const double DriftDeadbandSeconds = 0.12;
  const double SustainedReanchorErrorSeconds = 0.60;
  const int DriftStreakThreshold = 3;
  const double MaxSlewStepSeconds = 0.06;

  readonly Func<double> monotonicSeconds;
  string lastTrackKey = "";
  DateTime lastTimelineUpdatedUtc = DateTime.MinValue;
  double anchorPosition;
  double anchorMono;
  double playbackRate = 1.0;
  double durationSeconds;
  bool isPlaying;
  bool hasAnchor;
  double lastSeekMono = double.NegativeInfinity;
  int driftStreak;
  int driftSign;

  public PlaybackClock() : this(DefaultMonotonicSeconds) {}

  public PlaybackClock(Func<double> monotonicSecondsProvider) {
   monotonicSeconds = monotonicSecondsProvider ?? DefaultMonotonicSeconds;
  }

  static double DefaultMonotonicSeconds() {
   return Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
  }

  double SafeMonotonicSeconds() {
   double value = monotonicSeconds();
   return (double.IsNaN(value) || double.IsInfinity(value)) ? 0.0 : value;
  }

  public void Reset() {
   lastTrackKey = "";
   lastTimelineUpdatedUtc = DateTime.MinValue;
   anchorPosition = 0.0;
   anchorMono = 0.0;
   playbackRate = 1.0;
   durationSeconds = 0.0;
   isPlaying = false;
   hasAnchor = false;
   lastSeekMono = double.NegativeInfinity;
   driftStreak = 0;
   driftSign = 0;
  }

  public double UpdateAndRead(MediaSample sample, DateTime utcNow) {
   double monoNow = SafeMonotonicSeconds();
   if (sample == null || sample.Track == null) {
    Reset();
    return 0.0;
   }

   TrackSnapshot track = sample.Track;
   string trackKey = track.Key ?? "";

   if (!sample.TimelineReliable || !PlaybackMath.IsFresh(sample, utcNow)) {
    if (hasAnchor && string.Equals(trackKey, lastTrackKey, StringComparison.Ordinal)) {
     if (isPlaying) {
      anchorPosition = ComputePredicted(monoNow);
      anchorMono = monoNow;
      isPlaying = false;
     }
     return anchorPosition;
    }
    return 0.0;
   }

   double duration = (track.DurationSeconds > 0 && !double.IsNaN(track.DurationSeconds) && !double.IsInfinity(track.DurationSeconds))
    ? track.DurationSeconds
    : 0.0;
   double rate = (track.PlaybackRate > 0 && !double.IsNaN(track.PlaybackRate) && !double.IsInfinity(track.PlaybackRate))
    ? track.PlaybackRate
    : 1.0;
   double reported = PlaybackMath.Position(sample, utcNow);
   DateTime timelineUtc = sample.TimelineUpdatedUtc;

   // Track change or first valid sample
   if (!hasAnchor || !string.Equals(trackKey, lastTrackKey, StringComparison.Ordinal)) {
    bool hadPreviousTrack = !string.IsNullOrEmpty(lastTrackKey);
    DateTime prevTrackTimeline = hadPreviousTrack ? lastTimelineUpdatedUtc : DateTime.MinValue;
    bool staleTrackSwitch = hadPreviousTrack &&
                            track.PositionSeconds > StaleTrackSwitchPositionThreshold &&
                            timelineUtc != DateTime.MinValue &&
                            timelineUtc == prevTrackTimeline;

    lastTrackKey = trackKey;
    durationSeconds = duration;
    playbackRate = rate;
    isPlaying = track.IsPlaying;
    driftStreak = 0;
    driftSign = 0;
    hasAnchor = true;
    anchorMono = monoNow;
    lastTimelineUpdatedUtc = timelineUtc;
    anchorPosition = staleTrackSwitch ? 0.0 : ClampPosition(reported, duration);
    return anchorPosition;
   }

   durationSeconds = duration;
   playbackRate = rate;

   // Playing -> Paused transition
   if (isPlaying && !track.IsPlaying) {
    double predicted = ComputePredicted(monoNow);
    double frozen = Math.Abs(reported - predicted) > PauseJumpThreshold
     ? ClampPosition(reported, duration)
     : ClampPosition(predicted, duration);
    anchorPosition = frozen;
    anchorMono = monoNow;
    isPlaying = false;
    driftStreak = 0;
    driftSign = 0;
    lastTimelineUpdatedUtc = timelineUtc;
    return anchorPosition;
   }

   // Continuously Paused
   if (!isPlaying && !track.IsPlaying) {
    bool pausedTimelineChanged = (timelineUtc == DateTime.MinValue) || (timelineUtc != lastTimelineUpdatedUtc);
    if (pausedTimelineChanged) {
     if (Math.Abs(reported - anchorPosition) >= HardReanchorErrorSeconds) {
      lastSeekMono = monoNow;
     }
     anchorPosition = ClampPosition(reported, duration);
     anchorMono = monoNow;
     lastTimelineUpdatedUtc = timelineUtc;
    }
    return anchorPosition;
   }

   // Paused -> Playing transition
   if (!isPlaying && track.IsPlaying) {
    if (Math.Abs(reported - anchorPosition) >= HardReanchorErrorSeconds) {
     lastSeekMono = monoNow;
    }
    anchorPosition = ClampPosition(reported, duration);
    anchorMono = monoNow;
    isPlaying = true;
    driftStreak = 0;
    driftSign = 0;
    lastTimelineUpdatedUtc = timelineUtc;
    return anchorPosition;
   }

   // Continuously Playing on the same track
   double predictedPos = ComputePredicted(monoNow);
   bool timelineChanged = (timelineUtc == DateTime.MinValue) || (timelineUtc != lastTimelineUpdatedUtc);
   if (!timelineChanged) {
    return predictedPos;
   }

   lastTimelineUpdatedUtc = timelineUtc;
   double error = reported - predictedPos;
   double absError = Math.Abs(error);

   // Windows Apple Music SMTC publishes integer-floored RawPositionSeconds on a ~1.026s cadence.
   // As long as predictedPos at TimelineUpdatedUtc falls inside [raw - 0.08, raw + 1.05],
   // floor(predicted) still matches raw — do NOT slew backward into the integer-floor trough.
   bool integerQuantizedRaw = timelineUtc != DateTime.MinValue &&
    sample.RawPositionSeconds >= 0.0 &&
    Math.Abs(sample.RawPositionSeconds - Math.Round(sample.RawPositionSeconds)) < 0.001 &&
    Math.Abs(track.PositionSeconds - sample.RawPositionSeconds) > 0.0005;
   if (integerQuantizedRaw) {
    double ageAtRead = Math.Max(0.0, Math.Min(3.0, (utcNow - timelineUtc).TotalSeconds));
    double predictedAtTimeline = predictedPos - ageAtRead * rate;
    if (error < 0.0 &&
        predictedAtTimeline >= sample.RawPositionSeconds - 0.08 &&
        predictedAtTimeline <= sample.RawPositionSeconds + 1.05) {
     driftStreak = 0;
     driftSign = 0;
     return predictedPos;
    }
    if (error > 0.0 && predictedAtTimeline < sample.RawPositionSeconds - 0.08) {
     // Lower bound violated (e.g. +2s boundary tick): real audio is at least raw, snap forward cleanly.
     if (absError >= HardReanchorErrorSeconds) {
      lastSeekMono = monoNow;
     }
     driftStreak = 0;
     driftSign = 0;
     anchorPosition = ClampPosition(reported, duration);
     anchorMono = monoNow;
     return anchorPosition;
    }
   }

   if (absError >= HardReanchorErrorSeconds) {
    lastSeekMono = monoNow;
    driftStreak = 0;
    driftSign = 0;
    anchorPosition = ClampPosition(reported, duration);
    anchorMono = monoNow;
    return anchorPosition;
   }

   if (absError >= DriftDeadbandSeconds) {
    int sign = error > 0.0 ? 1 : -1;
    if (sign == driftSign) {
     driftStreak++;
    } else {
     driftSign = sign;
     driftStreak = 1;
    }

    if (driftStreak >= DriftStreakThreshold) {
     if (absError >= SustainedReanchorErrorSeconds) {
      lastSeekMono = monoNow;
      driftStreak = 0;
      driftSign = 0;
      anchorPosition = ClampPosition(reported, duration);
      anchorMono = monoNow;
      return anchorPosition;
     }

     double step = Math.Min(absError, MaxSlewStepSeconds) * sign;
     anchorPosition = ClampPosition(predictedPos + step, duration);
     anchorMono = monoNow;
     return anchorPosition;
    }

    return predictedPos;
   }

   driftStreak = 0;
   driftSign = 0;
   return predictedPos;
  }

  public double ReadCurrentPosition() {
   if (!hasAnchor) return 0.0;
   if (!isPlaying) return anchorPosition;
   return ComputePredicted(SafeMonotonicSeconds());
  }

  public bool WasRecentlySeeked(double withinSeconds = 1.5) {
   if (double.IsNegativeInfinity(lastSeekMono) || withinSeconds <= 0.0) return false;
   double elapsed = SafeMonotonicSeconds() - lastSeekMono;
   return elapsed >= 0.0 && elapsed <= withinSeconds;
  }

  double ComputePredicted(double monoNow) {
   double elapsed = Math.Max(0.0, monoNow - anchorMono);
   double value = anchorPosition + elapsed * playbackRate;
   return ClampPosition(value, durationSeconds);
  }

  static double ClampPosition(double value, double duration) {
   if (double.IsNaN(value) || double.IsInfinity(value)) return 0.0;
   if (value < 0.0) return 0.0;
   if (duration > 0.0 && value > duration) return duration;
   return value;
  }
 }

 public sealed class SweepTimeSmoother {
  public const double SnapThresholdSeconds = 2.5;
  public const double LockDeadbandSeconds = 0.004;
  public const double TimeConstantSeconds = 0.22;
  public const double MinSpeedFactor = 0.45;
  public const double MaxSpeedFactor = 1.85;

  const double MaxDeltaSeconds = 0.25;

  readonly Func<double> monotonicSeconds;
  bool initialized;
  double renderedPosition;
  double lastTarget;
  double lastMonoSeconds;

  public SweepTimeSmoother() : this(DefaultMonotonicSeconds) {}

  public SweepTimeSmoother(Func<double> monotonicSecondsProvider) {
   monotonicSeconds = monotonicSecondsProvider ?? DefaultMonotonicSeconds;
  }

  public double CurrentPosition {
   get { return renderedPosition; }
  }

  public bool IsConverging {
   get { return initialized && Math.Abs(lastTarget - renderedPosition) >= LockDeadbandSeconds; }
  }

  public void Reset() {
   initialized = false;
   renderedPosition = 0.0;
   lastTarget = 0.0;
   lastMonoSeconds = 0.0;
  }

  public double SnapTo(double targetPosition) {
   double safeTarget = SanitizePosition(targetPosition);
   renderedPosition = safeTarget;
   lastTarget = safeTarget;
   lastMonoSeconds = SafeMonotonicSeconds();
   initialized = true;
   return renderedPosition;
  }

  public double Advance(double targetPosition, double playbackRate, bool isPlaying, bool snapImmediate) {
   double safeTarget = SanitizePosition(targetPosition);
   if (!initialized || snapImmediate || !isPlaying || Math.Abs(safeTarget - renderedPosition) >= SnapThresholdSeconds) {
    return SnapTo(safeTarget);
   }

   double monoNow = SafeMonotonicSeconds();
   double dt = monoNow - lastMonoSeconds;
   lastMonoSeconds = monoNow;
   lastTarget = safeTarget;

   if (dt <= 0.0) {
    return renderedPosition;
   }
   if (dt > MaxDeltaSeconds) {
    dt = MaxDeltaSeconds;
   }

   double safeRate = SanitizeRate(playbackRate);
   double baseAdvance = dt * safeRate;
   double predicted = renderedPosition + baseAdvance;
   double error = safeTarget - predicted;

   if (Math.Abs(error) < LockDeadbandSeconds) {
    renderedPosition = safeTarget;
    return renderedPosition;
   }

   double corr = error * (1.0 - Math.Exp(-dt / TimeConstantSeconds));
   double step = baseAdvance + corr;
   double minStep = baseAdvance * MinSpeedFactor;
   double maxStep = baseAdvance * MaxSpeedFactor;
   if (step < minStep) step = minStep;
   else if (step > maxStep) step = maxStep;

   double nextPosition = renderedPosition + step;
   if (error > 0.0 && nextPosition > safeTarget) {
    nextPosition = safeTarget;
   } else if (error < 0.0 && nextPosition < safeTarget) {
    nextPosition = safeTarget;
   }

   renderedPosition = SanitizePosition(nextPosition);
   return renderedPosition;
  }

  static double DefaultMonotonicSeconds() {
   return Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
  }

  double SafeMonotonicSeconds() {
   double value = monotonicSeconds();
   return (double.IsNaN(value) || double.IsInfinity(value)) ? 0.0 : value;
  }

  static double SanitizePosition(double value) {
   if (double.IsNaN(value) || double.IsInfinity(value) || value < 0.0) return 0.0;
   return value;
  }

  static double SanitizeRate(double value) {
   if (double.IsNaN(value) || double.IsInfinity(value) || value <= 0.0) return 1.0;
   return value;
  }
 }
}
