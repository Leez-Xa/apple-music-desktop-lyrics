using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace AMLyrics {
 public static class StandbyWatcher {
  const int DefaultDebounceMs = 1500;
  const int DefaultPollMs = 1500;
  const int CrashRestartDelayMs = 1500;
  const int CrashWindowSeconds = 60;
  const int MaxCrashRestartsInWindow = 5;

  const uint SYNCHRONIZE = 0x00100000;
  const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
  const uint WAIT_OBJECT_0 = 0x00000000;
  const uint WAIT_ABANDONED_0 = 0x00000080;
  const uint WAIT_TIMEOUT = 0x00000102;
  const uint WAIT_FAILED = 0xFFFFFFFF;
  const uint INFINITE = 0xFFFFFFFF;
  const uint STILL_ACTIVE = 259;
  const int MAX_WAIT_TARGETS = 59;

  [DllImport("kernel32.dll", SetLastError = true)]
  static extern IntPtr OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, uint dwProcessId);

  [DllImport("kernel32.dll", SetLastError = true)]
  static extern uint WaitForMultipleObjects(uint nCount, IntPtr[] lpHandles, [MarshalAs(UnmanagedType.Bool)] bool bWaitAll, uint dwMilliseconds);

  [DllImport("kernel32.dll", SetLastError = true)]
  [return: MarshalAs(UnmanagedType.Bool)]
  static extern bool GetExitCodeProcess(IntPtr hProcess, out uint lpExitCode);

  [DllImport("kernel32.dll", SetLastError = true)]
  [return: MarshalAs(UnmanagedType.Bool)]
  static extern bool CloseHandle(IntPtr hObject);

  sealed class WatcherOptions {
   public bool Stop;
   public bool IncludeHost;
   public bool Status;
   public string TargetProcess = "AppleMusic.exe";
   public string HostExe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "AppleMusicLyrics.exe");
   public string SettingsPath;
   public string IpcScope;
   public int DebounceMs = DefaultDebounceMs;
   public int PollMs = DefaultPollMs;
  }

  public static int Main(string[] args) {
   WatcherOptions options;
   if (!TryParseArgs(args, out options)) return 2;

   string watchMutexName = HostIpc.BuildMutexName("AMDesktopLyrics.Watch.SingleInstance", options.IpcScope);
   string stopEventName = HostIpc.BuildMutexName("AMDesktopLyrics.Watch.Stop", options.IpcScope);
   string hostMutexName = HostIpc.BuildMutexName("AMDesktopLyrics.SingleInstance", options.IpcScope);
   string pipeName = HostIpc.BuildPipeName(options.IpcScope);

   if (options.Status) {
    return HandleStatus(watchMutexName);
   }

   if (options.Stop) {
    return HandleStop(watchMutexName, stopEventName, hostMutexName, pipeName, options.IncludeHost);
   }

   bool createdNew;
   using (var singleInstanceMutex = new Mutex(true, watchMutexName, out createdNew)) {
    if (!createdNew) return 0;

    try {
     using (var stopEvent = new EventWaitHandle(false, EventResetMode.ManualReset, stopEventName)) {
      stopEvent.Reset();
      RunWatchLoop(options, stopEvent, hostMutexName, pipeName);
     }
     return 0;
    } finally {
     try { singleInstanceMutex.ReleaseMutex(); } catch (ApplicationException) { }
    }
   }
  }

  static bool MutexExists(string name) {
   try {
    Mutex existing;
    if (Mutex.TryOpenExisting(name, out existing)) {
     existing.Dispose();
     return true;
    }
    return false;
   } catch (UnauthorizedAccessException) {
    return true;
   }
  }

  static int HandleStatus(string watchMutexName) {
   if (MutexExists(watchMutexName)) {
    Console.WriteLine("RUNNING");
    return 0;
   }
   Console.WriteLine("STOPPED");
   return 1;
  }

  static int HandleStop(
   string watchMutexName,
   string stopEventName,
   string hostMutexName,
   string pipeName,
   bool includeHost) {
   try {
    EventWaitHandle stopEvent;
    if (EventWaitHandle.TryOpenExisting(stopEventName, out stopEvent)) {
     using (stopEvent) {
      stopEvent.Set();
     }
    }
   } catch (UnauthorizedAccessException) {
   }

   try {
    Mutex watchMutex;
    if (Mutex.TryOpenExisting(watchMutexName, out watchMutex)) {
     using (watchMutex) {
      bool acquired = false;
      try {
       acquired = watchMutex.WaitOne(3000);
      } catch (AbandonedMutexException) {
       acquired = true;
      } finally {
       if (acquired) {
        try { watchMutex.ReleaseMutex(); } catch (ApplicationException) { }
       }
      }
     }
    }
   } catch (UnauthorizedAccessException) {
   }

   if (includeHost) {
    HostStateSnapshot state;
    string error;
    HostIpcClient.TrySend(pipeName, HostCommandKind.Shutdown, false, 1000, out state, out error);

    try {
     Mutex hostMutex;
     if (Mutex.TryOpenExisting(hostMutexName, out hostMutex)) {
      using (hostMutex) {
       bool acquired = false;
       try {
        acquired = hostMutex.WaitOne(3000);
       } catch (AbandonedMutexException) {
        acquired = true;
       } finally {
        if (acquired) {
         try { hostMutex.ReleaseMutex(); } catch (ApplicationException) { }
        }
       }
      }
     }
    } catch (UnauthorizedAccessException) {
    }
   }
   return 0;
  }

  static void RunWatchLoop(
   WatcherOptions options,
   EventWaitHandle stopEvent,
   string hostMutexName,
   string pipeName) {
   var recentCrashRestarts = new Queue<DateTime>();
   while (!stopEvent.WaitOne(0)) {
    int[] pids = AppleMusicMonitor.FindProcessIds(options.TargetProcess);
    if (pids.Length == 0) {
     if (stopEvent.WaitOne(options.PollMs)) break;
     continue;
    }

    int launchedHostPid = EnsureHostRunning(options, hostMutexName, pipeName);
    int trackedHostPid = ResolveTrackedHostPid(options, launchedHostPid);

    if (!WaitForTargetsWithHostCrashRecovery(options, pids, trackedHostPid, stopEvent, hostMutexName, pipeName, recentCrashRestarts)) {
     break;
    }

    if (options.DebounceMs > 0 && stopEvent.WaitOne(options.DebounceMs)) {
     break;
    }

    int[] remainingPids = AppleMusicMonitor.FindProcessIds(options.TargetProcess);
    if (remainingPids.Length > 0) {
     continue;
    }

    NotifyHostClientExited(pipeName, stopEvent);
   }
  }

  static int ResolveTrackedHostPid(WatcherOptions options, int launchedHostPid) {
   if (launchedHostPid > 0) return launchedHostPid;
   // Only auto-attach to an externally started host in the default (non-scoped) production session.
   if (!string.IsNullOrWhiteSpace(options.IpcScope)) return 0;
   if (string.IsNullOrWhiteSpace(options.HostExe)) return 0;
   int[] hostPids = AppleMusicMonitor.FindProcessIds(Path.GetFileName(options.HostExe));
   return hostPids.Length == 1 ? hostPids[0] : 0;
  }

  static bool WaitForTargetsWithHostCrashRecovery(
   WatcherOptions options,
   int[] targetPids,
   int initialHostPid,
   EventWaitHandle stopEvent,
   string hostMutexName,
   string pipeName,
   Queue<DateTime> recentCrashRestarts) {
   if (initialHostPid <= 0) {
    return AppleMusicMonitor.WaitForAllExit(targetPids, stopEvent, options.PollMs);
   }

   IntPtr hostHandle = OpenProcess(SYNCHRONIZE | PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)initialHostPid);
   if (hostHandle == IntPtr.Zero) {
    return AppleMusicMonitor.WaitForAllExit(targetPids, stopEvent, options.PollMs);
   }

   var targetHandles = new List<IntPtr>(targetPids.Length);
   SafeWaitHandle stopSafeHandle = stopEvent.SafeWaitHandle;
   bool stopRefAdded = false;
   try {
    stopSafeHandle.DangerousAddRef(ref stopRefAdded);

    for (int i = 0; i < targetPids.Length; i++) {
     int pid = targetPids[i];
     if (pid <= 0) continue;
     IntPtr h = OpenProcess(SYNCHRONIZE, false, (uint)pid);
     if (h != IntPtr.Zero) targetHandles.Add(h);
    }

    if (targetHandles.Count == 0) {
     return AppleMusicMonitor.WaitForAllExit(targetPids, stopEvent, options.PollMs);
    }

    while (targetHandles.Count > 0) {
     if (stopEvent.WaitOne(0)) return false;

     int targetBatch = Math.Min(targetHandles.Count, MAX_WAIT_TARGETS);
     bool watchHost = hostHandle != IntPtr.Zero;
     int count = 1 + targetBatch + (watchHost ? 1 : 0);
     var waitArray = new IntPtr[count];
     waitArray[0] = stopSafeHandle.DangerousGetHandle();
     for (int i = 0; i < targetBatch; i++) {
      waitArray[1 + i] = targetHandles[i];
     }
     int hostSlot = watchHost ? (1 + targetBatch) : -1;
     if (watchHost) waitArray[hostSlot] = hostHandle;

     uint waitResult = WaitForMultipleObjects((uint)waitArray.Length, waitArray, false, INFINITE);
     if (waitResult == WAIT_FAILED || waitResult == WAIT_TIMEOUT) {
      if (stopEvent.WaitOne(options.PollMs)) return false;
      return true;
     }

     int signaledIndex = -1;
     if (waitResult >= WAIT_OBJECT_0 && waitResult < WAIT_OBJECT_0 + waitArray.Length) {
      signaledIndex = (int)(waitResult - WAIT_OBJECT_0);
     } else if (waitResult >= WAIT_ABANDONED_0 && waitResult < WAIT_ABANDONED_0 + waitArray.Length) {
      signaledIndex = (int)(waitResult - WAIT_ABANDONED_0);
     }

     if (signaledIndex == 0) return false;

     if (watchHost && signaledIndex == hostSlot) {
      uint exitCode = 0;
      bool gotExitCode = GetExitCodeProcess(hostHandle, out exitCode);
      CloseHandle(hostHandle);
      hostHandle = IntPtr.Zero;

      bool crashed = gotExitCode && exitCode != 0 && exitCode != STILL_ACTIVE;
      if (crashed && CanAttemptCrashRestart(recentCrashRestarts)) {
       if (stopEvent.WaitOne(CrashRestartDelayMs)) return false;
       int[] aliveTargets = AppleMusicMonitor.FindProcessIds(options.TargetProcess);
       if (aliveTargets.Length > 0) {
        recentCrashRestarts.Enqueue(DateTime.UtcNow);
        int restartedPid = EnsureHostRunning(options, hostMutexName, pipeName);
        if (restartedPid > 0) {
         hostHandle = OpenProcess(SYNCHRONIZE | PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)restartedPid);
        }
       }
      }
      continue;
     }

     int targetIdx = signaledIndex - 1;
     if (targetIdx >= 0 && targetIdx < targetBatch) {
      IntPtr exitedTarget = targetHandles[targetIdx];
      targetHandles.RemoveAt(targetIdx);
      CloseHandle(exitedTarget);
     } else {
      if (stopEvent.WaitOne(options.PollMs)) return false;
      return true;
     }
    }

    return true;
   } finally {
    if (hostHandle != IntPtr.Zero) CloseHandle(hostHandle);
    for (int i = 0; i < targetHandles.Count; i++) {
     if (targetHandles[i] != IntPtr.Zero) CloseHandle(targetHandles[i]);
    }
    if (stopRefAdded) stopSafeHandle.DangerousRelease();
   }
  }

  static bool CanAttemptCrashRestart(Queue<DateTime> recentCrashRestarts) {
   DateTime cutoff = DateTime.UtcNow.AddSeconds(-CrashWindowSeconds);
   while (recentCrashRestarts.Count > 0 && recentCrashRestarts.Peek() < cutoff) {
    recentCrashRestarts.Dequeue();
   }
   return recentCrashRestarts.Count < MaxCrashRestartsInWindow;
  }

  static int EnsureHostRunning(WatcherOptions options, string hostMutexName, string pipeName) {
   HostStateSnapshot state;
   string error;
   if (HostIpcClient.TrySend(pipeName, HostCommandKind.GetState, false, 400, out state, out error)) {
    return 0;
   }

   if (MutexExists(hostMutexName)) {
    return 0;
   }

   if (string.IsNullOrWhiteSpace(options.HostExe) || !File.Exists(options.HostExe)) {
    return 0;
   }

   string fullHostExe = Path.GetFullPath(options.HostExe);
   string workingDir = Path.GetDirectoryName(fullHostExe);
   var startInfo = new ProcessStartInfo {
    FileName = fullHostExe,
    Arguments = BuildHostArguments(options),
    WorkingDirectory = string.IsNullOrEmpty(workingDir) ? AppDomain.CurrentDomain.BaseDirectory : workingDir,
    UseShellExecute = false,
    CreateNoWindow = true
   };

   try {
    using (var proc = Process.Start(startInfo)) {
     return proc != null ? proc.Id : 0;
    }
   } catch (Exception) {
    return 0;
   }
  }

  static void NotifyHostClientExited(string pipeName, EventWaitHandle stopEvent) {
   for (int attempt = 0; attempt < 4; attempt++) {
    HostStateSnapshot state;
    string error;
    if (HostIpcClient.TrySend(pipeName, HostCommandKind.ClientExited, false, 400, out state, out error)) {
     return;
    }
    if (attempt < 3 && stopEvent.WaitOne(250)) {
     return;
    }
   }
  }

  static string BuildHostArguments(WatcherOptions options) {
   var sb = new StringBuilder("--auto-launch");
   if (!string.IsNullOrWhiteSpace(options.SettingsPath)) {
    sb.Append(" --settings ").Append(QuoteArgument(options.SettingsPath));
   }
   if (!string.IsNullOrWhiteSpace(options.IpcScope)) {
    sb.Append(" --ipc-scope ").Append(QuoteArgument(options.IpcScope));
   }
   return sb.ToString();
  }

  static string QuoteArgument(string argument) {
   if (string.IsNullOrEmpty(argument)) return "\"\"";
   if (argument.IndexOfAny(new[] { ' ', '\t', '\n', '\v', '"' }) < 0) return argument;

   var sb = new StringBuilder();
   sb.Append('"');
   for (int i = 0; i < argument.Length; i++) {
    int backslashes = 0;
    while (i < argument.Length && argument[i] == '\\') {
     backslashes++;
     i++;
    }
    if (i == argument.Length) {
     sb.Append('\\', backslashes * 2);
     break;
    }
    if (argument[i] == '"') {
     sb.Append('\\', backslashes * 2 + 1);
     sb.Append('"');
    } else {
     sb.Append('\\', backslashes);
     sb.Append(argument[i]);
    }
   }
   sb.Append('"');
   return sb.ToString();
  }

  static bool TryParseArgs(string[] args, out WatcherOptions options) {
   options = new WatcherOptions();
   if (args == null) return true;

   for (int i = 0; i < args.Length; i++) {
    string arg = args[i];
    if (string.Equals(arg, "--stop", StringComparison.OrdinalIgnoreCase)) {
     options.Stop = true;
    } else if (string.Equals(arg, "--include-host", StringComparison.OrdinalIgnoreCase)) {
     options.IncludeHost = true;
    } else if (string.Equals(arg, "--status", StringComparison.OrdinalIgnoreCase)) {
     options.Status = true;
    } else if (string.Equals(arg, "--target-process", StringComparison.OrdinalIgnoreCase)) {
     if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1])) return false;
     options.TargetProcess = args[++i].Trim();
    } else if (string.Equals(arg, "--host-exe", StringComparison.OrdinalIgnoreCase)) {
     if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1])) return false;
     options.HostExe = args[++i];
    } else if (string.Equals(arg, "--settings", StringComparison.OrdinalIgnoreCase)) {
     if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1])) return false;
     options.SettingsPath = args[++i];
    } else if (string.Equals(arg, "--ipc-scope", StringComparison.OrdinalIgnoreCase)) {
     if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1])) return false;
     options.IpcScope = args[++i];
    } else if (string.Equals(arg, "--debounce-ms", StringComparison.OrdinalIgnoreCase)) {
     int value;
     if (i + 1 >= args.Length || !int.TryParse(args[++i], out value) || value < 0) return false;
     options.DebounceMs = value;
    } else if (string.Equals(arg, "--poll-ms", StringComparison.OrdinalIgnoreCase)) {
     int value;
     if (i + 1 >= args.Length || !int.TryParse(args[++i], out value) || value <= 0) return false;
     options.PollMs = value;
    } else {
     return false;
    }
   }
   return true;
  }
 }
}
