using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;

namespace PCL2Unlock
{
    public sealed class GuardSettings
    {
        public List<string> Targets { get; set; } = new List<string>();
        public int PollMilliseconds { get; set; } = 500;
        public int RescanSeconds { get; set; } = 30;
        public bool Enabled { get; set; } = true;
        public bool PatchBinary { get; set; } = true;
        public bool WriteConfig { get; set; } = true;

        public static GuardSettings Load(string? path = null)
        {
            path ??= GuardPaths.SettingsPath;
            if (!File.Exists(path)) return new GuardSettings();
            try
            {
                GuardSettings? settings = JsonConvert.DeserializeObject<GuardSettings>(File.ReadAllText(path, Encoding.UTF8));
                if (settings == null) return new GuardSettings();
                settings.Targets ??= new List<string>();
                if (settings.PollMilliseconds < 100) settings.PollMilliseconds = 100;
                if (settings.RescanSeconds < 1) settings.RescanSeconds = 1;
                return settings;
            }
            catch
            {
                return new GuardSettings();
            }
        }

        public void Save(string? path = null)
        {
            path ??= GuardPaths.SettingsPath;
            string? directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, JsonConvert.SerializeObject(this, Formatting.Indented), new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(temp, path, null, true);
                else File.Move(temp, path);
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            }
        }

        public void NormalizeTargets()
        {
            Targets = Targets
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .Select(t => Path.GetFullPath(t!.Trim()))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(t => t, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }
}
