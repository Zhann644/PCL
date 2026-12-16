using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using dnlib.DotNet;
using dnlib.DotNet.Emit;

namespace PCL2Unlock
{
    public static class Unlocker
    {
        private const string PclAssemblyName = "Plain Craft Launcher 2";
        private static readonly string[] RestrictionMarkers =
        {
            "关闭下载",
            "不再提供 MC 下载功能",
            "不再提供MC下载功能",
            "PCL 不再提供 MC 下载"
        };

        public static TargetStatus Inspect(string exePath, string? configPath = null)
        {
            var status = new TargetStatus
            {
                Path = exePath ?? "",
                ConfigPath = configPath ?? PclConfig.DefaultConfigPath
            };

            if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
            {
                status.Detail = "目标文件不存在。";
                return status;
            }

            try
            {
                byte[] image = File.ReadAllBytes(exePath);
                using (ModuleDefMD module = ModuleDefMD.Load(image))
                {
                    status.AssemblyName = module.Assembly?.Name?.String;
                    status.Version = module.Assembly?.Version?.ToString();
                    status.IsPcl = IsPclModule(module);
                    if (!status.IsPcl)
                    {
                        status.Detail = "该文件不是 PCL 主程序（找不到 PCL 程序集标记）。";
                        return status;
                    }

                    Version? version = ParseVersion(status.Version);
                    MethodDef? getter = FindDeveloperKeyGetter(module);
                    if (getter != null)
                    {
                        status.GateKind = PclGateKind.RuntimeDeveloperKey;
                        status.GetterPatched = IsGetterPatched(getter);
                        status.DeveloperKey = DeveloperKeyExtractor.TryExtract(module, getter);
                        status.Detail = status.DeveloperKey == null
                            ? "已找到 HasDeveloperKey 门控，但未能从当前 EXE 中解析出开发者密钥。"
                            : "已找到 HasDeveloperKey 门控和开发者密钥。";
                    }
                    else
                    {
                        bool hasConstGate = HasCompileTimeGate(module);
                        bool hasText = HasRestrictionText(module);
                        if (hasConstGate)
                        {
                            status.GateKind = PclGateKind.CompileTimeRestriction;
                            status.Detail = "当前版本使用编译期常量封锁，需要重建 IL 分支；本工具不会把它误判为已解锁。";
                        }
                        else if (hasText)
                        {
                            status.GateKind = PclGateKind.Unknown;
                            status.Detail = "检测到下载限制文案，但未找到可识别的运行时开关。";
                        }
                        else if (version != null && version < new Version(2, 99, 0, 0))
                        {
                            status.GateKind = PclGateKind.None;
                            status.Detail = "2.99 之前的版本没有该下载限制。";
                        }
                        else
                        {
                            status.GateKind = PclGateKind.None;
                            status.Detail = "未检出下载限制门控。";
                        }
                    }
                }

                bool configReadOk = PclConfig.TryReadDeveloperKey(status.ConfigPath, out string? configuredKey, out string? configError);
                if (configReadOk)
                {
                    status.ConfigKeyPresent = !string.IsNullOrEmpty(configuredKey);
                    status.ConfigKeyMatches = status.DeveloperKey != null &&
                        string.Equals(configuredKey, status.DeveloperKey, StringComparison.Ordinal);
                }
                else
                {
                    status.Detail = AppendDetail(status.Detail, "读取配置失败：" + configError);
                }

                status.IsUnlocked = status.GateKind == PclGateKind.None ||
                                    status.GateKind == PclGateKind.RuntimeDeveloperKey && (status.GetterPatched || status.ConfigKeyMatches);
                status.NeedsGuard = status.IsPcl && status.GateKind == PclGateKind.RuntimeDeveloperKey;
            }
            catch (Exception ex)
            {
                status.Detail = AppendDetail(status.Detail, "读取 EXE 失败：" + ex.Message);
                status.IsUnlocked = false;
            }

            return status;
        }

