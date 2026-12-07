using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace AMLyrics {
 public sealed class WindowsMediaSource : IMediaSource, IMediaSourceLifecycle, IMediaPlaybackController {
  readonly object gate = new object();
  readonly object serializerGate = new object();
  readonly JavaScriptSerializer serializer = new JavaScriptSerializer();
  readonly string script;
  readonly ProcessJobGuard jobGuard = new ProcessJobGuard();
  Process worker;
  StreamWriter workerInput;
  MediaSample latest = new MediaSample();
  DateTime started;
  DateTime lastCommandAtUtc = DateTime.MinValue;
  bool polling;
  bool disposed;

  public WindowsMediaSource(string script) : this(script, true) {}

  public WindowsMediaSource(string script, bool startImmediately) {
   this.script = script;
   if (startImmediately) StartPolling();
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
    if (worker == null || HasExitedSafe(worker)) {
     Stop();
     Start();
    }
   }
  }

  public void StopPolling() {
   lock (gate) {
    polling = false;
    Stop();
    latest = new MediaSample();
   }
  }

  public void ResetSample() {
   lock (gate) {
    latest = new MediaSample();
   }
  }

  void Start() {
   started = DateTime.UtcNow;
   try {
    var process = new Process();
    process.StartInfo = new ProcessStartInfo {
     FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"WindowsPowerShell\v1.0\powershell.exe"),
     Arguments = "-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"" + script + "\" -ParentProcessId " + Process.GetCurrentProcess().Id,
     UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
     StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
    };
    process.OutputDataReceived += (s,e) => { if (e.Data != null) Accept(process, e.Data); };
    process.ErrorDataReceived += (s,e) => {
     if (!string.IsNullOrWhiteSpace(e.Data)) lock (gate) {
      if (worker == process && polling && !disposed) latest = new MediaSample { Status = "Error", Message = "媒体读取失败：" + e.Data };
     }
    };
    worker = process;
    process.Start();
    workerInput = new StreamWriter(process.StandardInput.BaseStream, new UTF8Encoding(false)) { AutoFlush = true };
    jobGuard.TryAssign(process);
    process.BeginOutputReadLine(); process.BeginErrorReadLine();
   } catch (Exception ex) {
    var failedInput = workerInput; workerInput = null;
    if (failedInput != null) { try { failedInput.Dispose(); } catch {} }
    var failed = worker; worker = null;
    if (failed != null) failed.Dispose();
    latest = new MediaSample { Status = "Error", Message = "无法启动媒体读取：" + ex.Message };
   }
  }
  static string Text(Dictionary<string, object> data, string key) { object value; return data.TryGetValue(key, out value) && value != null ? Convert.ToString(value, CultureInfo.InvariantCulture) : ""; }
  static double Number(Dictionary<string, object> data, string key) { double value; return double.TryParse(Text(data,key), NumberStyles.Float, CultureInfo.InvariantCulture, out value) ? value : 0; }
  static bool Flag(Dictionary<string, object> data, string key) { return Text(data,key).Equals("True", StringComparison.OrdinalIgnoreCase); }
  void Accept(Process process, string json) {
   try {
    Dictionary<string, object> data;
    lock (serializerGate) {
     data = serializer.Deserialize<Dictionary<string, object>>(json);
    }
    var sample = new MediaSample { Status = Text(data,"Status"), Message = Text(data,"Message"), TimelineReliable = Flag(data,"TimelineReliable") };
    if (sample.Status == "Connected") {
     DateTime captured;
     if (!DateTime.TryParse(Text(data,"CapturedAtUtc"), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out captured)) {
      captured = DateTime.UtcNow; sample.TimelineReliable = false;
     }
     DateTime timelineUpdated;
     if (!DateTime.TryParse(Text(data,"TimelineUpdatedUtc"), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out timelineUpdated)) {
      timelineUpdated = DateTime.MinValue;
     }
     sample.TimelineUpdatedUtc = timelineUpdated;
     sample.PlaybackStatus = Text(data,"PlaybackStatus");
     sample.CanPlayPause = Flag(data,"CanPlayPause");
     sample.CanPrevious = Flag(data,"CanPrevious");
     sample.CanNext = Flag(data,"CanNext");
     double positionSeconds = Number(data,"PositionSeconds");
     sample.RawPositionSeconds = data.ContainsKey("RawPositionSeconds") ? Number(data,"RawPositionSeconds") : positionSeconds;
     string appId = Text(data,"SourceAppId");
     sample.Track = new TrackSnapshot {
      Title = Text(data,"Title"), Artist = Text(data,"Artist"), Album = Text(data,"Album"), SourceAppId = appId,
      PositionSeconds = positionSeconds, DurationSeconds = Number(data,"DurationSeconds"),
      PlaybackRate = Number(data,"PlaybackRate"), CapturedAtUtc = captured, IsPlaying = Flag(data,"IsPlaying"),
      IsAppleMusic = appId.IndexOf("AppleMusic", StringComparison.OrdinalIgnoreCase) >= 0
     };
     if (!sample.Track.IsAppleMusic || string.IsNullOrWhiteSpace(sample.Track.Title)) {
      sample.Track = null; sample.Status = "Waiting"; sample.Message = "等待 Apple Music 播放歌曲";
      sample.PlaybackStatus = ""; sample.CanPlayPause = false; sample.CanPrevious = false; sample.CanNext = false;
     }
    }
    lock (gate) if (!disposed && polling && worker == process) latest = sample;
   } catch (Exception ex) {
    lock (gate) if (!disposed && polling && worker == process) latest = new MediaSample { Status = "Error", Message = "媒体数据无法解析：" + ex.Message };
   }
  }
  public MediaSample Read() {
   lock (gate) {
    if (polling && !disposed && (DateTime.UtcNow - started).TotalSeconds > 12 &&
        (worker == null || HasExitedSafe(worker) || (DateTime.UtcNow - latest.ReceivedAtUtc).TotalSeconds > 12)) {
     Stop(); Start();
    }
    return latest;
   }
  }
  public bool SendMediaCommand(string command) {
   if (string.IsNullOrWhiteSpace(command)) return false;
   string normalized = command.Trim().ToLowerInvariant();
   if (normalized == "previous") normalized = "prev";
   else if (normalized == "playpause") normalized = "toggle";
   if (normalized != "prev" && normalized != "toggle" && normalized != "next") return false;

   lock (gate) {
    if (disposed || !polling || worker == null || workerInput == null || HasExitedSafe(worker)) return false;
    if (latest == null || latest.Status != "Connected" || latest.Track == null || !latest.Track.IsAppleMusic) return false;
    if (normalized == "toggle" && !latest.CanPlayPause) return false;
    if (normalized == "prev" && !latest.CanPrevious) return false;
    if (normalized == "next" && !latest.CanNext) return false;

    DateTime now = DateTime.UtcNow;
    if ((now - lastCommandAtUtc).TotalMilliseconds < 250.0) return false;
    try {
     workerInput.WriteLine(normalized);
     lastCommandAtUtc = now;
     return true;
    } catch {
     return false;
    }
   }
  }

  static bool HasExitedSafe(Process process) {
   try { return process.HasExited; } catch { return true; }
  }
  void Stop() {
   var input = workerInput; workerInput = null;
   if (input != null) { try { input.Dispose(); } catch {} }
   var process = worker; worker = null;
   if (process == null) return;
   try { if (!process.HasExited) process.Kill(); } catch (InvalidOperationException) {} catch (System.ComponentModel.Win32Exception) {}
   process.Dispose();
  }
  public void Dispose() {
   lock (gate) {
    disposed = true;
    polling = false;
    Stop();
    jobGuard.Dispose();
   }
  }
 }
}