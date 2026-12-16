using System;
using System.IO;

namespace PCL2Unlock
{
    public static class GuardPaths
    {
        public static string Root
        {
            get
            {
                string? overridden = Environment.GetEnvironmentVariable("PCL2UNLOCK_HOME");
                if (!string.IsNullOrWhiteSpace(overridden)) return Path.GetFullPath(overridden!);

                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "PCL2UnlockGuard");
            }
        }

        public static string BinDirectory => Path.Combine(Root, "bin");
        public static string SettingsPath => Path.Combine(Root, "settings.json");
        public static string LogDirectory => Path.Combine(Root, "logs");
        public static string LogPath => Path.Combine(LogDirectory, "guard.log");
        public static string BackupDirectory => Path.Combine(Root, "backups");
        public static string GuardExecutablePath => Path.Combine(BinDirectory, "PCL2UnlockGuard.exe");

        public const string RunValueName = "PCL2UnlockGuard";
        public const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        public const string MutexName = @"Local\PCL2UnlockGuard_SingleInstance";
        public const string StopEventName = @"Local\PCL2UnlockGuard_Stop";
    }
}
