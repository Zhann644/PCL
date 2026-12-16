using System;
using System.IO;
using System.Text;

namespace PCL2Unlock
{
    public static class GuardLog
    {
        private static readonly object SyncRoot = new object();

        public static void Info(string message) => Write("INFO", message);
        public static void Warn(string message) => Write("WARN", message);
        public static void Error(string message) => Write("ERROR", message);

        public static void Error(Exception exception, string message)
        {
            Write("ERROR", message + Environment.NewLine + exception);
        }

        private static void Write(string level, string message)
        {
            string line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{level}] {message}{Environment.NewLine}";
            lock (SyncRoot)
            {
                try
                {
                    Directory.CreateDirectory(GuardPaths.LogDirectory);
                    string logPath = GuardPaths.LogPath;
                    if (File.Exists(logPath))
                    {
                        FileInfo info = new FileInfo(logPath);
                        if (info.Length > 2 * 1024 * 1024)
                        {
                            string oldPath = logPath + ".old";
                            if (File.Exists(oldPath)) File.Delete(oldPath);
                            File.Move(logPath, oldPath);
                        }
                    }
                    File.AppendAllText(logPath, line, new UTF8Encoding(false));
                }
                catch
                {
                    // Guard 不应因日志失败而退出。
                }
            }
        }
    }
}
