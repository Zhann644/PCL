using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace PCL2Unlock.Cli
{
    internal static class Program
    {
        private static readonly string[] PclFileNames =
        {
            "Plain Craft Launcher 2.exe",
            "PCL2.exe",
            "PCL.exe"
        };

        internal static readonly HashSet<string> Commands = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "install", "apply", "status", "uninstall", "guard"
        };

        [STAThread]
        private static int Main(string[] args)
        {
            try { Console.OutputEncoding = new UTF8Encoding(false); } catch { }

            CliOptions options;
            try
            {
                options = CliOptions.Parse(args);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("参数错误：" + ex.Message);
                Console.Error.WriteLine();
                PrintHelp();
                return 2;
            }

            if (options.ShowHelp)
            {
                PrintHelp();
                if (options.ShouldPause) Pause();
                return 0;
            }

            int exitCode;
            try
            {
                exitCode = Run(options);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("执行失败：" + ex.Message);
                exitCode = 1;
            }

            if (options.ShouldPause) Pause();
            return exitCode;
        }

        private static int Run(CliOptions options)
        {
            switch (options.Command.ToLowerInvariant())
            {
                case "install":
                    return Install(options);
                case "apply":
                    return Apply(options);
                case "status":
                    return Status(options);
                case "uninstall":
                    return Uninstall();
                case "guard":
                    return Guard(options);
                default:
                    PrintHelp();
                    return 2;
            }
        }

        private static int Install(CliOptions options)
        {
            List<string> targets = ResolveTargets(options, allowSaved: true, allowPrompt: true).ToList();
            if (targets.Count == 0)
                return NoTarget();

            List<string> validTargets = ValidateTargets(targets);
            if (validTargets.Count == 0) return 1;

            bool allUnlocked = true;
            var unlockResults = new List<(string Target, UnlockResult Result)>();

            foreach (string target in validTargets)
            {
                UnlockResult result = UnlockOne(target, options);
                unlockResults.Add((target, result));
                if (!result.Success) allUnlocked = false;
            }

            GuardSettings settings = GuardSettings.Load();
            settings.Enabled = true;
            settings.PatchBinary = ShouldPatchBinary(options);
            settings.WriteConfig = !options.NoConfig;
            foreach (string target in validTargets) settings.Targets.Add(target);
            settings.NormalizeTargets();

            string? guardSource = FindGuardExecutable();
            if (guardSource == null)
            {
                Console.Error.WriteLine("找不到 PCL2UnlockGuard.exe。请保持发布目录中的文件完整（CLI、Guard、DLL 放在同一目录）。");
                PrintUnlockResults(unlockResults);
                return 1;
            }

            Console.WriteLine("正在安装自启动更新守卫……");
            StopGuard();
            CopyGuardFiles(guardSource);
            settings.Save();

            bool registryOk = false;
            try
            {
                using (RegistryKey? key = Registry.CurrentUser.CreateSubKey(GuardPaths.RunKeyPath, true))
                {
                    if (key == null) throw new InvalidOperationException("无法打开当前用户 Run 注册表键。");
                    key.SetValue(GuardPaths.RunValueName,
                        "\"" + GuardPaths.GuardExecutablePath + "\" --guard",
                        RegistryValueKind.String);
                    registryOk = true;
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("写入开机自启动失败：" + ex.Message);
            }

            bool started = StartGuard();
            if (!started)
                Console.Error.WriteLine("守卫已写入自启动，但本次启动失败；重启后会自动运行，或手动运行守卫 EXE。");

            PrintUnlockResults(unlockResults);
            Console.WriteLine();
            Console.WriteLine("守卫安装位置：" + GuardPaths.BinDirectory);
            Console.WriteLine("守卫日志：" + GuardPaths.LogPath);
            Console.WriteLine("开机自启动：" + (registryOk ? "已启用（HKCU\\Run）" : "失败"));
            Console.WriteLine("守卫进程：" + (started ? "已启动" : "未启动"));
            Console.WriteLine();
            Console.WriteLine("说明：");
            Console.WriteLine("  - 以后 PCL 内置更新替换主程序时，守卫会重新识别当前版本并再次应用解锁。");
            Console.WriteLine("  - 当前配置和备份不会被 PCL 更新覆盖。");
            Console.WriteLine("  - 若 PCL 正在运行，EXE 补丁可能延迟到下一次扫描或下次启动后生效；配置密钥通常立即在下次启动时生效。");

            return allUnlocked && registryOk ? 0 : 1;
        }

        private static int Apply(CliOptions options)
        {
            List<string> targets = ResolveTargets(options, allowSaved: true, allowPrompt: true).ToList();
            if (targets.Count == 0) return NoTarget();
            List<string> validTargets = ValidateTargets(targets);
            if (validTargets.Count == 0) return 1;

            bool all = true;
            var results = new List<(string, UnlockResult)>();
            foreach (string target in validTargets)
            {
                UnlockResult result = UnlockOne(target, options);
                results.Add((target, result));
                if (!result.Success) all = false;
            }
            PrintUnlockResults(results);
            return all ? 0 : 1;
        }

        private static int Status(CliOptions options)
        {
            List<string> targets = ResolveTargets(options, allowSaved: true, allowPrompt: false).ToList();
            if (targets.Count == 0)
            {
                Console.WriteLine("没有找到 PCL 目标。");
                PrintGuardStatus();
                return 1;
            }

            Console.WriteLine("PCL2 下载解锁状态");
            Console.WriteLine("==================");
            foreach (string target in targets)
            {
                string? resolved = ResolveTargetFile(target);
                if (resolved == null)
                {
                    Console.WriteLine("目标不存在：" + target);
                    continue;
                }

                TargetStatus status = Unlocker.Inspect(resolved);
                PrintTargetStatus(status);
            }

            Console.WriteLine();
            PrintGuardStatus();
            Console.WriteLine("日志：" + GuardPaths.LogPath);
            return 0;
        }

        private static int Uninstall()
        {
            GuardSettings settings = GuardSettings.Load();
            settings.Enabled = false;
            try { settings.Save(); } catch { }

            StopGuard();
            bool removed = false;
            try
            {
                using (RegistryKey? key = Registry.CurrentUser.OpenSubKey(GuardPaths.RunKeyPath, true))
                {
                    if (key != null && key.GetValue(GuardPaths.RunValueName) != null)
                    {
                        key.DeleteValue(GuardPaths.RunValueName, false);
                        removed = true;
                    }
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("移除开机自启动失败：" + ex.Message);
            }

            Console.WriteLine("守卫已停止。");
            Console.WriteLine("开机自启动：" + (removed ? "已移除" : "原本就不存在"));
            Console.WriteLine("已保留配置、日志和现有解锁结果；如需重新启用，再次运行 install。");
            return 0;
        }

        private static int Guard(CliOptions options)
        {
            Console.WriteLine("启动更新守卫（前台）。按 Ctrl+C 停止。");
            using (var cts = new CancellationTokenSource())
            {
                Console.CancelKeyPress += (sender, e) =>
                {
                    e.Cancel = true;
                    cts.Cancel();
                };
                return GuardHost.Run(cts.Token);
            }
        }

        private static int NoTarget()
        {
            Console.Error.WriteLine("没有找到 PCL2。");
            Console.Error.WriteLine("用法：把 Plain Craft Launcher 2.exe 拖到 PCL2Unlock.exe 上，或指定完整路径：");
            Console.Error.WriteLine("  PCL2Unlock.exe install \"D:\\PCL2\\Plain Craft Launcher 2.exe\"");
            return 1;
        }

        private static UnlockResult UnlockOne(string target, CliOptions options)
        {
            var unlockOptions = new UnlockOptions
            {
                PatchBinary = ShouldPatchBinary(options),
                WriteConfig = !options.NoConfig,
                Backup = !options.NoBackup,
                BackupDirectory = null
            };
            return Unlocker.Unlock(target, unlockOptions);
        }

        private static bool ShouldPatchBinary(CliOptions options)
        {
            return !options.ConfigOnly;
        }

        private static List<string> ValidateTargets(IEnumerable<string> targets)
        {
            var result = new List<string>();
            foreach (string raw in targets)
            {
                string? path = ResolveTargetFile(raw);
                if (path == null)
                {
                    Console.Error.WriteLine("找不到目标：" + raw);
                    continue;
                }
                TargetStatus status = Unlocker.Inspect(path);
                if (!status.IsPcl)
                {
                    Console.Error.WriteLine("不是 PCL 主程序，已跳过：" + path);
                    continue;
                }
                if (!result.Contains(path, StringComparer.OrdinalIgnoreCase)) result.Add(path);
            }
            return result;
        }

        private static IEnumerable<string> ResolveTargets(CliOptions options, bool allowSaved, bool allowPrompt)
        {
            var found = new List<string>();
            bool explicitTargets = options.Targets.Count > 0;

            if (explicitTargets)
            {
                foreach (string arg in options.Targets)
                {
                    string? file = ResolveTargetFile(arg);
                    if (file != null) found.Add(file);
                }
            }
            else
            {
                if (allowSaved)
                {
                    GuardSettings saved = GuardSettings.Load();
                    foreach (string target in saved.Targets)
                    {
                        if (File.Exists(target)) found.Add(Path.GetFullPath(target));
                    }
                }

                if (found.Count == 0)
                {
                    string? running = FindRunningPcl();
                    if (running != null) found.Add(running);
                }

                if (found.Count == 0)
                {
                    foreach (string candidate in FindNearbyPcl()) found.Add(candidate);
                }
            }

            found = found
                .Where(File.Exists)
                .Select(Path.GetFullPath)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (found.Count == 0 && !explicitTargets && allowPrompt && !Console.IsInputRedirected)
            {
                Console.WriteLine("没有自动找到 PCL。");
                Console.Write("请把 Plain Craft Launcher 2.exe 拖到这里，或粘贴完整路径（直接回车取消）：");
                string? line = Console.ReadLine();
                if (!string.IsNullOrWhiteSpace(line))
                {
                    string? file = ResolveTargetFile(line.Trim().Trim('"'));
                    if (file != null) found.Add(file);
                }
            }

            return found;
        }

        private static string? ResolveTargetFile(string input)
        {
            if (string.IsNullOrWhiteSpace(input)) return null;
            string value = input.Trim().Trim('"');
            try { value = Environment.ExpandEnvironmentVariables(value); } catch { }

            if (Directory.Exists(value))
            {
                foreach (string name in PclFileNames)
                {
                    string candidate = Path.Combine(value, name);
                    if (File.Exists(candidate)) return Path.GetFullPath(candidate);
                }
                return null;
            }

            return File.Exists(value) ? Path.GetFullPath(value) : null;
        }

        private static string? FindRunningPcl()
        {
            try
            {
                foreach (Process process in Process.GetProcessesByName("Plain Craft Launcher 2"))
                {
                    try
                    {
                        string? path = process.MainModule?.FileName;
                        if (!string.IsNullOrEmpty(path) && File.Exists(path)) return path;
                    }
                    catch { }
                    finally { process.Dispose(); }
                }
            }
            catch { }
            return null;
        }

        private static List<string> FindNearbyPcl()
        {
            var roots = new List<string>();
            var found = new List<string>();
            try { roots.Add(Directory.GetCurrentDirectory()); } catch { }
            try { roots.Add(AppContext.BaseDirectory); } catch { }

            foreach (string root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                foreach (string name in PclFileNames)
                {
                    string candidate = Path.Combine(root, name);
                    if (File.Exists(candidate)) found.Add(Path.GetFullPath(candidate));
                }

                List<string> subdirectories;
                try
                {
                    subdirectories = Directory.EnumerateDirectories(root).Take(50).ToList();
                }
                catch
                {
                    subdirectories = new List<string>();
                }

                foreach (string directory in subdirectories)
                {
                    foreach (string name in PclFileNames)
                    {
                        string candidate = Path.Combine(directory, name);
                        if (File.Exists(candidate)) found.Add(Path.GetFullPath(candidate));
                    }
                }
            }

            return found;
        }

        private static string? FindGuardExecutable()
        {
            string baseDirectory = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? AppContext.BaseDirectory;
            string candidate = Path.Combine(baseDirectory, "PCL2UnlockGuard.exe");
            if (File.Exists(candidate)) return candidate;

            // 兼容把 CLI 与 Guard 分目录放但同处发布根目录的情况。
            string? parent = Path.GetDirectoryName(baseDirectory);
            if (!string.IsNullOrEmpty(parent))
            {
                candidate = Path.Combine(parent, "PCL2UnlockGuard.exe");
                if (File.Exists(candidate)) return candidate;
            }
            return null;
        }

        private static void CopyGuardFiles(string guardSource)
        {
            string sourceDirectory = Path.GetDirectoryName(guardSource) ?? "";
            string destination = GuardPaths.BinDirectory;
            Directory.CreateDirectory(destination);

            if (string.Equals(Path.GetFullPath(sourceDirectory), Path.GetFullPath(destination), StringComparison.OrdinalIgnoreCase))
                return;

            // 守卫进程已停止，可以清理旧版本文件；保留不了的文件后续覆盖复制。
            foreach (string file in Directory.GetFiles(destination))
            {
                try { File.Delete(file); } catch { }
            }

            foreach (string file in Directory.GetFiles(sourceDirectory, "*.dll"))
            {
                File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), true);
            }
            File.Copy(guardSource, GuardPaths.GuardExecutablePath, true);

            string guardConfig = guardSource + ".config";
            if (File.Exists(guardConfig))
                File.Copy(guardConfig, GuardPaths.GuardExecutablePath + ".config", true);
        }

        private static bool StartGuard()
        {
            try
            {
                var info = new ProcessStartInfo
                {
                    FileName = GuardPaths.GuardExecutablePath,
                    Arguments = "--guard",
                    WorkingDirectory = GuardPaths.BinDirectory,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                Process.Start(info);
                DateTime deadline = DateTime.UtcNow.AddSeconds(2);
                while (DateTime.UtcNow < deadline)
                {
                    if (IsGuardRunning()) return true;
                    Thread.Sleep(100);
                }
                return false;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("启动守卫失败：" + ex.Message);
                return false;
            }
        }

        private static bool IsGuardRunning()
        {
            try
            {
                foreach (Process process in Process.GetProcessesByName("PCL2UnlockGuard"))
                {
                    try
                    {
                        string? path = process.MainModule?.FileName;
                        if (!string.IsNullOrEmpty(path) &&
                            string.Equals(Path.GetFullPath(path), Path.GetFullPath(GuardPaths.GuardExecutablePath), StringComparison.OrdinalIgnoreCase))
                            return true;
                    }
                    catch { }
                    finally { process.Dispose(); }
                }
            }
            catch { }
            return false;
        }

        private static void StopGuard()
        {
            GuardHost.SignalStop();
            DateTime deadline = DateTime.UtcNow.AddSeconds(3);
            while (DateTime.UtcNow < deadline && IsGuardRunning())
                Thread.Sleep(100);

            try
            {
                foreach (Process process in Process.GetProcessesByName("PCL2UnlockGuard"))
                {
                    try
                    {
                        string? path = process.MainModule?.FileName;
                        if (string.IsNullOrEmpty(path) ||
                            !string.Equals(Path.GetFullPath(path), Path.GetFullPath(GuardPaths.GuardExecutablePath), StringComparison.OrdinalIgnoreCase))
                            continue;
                        if (!process.HasExited) process.Kill();
                        process.WaitForExit(2000);
                    }
                    catch { }
                    finally { process.Dispose(); }
                }
            }
            catch { }
        }

        private static bool IsGuardInstalled(out string? runValue)
        {
            runValue = null;
            try
            {
                using (RegistryKey? key = Registry.CurrentUser.OpenSubKey(GuardPaths.RunKeyPath, false))
                {
                    runValue = key?.GetValue(GuardPaths.RunValueName) as string;
                }
            }
            catch { }
            return !string.IsNullOrEmpty(runValue);
        }

        private static void PrintGuardStatus()
        {
            bool installed = IsGuardInstalled(out string? runValue);
            bool running = IsGuardRunning();
            Console.WriteLine("更新守卫：" + (installed ? "已安装" : "未安装") + "，" + (running ? "运行中" : "未运行"));
            if (!string.IsNullOrEmpty(runValue)) Console.WriteLine("  自启动：" + runValue);
            GuardSettings settings = GuardSettings.Load();
            if (settings.Targets.Count > 0)
            {
                Console.WriteLine("  已登记目标：");
                foreach (string target in settings.Targets) Console.WriteLine("    " + target);
            }
        }

        private static void PrintUnlockResults(IEnumerable<(string Target, UnlockResult Result)> results)
        {
            Console.WriteLine();
            foreach ((string target, UnlockResult result) in results)
            {
                Console.WriteLine("目标：" + target);
                Console.WriteLine("  结果：" + (result.Success ? "成功" : "失败"));
                if (!string.IsNullOrWhiteSpace(result.Message)) Console.WriteLine("  说明：" + result.Message);
                if (result.UpdatePersistenceReady)
                    Console.WriteLine("  更新后持久化：DeveloperKey 配置已就绪（PCL 普通更新不会覆盖它）");
                else
                    Console.WriteLine("  更新后持久化：配置密钥未就绪；守卫仍会继续尝试重新打补丁");
                if (result.Warning != null)
                    Console.WriteLine("  警告：" + result.Warning);
                if (result.Error != null && !string.IsNullOrWhiteSpace(result.Error.Message) && result.Error.Message != result.Message)
                    Console.WriteLine("  错误：" + result.Error.Message);
                if (result.Status != null) Console.WriteLine("  当前状态：" + DescribeStatus(result.Status));
            }
        }

        private static void PrintTargetStatus(TargetStatus status)
        {
            Console.WriteLine("目标：" + status.Path);
            Console.WriteLine("  " + DescribeStatus(status));
            if (!string.IsNullOrWhiteSpace(status.Detail)) Console.WriteLine("  " + status.Detail);
        }

        private static string DescribeStatus(TargetStatus status)
        {
            if (!status.IsPcl) return "不是 PCL [NOT_PCL]";
            if (status.GateKind == PclGateKind.None) return "不受下载限制 [UNRESTRICTED]";
            if (status.IsUnlocked)
                return "已解锁 [UNLOCKED]" +
                       (status.GetterPatched ? " [PATCHED]" : "") +
                       (status.ConfigKeyMatches ? " [CONFIG]" : "");
            if (status.GateKind == PclGateKind.CompileTimeRestriction) return "被封锁 [BLOCKED] [UNSUPPORTED]（编译期常量，本工具不自动处理）";
            if (status.GateKind == PclGateKind.Unknown) return "被封锁或状态未知 [BLOCKED] [UNKNOWN]";
            return "被封锁 [BLOCKED]";
        }

        private static void Pause()
        {
            try
            {
                Console.WriteLine();
                Console.Write("按回车键退出……");
                Console.ReadLine();
            }
            catch { }
        }

        private static void PrintHelp()
        {
            Console.WriteLine("PCL2 下载解锁 / 更新守卫（第三方工具，与 PCL 官方无关）");
            Console.WriteLine();
            Console.WriteLine("用法：");
            Console.WriteLine("  PCL2Unlock.exe install [PCL.exe 路径]     解锁并安装自启动守卫（默认命令）");
            Console.WriteLine("  PCL2Unlock.exe apply   [PCL.exe 路径]     只解锁，不安装守卫");
            Console.WriteLine("  PCL2Unlock.exe status  [PCL.exe 路径]     查看解锁与守卫状态");
            Console.WriteLine("  PCL2Unlock.exe uninstall                  停止并移除自启动守卫");
            Console.WriteLine("  PCL2Unlock.exe guard                      在前台运行守卫（调试用）");
            Console.WriteLine();
            Console.WriteLine("选项：");
            Console.WriteLine("  --config-only   只写 DeveloperKey 配置，不修改 EXE");
            Console.WriteLine("  --no-config     不写配置，只修改 EXE");
            Console.WriteLine("  --no-backup     改 EXE 前不备份");
            Console.WriteLine("  --no-pause      结束后不等待回车");
            Console.WriteLine("  --pause         结束后等待回车");
            Console.WriteLine();
            Console.WriteLine("也可以把 Plain Craft Launcher 2.exe 直接拖到本程序上。");
            Console.WriteLine("主进程被补丁后，PCL 的普通内置更新仍可用；守卫会在更新后重新检查并解锁。");
        }
    }

    internal sealed class CliOptions
    {
        public string Command { get; private set; } = "install";
        public List<string> Targets { get; } = new List<string>();
        public bool ConfigOnly { get; private set; }
        public bool NoConfig { get; private set; }
        public bool NoBackup { get; private set; }
        public bool ShowHelp { get; private set; }
        public bool PauseRequested { get; private set; }
        public bool NoPause { get; private set; }
        public bool IsDefaultCommand { get; private set; }

        public bool ShouldPause
        {
            get
            {
                if (NoPause) return false;
                if (!Environment.UserInteractive) return false;
                try
                {
                    if (Console.IsInputRedirected || Console.IsOutputRedirected) return false;
                }
                catch { }
                return PauseRequested || IsDefaultCommand;
            }
        }

        public static CliOptions Parse(string[] args)
        {
            var result = new CliOptions();
            var positional = new List<string>();

            foreach (string raw in args)
            {
                string arg = raw ?? "";
                switch (arg.ToLowerInvariant())
                {
                    case "--config-only":
                        result.ConfigOnly = true;
                        break;
                    case "--no-config":
                        result.NoConfig = true;
                        break;
                    case "--no-backup":
                        result.NoBackup = true;
                        break;
                    case "--help":
                    case "-h":
                    case "/?":
                        result.ShowHelp = true;
                        break;
                    case "--no-pause":
                        result.NoPause = true;
                        break;
                    case "--pause":
                        result.PauseRequested = true;
                        break;
                    default:
                        if (arg.StartsWith("--", StringComparison.Ordinal))
                            throw new ArgumentException("未知选项：" + arg);
                        positional.Add(arg);
                        break;
                }
            }

            if (result.ShowHelp) return result;

            if (positional.Count > 0 && Program.Commands.Contains(positional[0]))
            {
                result.Command = positional[0].ToLowerInvariant();
                result.IsDefaultCommand = false;
                positional.RemoveAt(0);
            }
            else
            {
                result.Command = "install";
                result.IsDefaultCommand = true;
            }

            result.Targets.AddRange(positional);
            return result;
        }
    }
}
