using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using PCL2Unlock;

namespace PCL2Unlock.Tests
{
    internal static class Program
    {
        private static int _passed;

        private static int Main(string[] args)
        {
            if (args.Length < 1)
            {
                Console.Error.WriteLine("用法: PCL2Unlock.Tests.exe <Plain Craft Launcher 2.exe>");
                return 2;
            }

            string sourceExe = Path.GetFullPath(args[0]);
            if (!File.Exists(sourceExe))
            {
                Console.Error.WriteLine("找不到 PCL EXE: " + sourceExe);
                return 2;
            }

            string root = Path.Combine(Path.GetTempPath(), "pcl2unlock-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                Environment.SetEnvironmentVariable("PCL2UNLOCK_HOME", Path.Combine(root, "guard"));
                Environment.SetEnvironmentVariable("PCL2UNLOCK_PCL_CONFIG", Path.Combine(root, "config.json"));

                TestKnownCipher();
                TestFullUnlockAndIdempotence(sourceExe, root);
                TestConfigOnly(sourceExe, root);
                TestGuardRestoresUnlockAfterUpdate(sourceExe, root);

                Console.WriteLine();
                Console.WriteLine($"全部测试通过（{_passed} 项断言）。");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine();
                Console.Error.WriteLine("测试失败：" + ex);
                return 1;
            }
            finally
            {
                try { Directory.Delete(root, true); } catch { }
            }
        }

        private static void TestKnownCipher()
        {
            const string cipher = "AWFKKVH3qsQqcfvg6+eQMpb1X37OhKyksbtF2XUcBARWNCxb7AE/ID4GQQM1c2+u8/GKswxGk896YXDYO0vM65MDJOoZ";
            Assert(DeveloperKeyCodec.TryDecrypt(cipher, DeveloperKeyCodec.DefaultPassword, out string key), "DeveloperKey 密文应能解开");
            Assert(key == "chWEVLORmebwz224CTj9qIynxPh7ab3b", "解开后的密钥应与 2.99.1.1 一致");
            Assert(!DeveloperKeyCodec.TryDecrypt(cipher, "wrong-password", out _), "错误密码不应通过 HMAC");
        }

        private static void TestFullUnlockAndIdempotence(string sourceExe, string root)
        {
            string target = Path.Combine(root, "Plain Craft Launcher 2.exe");
            File.Copy(sourceExe, target, true);

            string configPath = Path.Combine(root, "config.json");
            string originalConfig = "{\n  \"Foo\": 123,\n  \"Nested\": { \"A\": true },\n  \"DeveloperKey\": \"old\"\n}";
            File.WriteAllText(configPath, originalConfig);

            TargetStatus before = Unlocker.Inspect(target, configPath);
            Assert(before.IsPcl, "应识别为 PCL");
            Assert(before.GateKind == PclGateKind.RuntimeDeveloperKey, "应识别运行时 HasDeveloperKey 门控");
            Assert(before.DeveloperKey == "chWEVLORmebwz224CTj9qIynxPh7ab3b", "应解析出当前版本的开发者密钥");
            Assert(!before.IsUnlocked, "初始状态应为被封锁");

            UnlockResult result = Unlocker.Unlock(target, new UnlockOptions
            {
                ConfigPath = configPath,
                PatchBinary = true,
                WriteConfig = true,
                Backup = true
            });
            Assert(result.Success, "解锁应该成功");
            Assert(result.GetterPatchedNow, "应写入 EXE getter 补丁");
            Assert(result.ConfigWritten, "应写入 DeveloperKey 配置");
            Assert(result.UpdatePersistenceReady, "应准备好更新后的持久化");
            Assert(result.Status?.GetterPatched == true, "回读应显示 getter 已打补丁");
            Assert(result.Status?.ConfigKeyMatches == true, "回读应显示配置密钥匹配");

            JObject config = JObject.Parse(File.ReadAllText(configPath));
            Assert(config["Foo"]?.Value<int>() == 123, "配置中的其他数值应保留");
            Assert(config["Nested"]?["A"]?.Value<bool>() == true, "配置中的嵌套对象应保留");
            Assert(config["DeveloperKey"]?.Value<string>() == "chWEVLORmebwz224CTj9qIynxPh7ab3b", "配置应写入开发者密钥");

            string backup = Path.Combine(root, "Plain Craft Launcher 2.exe.2.99.1.1.pcl2unlock.bak");
            Assert(File.Exists(backup), "应生成原版备份");
            int differences = CountDifferences(File.ReadAllBytes(backup), File.ReadAllBytes(target));
            Assert(differences == 4, "等长补丁应只改动 4 个字节，实际 " + differences);

            UnlockResult second = Unlocker.Unlock(target, new UnlockOptions { ConfigPath = configPath });
            Assert(second.Success, "重复解锁应成功且幂等");
            Assert(second.GetterAlreadyPatched, "重复解锁应识别已打补丁");
            Assert(!second.GetterPatchedNow, "重复解锁不应再次改文件");
            Assert(second.ConfigAlreadySet, "重复解锁应识别配置已设置");
        }

