using System;

namespace PCL2Unlock
{
    public enum PclGateKind
    {
        /// <summary>未发现 2.99+ 的下载门控，通常表示旧版本或非 PCL。</summary>
        None = 0,

        /// <summary>运行时 HasDeveloperKey 属性（2.99.1.x 使用的实现）。</summary>
        RuntimeDeveloperKey = 1,

        /// <summary>编译期常量限制（2.99.0.x 使用的实现）。</summary>
        CompileTimeRestriction = 2,

        /// <summary>发现限制痕迹，但无法识别具体实现。</summary>
        Unknown = 3
    }

    public sealed class TargetStatus
    {
        public string Path { get; set; } = "";
        public string? Version { get; set; }
        public string? AssemblyName { get; set; }
        public bool IsPcl { get; set; }
        public PclGateKind GateKind { get; set; }

        /// <summary>get_HasDeveloperKey 已经是恒真返回到本方法。</summary>
        public bool GetterPatched { get; set; }

        /// <summary>从当前 EXE 中解析出的开发者密钥明文（仅用于配置）。</summary>
        public string? DeveloperKey { get; set; }

        public string? ConfigPath { get; set; }
        public bool ConfigKeyPresent { get; set; }
        public bool ConfigKeyMatches { get; set; }

        /// <summary>当前已处于不限制状态。</summary>
        public bool IsUnlocked { get; set; }

        /// <summary>需要后续版本守卫才能长期保持。</summary>
        public bool NeedsGuard { get; set; }

        public string? Detail { get; set; }

        public override string ToString()
        {
            return IsPcl
                ? $"PCL {Version ?? "?"}, gate={GateKind}, patched={GetterPatched}, config={ConfigKeyMatches}, unlocked={IsUnlocked}"
                : $"{Path} (not a PCL assembly)";
        }
    }

    public sealed class UnlockOptions
    {
        public string? ConfigPath { get; set; }

        /// <summary>把 get_HasDeveloperKey 改成恒真返回。默认开启。</summary>
        public bool PatchBinary { get; set; } = true;

        /// <summary>把解析出的开发者密钥写入 PCL 的全局配置。</summary>
        public bool WriteConfig { get; set; } = true;

        /// <summary>修改 EXE 前保存原版备份。</summary>
        public bool Backup { get; set; } = true;

        public string? BackupDirectory { get; set; }
    }

    public sealed class UnlockResult
    {
        public bool Success { get; set; }

        /// <summary>当前版本已经可以通过配置文件或已生效的补丁解锁。</summary>
        public bool CurrentVersionUnlocked { get; set; }

        /// <summary>已写入或已匹配 DeveloperKey，后续普通更新（密钥不变时）会自动保持解锁。</summary>
        public bool UpdatePersistenceReady { get; set; }

        public bool ConfigAlreadySet { get; set; }
        public bool ConfigWritten { get; set; }
        public bool GetterAlreadyPatched { get; set; }
        public bool GetterPatchedNow { get; set; }
        public bool BinaryPatchAttempted { get; set; }
        public bool BinaryPatchFailed { get; set; }

        public string? DeveloperKey { get; set; }
        public string Message { get; set; } = "";
        public string? Warning { get; set; }
        public TargetStatus? Status { get; set; }
        public Exception? Error { get; set; }
    }
}