        public static UnlockResult Unlock(string exePath, UnlockOptions? options = null)
        {
            options ??= new UnlockOptions();
            var result = new UnlockResult();
            string configPath = options.ConfigPath ?? PclConfig.DefaultConfigPath;

            if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
            {
                result.Message = "找不到目标 EXE。";
                result.Error = new FileNotFoundException(result.Message, exePath);
                return result;
            }

            try
            {
                byte[] original = File.ReadAllBytes(exePath);
                string? developerKey = null;
                bool getterAlreadyPatched = false;
                bool hasGetter = false;
                PclGateKind gateKind = PclGateKind.None;
                string? version = null;
                byte[]? patchedImage = null;
                string? patchError = null;

                using (ModuleDefMD module = ModuleDefMD.Load(original))
                {
                    if (!IsPclModule(module))
                    {
                        result.Message = "选中的文件不是 PCL 主程序。";
                        return result;
                    }

                    version = module.Assembly?.Version?.ToString();
                    MethodDef? getter = FindDeveloperKeyGetter(module);
                    hasGetter = getter != null;
                    if (getter != null)
                    {
                        gateKind = PclGateKind.RuntimeDeveloperKey;
                        getterAlreadyPatched = IsGetterPatched(getter);
                        developerKey = DeveloperKeyExtractor.TryExtract(module, getter);

                        if (!getterAlreadyPatched && options.PatchBinary)
                        {
                            try
                            {
                                patchedImage = CreatePatchedImage(module, getter, original);
                            }
                            catch (Exception ex)
                            {
                                patchError = ex.Message;
                            }
                        }
                    }
                    else
                    {
                        gateKind = HasCompileTimeGate(module)
                            ? PclGateKind.CompileTimeRestriction
                            : (HasRestrictionText(module) ? PclGateKind.Unknown : PclGateKind.None);
                    }
                }

                result.DeveloperKey = developerKey;
                result.GetterAlreadyPatched = getterAlreadyPatched;
                result.Status = new TargetStatus
                {
                    Path = exePath,
                    Version = version,
                    IsPcl = true,
                    GateKind = gateKind,
                    GetterPatched = getterAlreadyPatched,
                    DeveloperKey = developerKey,
                    ConfigPath = configPath
                };

                if (gateKind == PclGateKind.None)
                {
                    result.Success = true;
                    result.CurrentVersionUnlocked = true;
                    result.Message = "该 PCL 版本未检测到 2.99+ 下载门控，不需要解封。";
                    result.Status = Inspect(exePath, configPath);
                    return result;
                }

                if (!hasGetter)
                {
                    result.Message = gateKind == PclGateKind.CompileTimeRestriction
                        ? "该版本使用编译期常量封锁。此形态需要重建被编译器删掉的分支，当前工具不会改动，避免损坏启动器。请先更新到 2.99.1.x 或使用对应版本的专用补丁。"
                        : "检测到下载限制，但无法定位可解锁的运行时开关。未修改任何文件。";
                    result.Status = Inspect(exePath, configPath);
                    return result;
                }

                if (options.WriteConfig && developerKey != null)
                {
                    try
                    {
                        ConfigUpdateResult configResult = PclConfig.EnsureDeveloperKey(configPath, developerKey);
                        result.ConfigWritten = configResult.Changed;
                        result.ConfigAlreadySet = !configResult.Changed;
                        result.UpdatePersistenceReady = true;
                    }
                    catch (Exception ex)
                    {
                        result.Warning = "写入 PCL 配置失败：" + ex.Message;
                    }
                }
                else if (developerKey != null)
                {
                    if (PclConfig.TryReadDeveloperKey(configPath, out string? current, out _) &&
                        string.Equals(current, developerKey, StringComparison.Ordinal))
                    {
                        result.UpdatePersistenceReady = true;
                        result.ConfigAlreadySet = true;
                    }
                }
                else if (options.WriteConfig)
                {
                    result.Warning = "未能解析此版本的开发者密钥，跳过配置解锁；将继续尝试写入时补丁。";
                }

                if (patchedImage != null)
                {
                    result.BinaryPatchAttempted = true;
                    try
                    {
                        if (options.Backup) SaveBackup(exePath, original, version, options.BackupDirectory);
                        ReplaceFile(exePath, patchedImage);
                        result.GetterPatchedNow = true;
                    }
                    catch (Exception ex)
                    {
                        result.BinaryPatchFailed = true;
                        patchError = ex.Message;
                    }
                }

                if (getterAlreadyPatched)
                {
                    result.BinaryPatchFailed = false;
                }

                bool configNow = false;
                if (PclConfig.TryReadDeveloperKey(configPath, out string? configured, out _))
                {
                    configNow = developerKey != null && string.Equals(configured, developerKey, StringComparison.Ordinal);
                }

                result.CurrentVersionUnlocked = getterAlreadyPatched || result.GetterPatchedNow || configNow;
                result.Success = result.CurrentVersionUnlocked;
                result.Status = Inspect(exePath, configPath);

                if (result.GetterPatchedNow)
                    result.Message = "已写入 get_HasDeveloperKey 恒真补丁，并尝试写入更新后仍保留的开发者配置。";
                else if (getterAlreadyPatched)
                    result.Message = "EXE 已经是解锁状态。";
                else if (configNow)
                    result.Message = "开发者配置已写入；PCL 下次启动时生效。";

                if (patchError != null && !getterAlreadyPatched && !result.GetterPatchedNow)
                {
                    result.Warning = AppendWarning(result.Warning,
                        "写入 EXE 补丁失败（可能 PCL 正在运行）：" + patchError +
                        (configNow ? "；配置解锁仍可用，关闭 PCL 后重启即可。" : ""));
                    if (configNow) result.Message = "配置解锁成功，但 EXE 补丁未写入；PCL 重启后生效。";
                }

                if (!result.Success)
                    result.Message = "解锁未生效。";
                else if (result.Warning != null)
                    result.Message = AppendDetail(result.Message, result.Warning);

                return result;
            }
            catch (Exception ex)
            {
                result.Error = ex;
                result.Message = "解锁失败：" + ex.Message;
                return result;
            }
        }