        private static void TestConfigOnly(string sourceExe, string root)
        {
            string target = Path.Combine(root, "ConfigOnly", "Plain Craft Launcher 2.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(sourceExe, target, true);

            string configPath = Path.Combine(root, "config-only.json");
            UnlockResult result = Unlocker.Unlock(target, new UnlockOptions
            {
                ConfigPath = configPath,
                PatchBinary = false,
                WriteConfig = true
            });
            Assert(result.Success, "仅配置解锁应成功");
            Assert(!result.GetterPatchedNow, "仅配置模式不应改 EXE");
            Assert(result.UpdatePersistenceReady, "仅配置模式应写入密钥");
            TargetStatus status = Unlocker.Inspect(target, configPath);
            Assert(!status.GetterPatched, "仅配置模式下 EXE 应保持原样");
            Assert(status.ConfigKeyMatches, "仅配置模式下配置密钥应匹配");
            Assert(status.IsUnlocked, "仅配置模式下当前版本应视为已解锁");
        }

        private static void TestGuardRestoresUnlockAfterUpdate(string sourceExe, string root)
        {
            string target = Path.Combine(root, "GuardTarget", "Plain Craft Launcher 2.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(sourceExe, target, true);

            string configPath = Path.Combine(root, "guard-config.json");
            Environment.SetEnvironmentVariable("PCL2UNLOCK_PCL_CONFIG", configPath);

            var settings = new GuardSettings
            {
                PollMilliseconds = 100,
                RescanSeconds = 1,
                PatchBinary = true,
                WriteConfig = true
            };
            settings.Targets.Add(target);
            settings.Save();

            using (var cts = new CancellationTokenSource())
            {
                Task guardTask = Task.Run(() => new GuardRunner().Run(null, cts.Token));

                // 等待守卫处理初版。
                WaitUntil(() => File.Exists(configPath), 5000, "守卫应写入初版配置");
                WaitUntil(() => Unlocker.Inspect(target, configPath).GetterPatched, 5000, "守卫应打上初版 getter 补丁");

                // 模拟 PCL 内置更新：用原版新文件覆盖主程序。
                File.Copy(sourceExe, target, true);
                WaitUntil(() => Unlocker.Inspect(target, configPath).GetterPatched, 8000, "更新后守卫应再次打上补丁");
                TargetStatus after = Unlocker.Inspect(target, configPath);
                Assert(after.ConfigKeyMatches, "更新后配置密钥应仍匹配");
                Assert(after.IsUnlocked, "更新后应仍处于解锁状态");

                cts.Cancel();
                guardTask.Wait(3000);
            }
        }

        private static int CountDifferences(byte[] left, byte[] right)
        {
            Assert(left.Length == right.Length, "文件长度应保持不变");
            int count = 0;
            for (int i = 0; i < left.Length; i++)
                if (left[i] != right[i]) count++;
            return count;
        }

        private static void WaitUntil(Func<bool> condition, int timeoutMs, string message)
        {
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < deadline)
            {
                if (condition()) return;
                Thread.Sleep(100);
            }
            throw new Exception(message);
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
            _passed++;
        }
    }
}
