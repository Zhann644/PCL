using System;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PCL2Unlock
{
    public sealed class ConfigUpdateResult
    {
        public bool Changed { get; set; }
        public bool KeyWasPresent { get; set; }
        public string Path { get; set; } = "";
    }

    public static class PclConfig
    {
        public const string DeveloperKeyName = "DeveloperKey";

        public static string DefaultConfigPath
        {
            get
            {
                // 供测试或特殊用户配置使用；正常路径为 %APPDATA%\PCL\config.json。
                string? overridden = Environment.GetEnvironmentVariable("PCL2UNLOCK_PCL_CONFIG");
                if (!string.IsNullOrWhiteSpace(overridden)) return Path.GetFullPath(overridden!);

                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "PCL",
                    "config.json");
            }
        }

        public static bool TryReadDeveloperKey(string? path, out string? key, out string? error)
        {
            key = null;
            error = null;
            path = path ?? DefaultConfigPath;
            try
            {
                if (!File.Exists(path)) return true;
                JObject root = JObject.Parse(File.ReadAllText(path, Encoding.UTF8));
                JToken? token = root[DeveloperKeyName];
                if (token != null && token.Type == JTokenType.String)
                    key = token.Value<string>();
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        /// <summary>
        /// 只修改顶层 DeveloperKey，其余配置原样保留。配置文件损坏时拒绝写入，避免清空用户的其他设置。
        /// </summary>
        public static ConfigUpdateResult EnsureDeveloperKey(string configPath, string developerKey)
        {
            if (string.IsNullOrWhiteSpace(developerKey))
                throw new ArgumentException("开发者密钥不能为空。", nameof(developerKey));
            if (string.IsNullOrWhiteSpace(configPath))
                throw new ArgumentException("配置文件路径不能为空。", nameof(configPath));

            string directory = Path.GetDirectoryName(configPath) ?? "";
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

            if (File.Exists(configPath))
            {
                JsonLoadSettings settings = new JsonLoadSettings
                {
                    CommentHandling = CommentHandling.Ignore,
                    LineInfoHandling = LineInfoHandling.Ignore
                };

                JObject root;
                using (StreamReader reader = new StreamReader(configPath, Encoding.UTF8, true))
                using (JsonTextReader json = new JsonTextReader(reader) { DateParseHandling = DateParseHandling.None })
                {
                    root = JObject.Load(json, settings);
                }

                JToken? existing = root[DeveloperKeyName];
                bool wasPresent = existing != null && existing.Type == JTokenType.String;
                if (wasPresent && string.Equals(existing!.Value<string>(), developerKey, StringComparison.Ordinal))
                {
                    return new ConfigUpdateResult { Changed = false, KeyWasPresent = true, Path = configPath };
                }

                root[DeveloperKeyName] = developerKey;

                // 首次写入前留下一个备份；后续写入使用最新的旧内容。
                try
                {
                    File.Copy(configPath, configPath + ".pcl2unlock.bak", true);
                }
                catch
                {
                    // 备份失败不应阻止解锁；但也不要因此删除配置文件。
                }

                WriteAtomic(configPath, root.ToString(Formatting.Indented));
                return new ConfigUpdateResult { Changed = true, KeyWasPresent = wasPresent, Path = configPath };
            }

            JObject created = new JObject { [DeveloperKeyName] = developerKey };
            WriteAtomic(configPath, created.ToString(Formatting.Indented));
            return new ConfigUpdateResult { Changed = true, KeyWasPresent = false, Path = configPath };
        }

        private static void WriteAtomic(string path, string content)
        {
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, content, new UTF8Encoding(false));
                if (File.Exists(path))
                {
                    File.Replace(temp, path, null, true);
                }
                else
                {
                    File.Move(temp, path);
                }
            }
            finally
            {
                try
                {
                    if (File.Exists(temp)) File.Delete(temp);
                }
                catch
                {
                    // 忽略清理失败
                }
            }
        }
    }
}