        private static bool IsPclModule(ModuleDefMD module)
        {
            if (string.Equals(module.Assembly?.Name?.String, PclAssemblyName, StringComparison.Ordinal)) return true;
            return module.Find("PCL.ModSecret", false) != null;
        }

        private static Version? ParseVersion(string? version)
        {
            return Version.TryParse(version, out Version? parsed) ? parsed : null;
        }

        private static MethodDef? FindDeveloperKeyGetter(ModuleDefMD module)
        {
            TypeDef? type = module.Find("PCL.ModSecret", false);
            if (type != null)
            {
                foreach (MethodDef method in type.Methods)
                {
                    if (method.Name.String == "get_HasDeveloperKey" &&
                        method.MethodSig?.RetType?.ElementType == ElementType.Boolean)
                        return method;
                }
            }

            foreach (TypeDef other in module.GetTypes())
            {
                foreach (MethodDef method in other.Methods)
                {
                    if (method.Name.String == "get_HasDeveloperKey" &&
                        method.MethodSig?.RetType?.ElementType == ElementType.Boolean)
                        return method;
                }
            }
            return null;
        }

        private static bool HasCompileTimeGate(ModuleDefMD module)
        {
            foreach (TypeDef type in module.GetTypes())
            {
                foreach (FieldDef field in type.Fields)
                {
                    if (field.Name.String == "RestrictMcDownload" ||
                        field.Name.String == "HasDeveloperKey")
                    {
                        if (field.HasConstant && field.Constant?.Value is bool)
                            return true;
                    }
                }
            }
            return false;
        }

        private static bool HasRestrictionText(ModuleDefMD module)
        {
            foreach (TypeDef type in module.GetTypes())
            {
                foreach (MethodDef method in type.Methods)
                {
                    if (!method.HasBody) continue;
                    foreach (Instruction instruction in method.Body.Instructions)
                    {
                        if (instruction.OpCode.Code != Code.Ldstr) continue;
                        if (!(instruction.Operand is string text)) continue;
                        if (RestrictionMarkers.Any(marker =>
                            text.IndexOf(marker, StringComparison.OrdinalIgnoreCase) >= 0))
                            return true;
                    }
                }
            }
            return false;
        }

        private static bool IsGetterPatched(MethodDef method)
        {
            if (method == null || !method.HasBody) return false;
            IList<Instruction> instructions = method.Body.Instructions;
            int retIndex = -1;
            for (int i = instructions.Count - 1; i >= 0; i--)
            {
                if (instructions[i].OpCode.Code == Code.Ret) { retIndex = i; break; }
            }
            if (retIndex < 0) return false;

            int previous = retIndex - 1;
            while (previous >= 0 && instructions[previous].OpCode.Code == Code.Nop) previous--;
            return previous >= 0 && instructions[previous].OpCode.Code == Code.Ldc_I4_1;
        }

