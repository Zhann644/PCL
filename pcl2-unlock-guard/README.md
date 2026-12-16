# PCL2 下载解锁 + 自复制更新守卫

第三方工具，与 Plain Craft Launcher（PCL）官方及龙腾猫跃没有任何隶属或合作关系。仅在你自己的 Windows 机器上修改本地的 PCL 副本。

- 工具源码位置：<https://github.com/Zhann644/PCL/tree/main/pcl2-unlock-guard>
- Windows 构建 Action：<https://github.com/Zhann644/PCL/actions/workflows/pcl2-unlock-guard.yml>
- 发布产物名：`PCL2Unlock-Windows`

它解决的不是"一次性改一个 EXE"，而是三件事：

1. 解除 PCL 2.99.1.x 对 Minecraft 本体 / 模组 / 整合包下载的封锁。
2. 使用 PCL 自带的"检查更新"更新之后，下载能力仍然保留。
3. 下一个 PCL 版本发布后，无需重新找补丁：守卫会重新读取新 EXE 并再次应用解锁。

## 文件说明

发布包只包含工具本身，不包含 PCL 二进制：

| 文件 | 作用 |
| --- | --- |
| `PCL2Unlock.exe` | 安装 / 解锁 / 查询 / 卸载的命令行入口 |
| `PCL2UnlockGuard.exe` | 开机自启动的后台更新守卫（WinExe，无窗口） |
| `PCL2Unlock.Core.dll` | 解锁与配置逻辑 |
| `dnlib.dll` | 读取 .NET 元数据和定位 IL 补丁点 |
| `Newtonsoft.Json.dll` | 原样保留/修改 PCL 的 `config.json` |
| `PCL2Unlock.exe.config`、`PCL2UnlockGuard.exe.config` | .NET Framework 4.8 运行配置 |

## 使用

1. 完全退出 PCL（包括托盘图标）。
2. 解压发布包。
3. 任选一种方式：

```text
把 Plain Craft Launcher 2.exe 拖到 PCL2Unlock.exe 上
```

或者命令行：

```bat
PCL2Unlock.exe install "D:\PCL2\Plain Craft Launcher 2.exe"
```

4. 工具会：
   - 从当前 EXE 中解析 PCL 自己使用的开发者密钥；
   - 把 `DeveloperKey` 写入 `%APPDATA%\PCL\config.json`（保留其他设置）；
   - 给 `get_HasDeveloperKey` 写入等长 IL 补丁，使其恒为 `true`；
   - 把守卫复制到 `%LOCALAPPDATA%\PCL2UnlockGuard\bin`；
   - 把守卫加入当前用户的开机启动（`HKCU\Software\Microsoft\Windows\CurrentVersion\Run`）；
   - 启动守卫并开始监视。

之后正常打开 PCL，进入"下载"页面即可。

常用命令：

```bat
PCL2Unlock.exe apply  "D:\PCL2\Plain Craft Launcher 2.exe"   只解锁，不安装守卫
PCL2Unlock.exe status "D:\PCL2\Plain Craft Launcher 2.exe"   查看状态
PCL2Unlock.exe uninstall                                     停止并移除自启动守卫
PCL2Unlock.exe install "D:\PCL2\Plain Craft Launcher 2.exe" --config-only
```

`--config-only` 只写 PCL 的 `DeveloperKey`，完全不改 EXE。2.99.1.1 上只写配置就足以恢复下载；但为了在更远的新版本中仍然有较强的自愈能力，默认会同时写配置和 EXE 补丁。

其他选项：

| 选项 | 含义 |
| --- | --- |
| `--config-only` | 只写 `DeveloperKey`，不改 EXE |
| `--no-config` | 不写配置，只尝试 EXE 补丁 |
| `--no-backup` | 改 EXE 前不生成原版备份 |
| `--no-pause` | 结束后不等待回车 |
| `--pause` | 结束后等待回车 |

## 为什么它能跟着 PCL 一起更新

PCL 的更新只替换主 EXE，不会删除全局配置目录 `%APPDATA%\PCL`，也不会删除本工具放在 `%LOCALAPPDATA%\PCL2UnlockGuard` 的守卫。

更新发生时：

1. PCL 内置更新把新版本 EXE 写入 `PCL\Plain Craft Launcher 2.exe`，再由更新器替换主程序；
2. 守卫每 0.5 秒检查一次主程序和 `PCL\Plain Craft Launcher 2.exe` 暂存副本；
3. 发现新 EXE 后：
   - 重新解析该版本中的 `RequiredDeveloperKey` 密文并解密；
   - 把新的 `DeveloperKey` 写入 `config.json`；
   - 尝试重新写入 `get_HasDeveloperKey` 恒真补丁；
   - 若 PCL 正在运行导致 EXE 暂时被锁，仅配置解锁也会立即在下一次 PCL 启动时生效；守卫会在后续扫描和 PCL 退出后补上 EXE 补丁。
4. PCL 的"检查更新 / 自动更新"功能本身没有被关闭或拦截。

也就是说：**配置是跨更新持久层，守卫是跨版本的自动重放层，EXE 补丁是当前版本的强制兜底层。**

## 当前实现细节

