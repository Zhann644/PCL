using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace PCL2Unlock
{
    public sealed class GuardRunner
    {
        private readonly Dictionary<string, string> _lastSignature = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _lastReport = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, DateTime> _nextAttempt = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

        private static readonly TimeSpan FailureRetryDelay = TimeSpan.FromSeconds(30);

        public void Run(EventWaitHandle? stopEvent, CancellationToken cancellationToken)
        {
            GuardLog.Info("更新守卫已启动。");
            DateTime nextRescan = DateTime.MinValue;

            while (!cancellationToken.IsCancellationRequested)
            {
                GuardSettings settings;
                try
                {
                    settings = GuardSettings.Load();
                }
                catch (Exception ex)
                {
                    GuardLog.Error(ex, "读取守卫设置失败");
                    settings = new GuardSettings();
                }

                if (!settings.Enabled)
                {
                    GuardLog.Info("守卫设置 Enabled=false，停止运行。");
                    return;
                }

                bool rescan = DateTime.UtcNow >= nextRescan;
                if (rescan) nextRescan = DateTime.UtcNow.AddSeconds(settings.RescanSeconds);

                if (settings.Targets.Count == 0)
                {
                    LogOnce("", "settings", "没有配置目标。请用 PCL2Unlock.exe install 添加 PCL 路径。");
                }
                else
                {
                    foreach (string target in settings.Targets.ToList())
                    {
                        if (cancellationToken.IsCancellationRequested) break;
                        ProcessTarget(target, settings, rescan);
                    }
                }

                int wait = Math.Max(100, settings.PollMilliseconds);
                if (stopEvent != null)
                {
                    if (stopEvent.WaitOne(wait)) return;
                }
                else
                {
                    if (cancellationToken.WaitHandle.WaitOne(wait)) return;
                }
            }
        }

        private void ProcessTarget(string target, GuardSettings settings, bool rescan)
        {
            string? directory = Path.GetDirectoryName(target);
            if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory)) return;

            // 主程序 + PCL 内更新时使用的 PCL\Plain Craft Launcher 2.exe 暂存副本。
            var candidates = new List<string> { target };
            string staging = Path.Combine(directory, "PCL", Path.GetFileName(target));
            if (!string.Equals(staging, target, StringComparison.OrdinalIgnoreCase))
                candidates.Add(staging);

            foreach (string candidate in candidates)
            {
                if (!File.Exists(candidate)) continue;

                string signature;
                try
                {
                    FileInfo info = new FileInfo(candidate);
                    signature = info.Length.ToString() + "|" + info.LastWriteTimeUtc.Ticks.ToString();
                }
                catch
                {
                    continue;
                }

                if (!rescan &&
                    _lastSignature.TryGetValue(candidate, out string? oldSignature) &&
                    oldSignature == signature)
                    continue;

                DateTime now = DateTime.UtcNow;
                if (_nextAttempt.TryGetValue(candidate, out DateTime next) && next > now)
                    continue;

                // 刚被写出的文件可能还没有写完，先给一次短暂缓冲。
                if (!rescan)
                {
                    Thread.Sleep(200);
                    try
                    {
                        FileInfo info = new FileInfo(candidate);
                        signature = info.Length.ToString() + "|" + info.LastWriteTimeUtc.Ticks.ToString();
                    }
                    catch
                    {
                        continue;
                    }
                }

                var options = new UnlockOptions
                {
                    PatchBinary = settings.PatchBinary,
                    WriteConfig = settings.WriteConfig,
                    Backup = true,
                    BackupDirectory = GuardPaths.BackupDirectory
                };

                UnlockResult result;
                try
                {
                    result = Unlocker.Unlock(candidate, options);
                }
                catch (Exception ex)
                {
                    _nextAttempt[candidate] = DateTime.UtcNow.Add(FailureRetryDelay);
                    LogOnce(candidate, "exception", "处理失败：" + ex.Message);
                    continue;
                }

                if (result.Success)
                {
                    _lastSignature[candidate] = signature;
                    _nextAttempt.Remove(candidate);

                    string report =
                        $"version={result.Status?.Version ?? "?"}; " +
                        $"patched={result.GetterPatchedNow || result.GetterAlreadyPatched}; " +
                        $"config={result.UpdatePersistenceReady}; " +
                        $"patchFailed={result.BinaryPatchFailed}";
                    if (!_lastReport.TryGetValue(candidate, out string? previous) || previous != report)
                    {
                        _lastReport[candidate] = report;
                        GuardLog.Info($"{candidate}: {report}。{result.Message}");
                    }
                }
                else
                {
                    _nextAttempt[candidate] = DateTime.UtcNow.Add(FailureRetryDelay);
                    LogOnce(candidate, "failed", "解锁失败：" + result.Message + (result.Error != null ? " " + result.Error.Message : ""));
                }
            }
        }

        private void LogOnce(string candidate, string category, string message)
        {
            string key = candidate + "|" + category;
            if (_lastReport.TryGetValue(key, out string? previous) && previous == message) return;
            _lastReport[key] = message;
            GuardLog.Warn((string.IsNullOrEmpty(candidate) ? "" : candidate + ": ") + message);
        }
    }
}