        /// <summary>
        /// 只替换 get_HasDeveloperKey 最后的 ldSFld(布尔字段) + ret 中的 ldSFld 为 ldc.i4.1 + 4 个 nop。
        /// 指令总长度不变，不改方法头、异常表、元数据、资源或 PE 布局。
        /// </summary>
        private static byte[] CreatePatchedImage(ModuleDefMD module, MethodDef getter, byte[] original)
        {
            IList<Instruction> instructions = getter.Body.Instructions;
            int retIndex = -1;
            for (int i = instructions.Count - 1; i >= 0; i--)
            {
                if (instructions[i].OpCode.Code == Code.Ret) { retIndex = i; break; }
            }
            if (retIndex < 0) throw new InvalidOperationException("找不到属性 getter 的 ret 指令。");

            int previous = retIndex - 1;
            while (previous >= 0 && instructions[previous].OpCode.Code == Code.Nop) previous--;
            if (previous < 0 || instructions[previous].OpCode.Code != Code.Ldsfld)
                throw new InvalidOperationException("找不到可替换的最终 ldc.i4.1 返回模式（getter 结构与预期不同）。");

            Instruction finalLoad = instructions[previous];
            if (!(finalLoad.Operand is IField field) ||
                field.FieldSig?.Type?.ElementType != ElementType.Boolean)
                throw new InvalidOperationException("getter 最后一个字段不是布尔字段。");

            if (getter.RVA == 0) throw new InvalidOperationException("getter 没有 RVA。");
            dnlib.PE.RVA rva = (dnlib.PE.RVA)getter.RVA;
            uint methodFileOffset = (uint)module.Metadata.PEImage.ToFileOffset(rva);
            if (methodFileOffset == 0 || methodFileOffset >= original.Length)
                throw new InvalidOperationException("getter 的文件偏移无效。");

            int headerSize;
            byte first = original[(int)methodFileOffset];
            if ((first & 3) == 2)
            {
                headerSize = 1;
            }
            else if ((first & 3) == 3)
            {
                ushort flagsAndSize = BitConverter.ToUInt16(original, (int)methodFileOffset);
                headerSize = (flagsAndSize >> 12) * 4;
            }
            else
            {
                throw new InvalidOperationException("无法识别方法体头。");
            }

            long offset = (long)methodFileOffset + headerSize + finalLoad.Offset;
            if (offset < 0 || offset + 5 > original.Length)
                throw new InvalidOperationException("补丁位置超出文件范围。");
            if (original[(int)offset] != 0x7E)
                throw new InvalidOperationException("补丁位置的 IL 不是 ldSFld。");

            uint token = field.MDToken.Raw;
            uint actualToken = BitConverter.ToUInt32(original, (int)offset + 1);
            if (token != actualToken)
                throw new InvalidOperationException("补丁位置的字段令牌与预期不一致。");

            byte[] patched = (byte[])original.Clone();
            patched[(int)offset] = 0x17; // ldc.i4.1
            patched[(int)offset + 1] = 0;
            patched[(int)offset + 2] = 0;
            patched[(int)offset + 3] = 0;
            patched[(int)offset + 4] = 0;
            return patched;
        }

        private static void SaveBackup(string exePath, byte[] original, string? version, string? backupDirectory)
        {
            string directory = string.IsNullOrEmpty(backupDirectory)
                ? (Path.GetDirectoryName(exePath) ?? ".")
                : backupDirectory!;
            Directory.CreateDirectory(directory);
            string safeVersion = string.IsNullOrEmpty(version) ? "unknown" : version!.Replace('\\', '_').Replace('/', '_');
            string backupPath = Path.Combine(directory, Path.GetFileName(exePath) + "." + safeVersion + ".pcl2unlock.bak");
            if (!File.Exists(backupPath)) File.WriteAllBytes(backupPath, original);
        }

        private static void ReplaceFile(string targetPath, byte[] bytes)
        {
            string temp = targetPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(temp, bytes);
                if (File.Exists(targetPath))
                {
                    File.Replace(temp, targetPath, null, true);
                }
                else
                {
                    File.Move(temp, targetPath);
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

        private static string AppendDetail(string? existing, string addition)
        {
            if (string.IsNullOrEmpty(existing)) return addition;
            return existing + Environment.NewLine + addition;
        }

        private static string AppendWarning(string? existing, string addition)
        {
            if (string.IsNullOrEmpty(existing)) return addition;
            return existing + Environment.NewLine + addition;
        }
    }
}