主要目标是 PCL `2.99.1.1`（以及后续仍采用运行时 `HasDeveloperKey` 开关的 2.99.1.x 版本）。

- **配置解锁**：PCL 2.99.1.1 的 `PCL.ModSecret.get_HasDeveloperKey` 会读取 `PCLCS.Configs.DeveloperKey`，和程序内嵌的 `RequiredDeveloperKey` 密文解密结果比较。工具使用 PCL 自己的 `AesDecrypt` 格式（AES-256-CBC + HMAC-SHA256 截断校验）解出当前版本要求的密钥，并写入 `%APPDATA%\PCL\config.json`。
- **EXE 补丁**：仅把 `get_HasDeveloperKey` 最后一个 `ldsfld` 改为 `ldc.i4.1`，后面用 `nop` 填充。指令总长度不变，所以不会改变文件大小、方法体布局、异常表、资源或 PE 段；不重建整个程序集。
- **更新守卫**：解析新 EXE 的 `RequiredDeveloperKey` 并重新写配置；定位失败时不会乱改。无法识别编译期常量封锁的版本（如 2.99.0.x）时，工具会明确报告并不改动文件，避免把启动器改坏。
- **配置安全**：只改顶层 `DeveloperKey`，其他字段保留。原配置文件损坏时拒绝覆盖。

## 状态与日志

- 日志：`%LOCALAPPDATA%\PCL2UnlockGuard\logs\guard.log`
- 守卫配置：`%LOCALAPPDATA%\PCL2UnlockGuard\settings.json`
- 原版备份：首次打 EXE 补丁时，生成在主程序旁，文件名形如 `Plain Craft Launcher 2.exe.2.99.1.1.pcl2unlock.bak`
- 配置备份：首次改写配置时生成 `config.json.pcl2unlock.bak`

`PCL2Unlock.exe status` 会输出当前版本、门控类型、EXE 补丁状态、配置密钥匹配状态以及守卫是否运行。输出中的 `[UNLOCKED]`、`[PATCHED]`、`[CONFIG]` 是给脚本识别的 ASCII 标记。

## 已验证与限制

已在 PCL 2.99.1.1 上验证：

- 可解析出当前版本的开发者密钥；
- 配置写入后能触发官方运行时的开发者分支；
- 等长补丁只改变 4 个字节；
- 模拟内置更新覆盖主程序后，守卫会重新写出配置并重新打补丁。

限制：

1. 目标仅支持 .NET Framework 4.8、PCL 2.99+，主程序必须仍是 `Plain Craft Launcher 2.exe`。PCL 2.99.0.x 使用编译器内联的 `RestrictMcDownload`，本工具不会重建被删除的下载分支，会报告不支持。
2. 如果未来 PCL 彻底移除 `get_HasDeveloperKey`，或改成完全不同的限制实现，工具无法凭空恢复下载，只能报告"未找到可注入的限制分支"，此时需要更新本工具。
3. 修改后的 EXE 不再具有 PCL 官方数字签名，可能触发 SmartScreen 或安全软件误报。若担心，使用 `--config-only`。
4. 如果 PCL 以管理员身份运行、被移动到没有写权限的目录，EXE 补丁可能无法落盘；配置解锁仍可能工作。工具会记录警告，并在后续扫描中重试。
5. 官方更新如果更换了 `RequiredDeveloperKey`，守卫需要读取新 EXE 才能派生新密钥；这通常发生在更新器启动新版本之后。PCL 更新后的首次启动若恰好在守卫完成扫描前发生，打开下载页可能需要重启一次 PCL，之后自动恢复。

## 构建

GitHub Actions 在 Windows 上构建（`.github/workflows/pcl2-unlock-guard.yml`）：

```text
windows-latest
  dotnet build PCL2Unlock.sln -c Release
  dotnet run --project tests/PCL2Unlock.Tests -c Release -- <PCL 2.99.1.1 EXE>
  跑 CLI apply/status/install/update/uninstall 冒烟测试
  上传 PCL2Unlock-Windows artifact
```

本地构建需要 .NET 8 SDK。`net48` 目标通过 `Microsoft.NETFramework.ReferenceAssemblies` 提供参考程序集：

```bat
dotnet build PCL2Unlock.sln -c Release
dotnet run --project tests\PCL2Unlock.Tests\PCL2Unlock.Tests.csproj -c Release -- "D:\PCL2\Plain Craft Launcher 2.exe"
```

## 合规与免责声明

- 本工具不包含、不再分发 PCL 二进制或修改后的 PCL 二进制。
- PCL 在 2.99+ 移除下载功能是开发者为了遵守当地规则所做的决定。恢复该功能可能违反 PCL 的使用条款、开发者意愿或你所在地区的规则；请仅在你有权这样做的环境中使用。
- 使用本工具产生的一切后果由使用者自行承担。不要公开分发修改后的 PCL；如果你要二次使用本工具中的代码，请遵守本目录的 MIT 许可，同时尊重 PCL 源码仓库中的《PCL 存储库合理使用指南》。
- PCL 代码和名称归龙腾猫跃及 PCL 贡献者所有。本工具依据 PCL 公开可执行文件中的运行时元数据工作，并用署名说明来源：<https://github.com/Meloong-Git/PCL>。
