# 打包与交付

本项目提供两种交付形态，二者复用同一份发布产物（`dotnet publish` 输出 + 固定版本 FFmpeg）。

| 形态 | 产物 | 生成脚本 | 状态 |
| --- | --- | --- | --- |
| 便携版 | `artifacts/ffMeowpeg-<ver>-win-x64-portable/` 与同名 `.zip` | `eng/package-portable.ps1` | 已实现（M15） |
| 安装包 | `artifacts/ffMeowpeg-<ver>-win-x64-setup.exe` | `eng/package-installer.ps1` | 已实现（M16），复用便携版发布目录 |

## Windows 兼容性与发布检查

最低兼容目标为 Windows 10 1809 x64（内部版本 17763）。便携版打包时会校验 MSBuild 实际计算的 `TargetPlatformMinVersion`、`SupportedOSPlatformVersion` 和安装器的 `MinVersion`。这个检查只验证声明的版本下限，运行表现仍需桌面验证。项目以 .NET 8 为基线。微软已于 2026 年 11 月 10 日结束 [.NET 8 支持](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core)，自包含运行时随应用更新。

- 在交互式 Windows 桌面运行 `-LaunchProbe`，检查主窗口能否打开并创建便携配置。SSH 构建可省略此参数，仅验证发布内容。
- 在 Windows 交互式桌面，从项目目录运行 `.\eng\test-workspaces.ps1 -AppPath '<临时解压目录>\ffMeowpeg.exe'`，用 UI Automation 验证六个工具的进入与返回、三个压缩档位和预设切换。使用独立的测试副本，脚本会启动并关闭该副本。
- 在 Windows 10 x64 上解压到全新、可写的目录，直接运行 `ffMeowpeg.exe`。检查浅色与深色主题、最小窗口、缩放、导航、文件列表和参数展开收回。
- 通过文件选择器、拖放和文件夹分别导入常见视频、陌生后缀及无后缀视频。检查封面音频不会进入视频转码任务，移除后可重新导入，用软件编码器完成一次转码并解析输出。
- `licenses` 内保留随包运行时的许可与第三方声明。公开分发前请核对 [.NET Library License 第 3 条](https://dotnet.microsoft.com/en-us/dotnet_library_license.htm) 和分发者、最终用户适用的条款。

## 便携版

### 特性

- 自包含（self-contained）：内置 .NET 8 运行时与 Windows App SDK 运行时，目标机无需另装这两套运行时。解压后直接启动，不附带独立的 .NET 安装器。
- 非打包（unpackaged，`WindowsPackageType=None`）：解压即用，不经过 MSIX 安装。
- 仅 `win-x64`。
- 不启用 `PublishSingleFile` 与 trimming（WinUI 3 不支持 trimming）。
- 不发布调试符号（`DebugType=None` / `DebugSymbols=false`）；打包脚本在压 zip 前断言目录内没有 `*.pdb`，避免泄漏构建机源码路径。
- 先发布到 `artifacts/.staging/`，全部校验与 zip 成功后才替换旧产物；中途失败不会破坏安装包任务要复用的上一版。

### 构建

```powershell
# 完整流程：取 FFmpeg、publish、校验、打 zip
.\eng\package-portable.ps1

# 离线机器：用已经解压好的构建目录代替下载，仍然做 SHA256 校验
.\eng\package-portable.ps1 -FfmpegSource 'D:\Bak\PROLIB\ffmpeg-9.1-full_build'

# 只重新 publish（FFmpeg 已就位），不生成 zip
.\eng\package-portable.ps1 -SkipFfmpegFetch -NoZip
```

版本号默认取 `src/FfMeowpeg.App/FfMeowpeg.App.csproj` 的 `<Version>`（当前 `0.1.1`），可用 `-Version` 覆盖；`-Version` 同时写入 `FileVersion` 与 `InformationalVersion`，避免目录/zip 与文件属性不一致。

脚本要求的工具：

- `.tools\dotnet\dotnet.exe`（项目内 SDK，见 `devdocs/02-构建与验证.md`）。
- `.tools\ffmpeg\`（由 `eng/fetch-ffmpeg.ps1` 生成）。

### 发布目录内容（关键文件）

```
ffMeowpeg-0.1.1-win-x64-portable/
  ffMeowpeg.exe              主程序（AssemblyName/Product = ffMeowpeg）
  resources.pri              WinUI XAML 资源
  Microsoft.UI.Xaml*.dll     WinUI 3 运行时
  Microsoft.WindowsAppRuntime*.dll
  licenses\                  .NET 与 Windows App SDK 的许可和第三方声明
  coreclr.dll hostfxr.dll    .NET 运行时（self-contained）
  zh-CN\ zh-TW\ en-us\      WinUI 内置字符串的 MUI 资源（其余语言目录在打包时删除）
  ffmpeg.exe ffprobe.exe     固定版本 FFmpeg（与 exe 同级）
  ffmpeg-LICENSE.txt         FFmpeg 的 GPL v3 许可全文
  ffmpeg-README.txt          gyan.dev 构建说明、源提交与构建配置
  ffmpeg-version.txt         版本、来源、SHA256 与 `ffmpeg -version` 输出
  ffmpeg-NOTICE.txt          第三方组件与 GPL 说明
  LICENSE                    ffMeowpeg 自身的 Apache-2.0 许可
  NOTICE                     许可例外说明（应用图标不在 Apache-2.0 覆盖范围内）
  Assets\Branding\app.ico    运行时窗口/任务栏图标，与 exe 内嵌图标同源
  Assets\Branding\LICENSE.txt 图标美术资源的专有许可
```

### 语言资源：只保留 MUI 白名单

Windows App SDK 自包含部署会在发布根目录生成 86 个 `<culture>\` 目录（`af-ZA`…`zh-TW`），每个目录只有 `Microsoft.ui.xaml.dll.mui` 与 `Microsoft.UI.Xaml.Phone.dll.mui` 两个文件，合计约 3.4 MB。WinUI 按固定路径 `<app>\<culture>\*.mui` 查找内置字符串，**不能**把这些目录收进 `locales\` 之类的子目录（收进去就查不到，界面字符串会全部回落）。

`eng/package-portable.ps1` 在 publish 完成之后、verify 之前过滤：

- 只保留 `zh-CN`、`zh-TW`、`en-us`（白名单是脚本顶部的 `$KeptCultureNames`，比较大小写不敏感）。
- 只删除「目录名匹配 culture 正则（如 `de-DE`、`sr-Cyrl-RS`）」且「目录内全部是 `*.mui`」的目录。`Assets`、`Microsoft.UI.Xaml`、`NpuDetect` 等非 culture 目录不会被删除；如果某个 culture 目录里混有其他文件，它会被跳过并在日志里列名，verify 随后报错，避免静默漏删。
- 日志打印过滤前后的目录数、文件数、字节数与根目录文件数，以及被删目录的数量和名字。
- verify 断言三项：`zh-CN`、`zh-TW`、`en-us` 目录都存在；白名单外不得残留 culture 目录；根目录文件数不超过 400（0.1.0 实测 324，留出余量）。任一失败即打包失败。

csproj 的 `<SatelliteResourceLanguages>zh-CN;zh-TW;en</SatelliteResourceLanguages>` 是**第二道独立防线**：它只约束托管卫星程序集（`*.resources.dll`）的生成，管不到 Windows App SDK 的 MUI 文件；MUI 过滤也不会删除托管卫星目录。两者互不替代。

新增语言（例如日语）要同时改两处：

1. `src/FfMeowpeg.App/FfMeowpeg.App.csproj` 的 `SatelliteResourceLanguages` 增加 `ja-JP`；
2. `eng/package-portable.ps1` 的 `$KeptCultureNames` 增加 `ja-JP`（按 SDK 生成的目录名书写，例如 `en-us` 是小写）。

只改一处会得到「MUI 已删但托管卫星保留」或「托管卫星被裁但 MUI 被删掉」的不一致状态，verify 或界面字符串会暴露出来。

### MUI 过滤的实测数据

0.1.0 在 Windows Server 2025 上重打便携包实测（`eng/package-portable.ps1 -SkipFfmpegFetch`）：

| 指标 | 过滤前 | 过滤后 |
| --- | --- | --- |
| 顶层目录 | 89 | 6 |
| culture 目录 | 86 | 3（`zh-CN`、`zh-TW`、`en-us`） |
| 包内文件 | 501 | 335 |
| 包内字节 | 638,035,848（608.5 MiB） | 634,576,560（605.2 MiB） |
| 根目录文件 | 324 | 324 |
| 便携 zip | 249,607,204 字节 | 247,818,592 字节（236.3 MiB） |

删除 83 个 culture 目录、166 个 `*.mui` 文件，共 3,459,288 字节（3.30 MiB）。根目录文件数不变（删掉的都是子目录），所以 verify 的 400 文件基线是另一道独立护栏，防止今后 publish 在根目录继续堆积文件。安装包复用同一份 payload，静默安装到临时目录后同样只有 3 个 culture 目录（337 个文件，比 payload 多出卸载器 `unins000.exe` 与 `unins000.dat`）。

最初报告的“89 个 culture 目录”实际是 89 个顶层目录：其中 86 个是 culture 目录，另外 3 个是 `Assets`、`Microsoft.UI.Xaml`、`NpuDetect`，这三类不会被过滤。

系统语言不在白名单时，WinUI 按 MUI 回退链使用英文（`en-us`）字符串，应用照常启动；这也是保留中英三套的原因。删除后已在服务器的交互式 RDP 会话中启动验证：进程响应正常、主窗口创建（标题 `ffMeowpeg`）、exe 同级 `config\` 正常生成。纯 SSH 会话没有交互桌面，过滤前后的包都会以 `0xC000027B` 退出，属于环境限制，与本次过滤无关。

## 安装包

### 构建

```powershell
# 只需第一次：把 Inno Setup 6.7.4 静默装到 .tools\inno
.\eng\fetch-inno-setup.ps1

# 复用 artifacts\ffMeowpeg-<ver>-win-x64-portable\ 生成安装包
.\eng\package-installer.ps1

# 指定版本或发布目录
.\eng\package-installer.ps1 -Version 0.2.0 -PublishDir 'D:\Bak\ffMeowpeg-0.2.0-win-x64-portable'
```

产物：`artifacts/ffMeowpeg-<ver>-win-x64-setup.exe`。安装包直接复用便携版发布目录（`.iss` 以 `recursesubdirs` 打包该目录），因此自动继承上面的 MUI 过滤结果，不需要在安装包阶段再删一次。脚本先校验发布目录里的 `ffMeowpeg.exe`、`ffmpeg.exe`、`ffprobe.exe`、`resources.pri`、运行时图标 `Assets\Branding\app.ico` 与 FFmpeg 许可/版本文件，拒绝含 `*.pdb` 的发布目录，并确认 `ffMeowpeg.exe` 的 FileVersion 与安装包版本一致，然后调用 `.tools\inno\ISCC.exe` 编译，最后打印体积、SHA256 与签名状态。安装向导与 `setup.exe` 的图标来自 `SetupIconFile`（`packaging/ffmeowpeg.iss`），脚本用 `/DBrandIconFile` 传入 `src/FfMeowpeg.App/Assets/Branding/app.ico` 的绝对路径，因此从仓库哪个目录调用都能编译。

版本号默认来自 `src/FfMeowpeg.App/FfMeowpeg.App.csproj`；`packaging/ffMeowpeg.iss` 不写死版本或路径，缺少 `/DMyAppVersion` 或 `/DPayloadDir` 时 ISCC 直接报错。

工具链：Inno Setup **6.7.4**，安装在 `.tools/inno`（`ISCC.exe`），不写入系统 PATH。安装器固定 SHA256 为 `A549929319F9120716677C685535CA4671E4B937B5FDC87E2585F32D8EB30E8C`，与官方 `.issig` 一致；GitHub 不可达时脚本会经镜像下载并仍按该哈希校验。Inno Setup 6.7.4 编译器启动时显示 “Non-commercial use only”；若用于商业分发，需按 Inno Setup 的许可购买。

### 安装行为

- 默认安装到 `{autopf}\ffMeowpeg`（通常 `C:\Program Files\ffMeowpeg`），需要管理员权限；安装向导可改目录。
- 开始菜单：`ffMeowpeg` 与 `卸载 ffMeowpeg` 两个快捷方式。
- 桌面快捷方式是可选项，默认不勾选；静默安装用 `/TASKS=desktopicon` 选中。
- 卸载入口：Windows“应用和功能”和开始菜单卸载快捷方式。
- 卸载先删除程序文件，再询问是否保留 `%LOCALAPPDATA%\ffMeowpeg` 配置，**默认保留**。静默卸载同样默认保留，只有显式传 `/DELETECONFIG` 才删除配置；安装目录下运行时产生的 `config\` 会被卸载器清理。
- 静默安装示例：

  ```powershell
  .\ffMeowpeg-0.1.1-win-x64-setup.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /DIR="D:\Tools\ffMeowpeg"
  ```

- AppId 固定为 `{6A207EE8-5294-447D-9442-ABA2B0051159}`，同一版本或新版本覆盖安装会复用卸载项。

### 安装目录不可写时的配置

安装到 `C:\Program Files\ffMeowpeg` 时，标准用户对安装目录只有读取/执行权限。`ConfigPaths`（`src/FfMeowpeg.App/Services/SettingsService.cs`）先在 exe 同级创建 `config\` 并写探针文件；写入失败则改用 `%LOCALAPPDATA%\ffMeowpeg\config\settings.json`。因此安装版的设置落在用户目录，便携版则保持配置随目录走。

`eng/test-installer.ps1` 把测试包装到 `C:\Program Files\ffMeowpeg-installer-test`，用 ACL 断言标准用户无写权限，并以上述代码路径作为回落依据（不启动 UI）。

### 验证

```powershell
# 需要管理员 PowerShell；默认测试最新的 artifacts\ffMeowpeg-*-win-x64-setup.exe
.\eng\test-installer.ps1
```

脚本会：

1. 预检：已存在 ffMeowpeg 安装、开始菜单组或卸载项时拒绝运行，避免覆盖真实安装；
2. 静默安装到临时目录，检查程序文件、开始菜单与桌面快捷方式、卸载注册项；
3. 检查安装目录 ACL（标准用户不可写）；
4. 创建测试配置后静默卸载，确认程序文件/快捷方式/注册项移除、配置保留；
5. 再安装一次并用 `/DELETECONFIG` 卸载，确认配置删除；
6. 清理测试目录，日志留在 `artifacts/installer-test/`。

### 签名与 SmartScreen

当前没有代码签名证书，安装包为 `NotSigned`。用户首次运行从网络下载的安装包时，SmartScreen 可能显示“未知发布者”，需要用户确认。正式分发前应由用户决定是否购买/配置证书，并在 ISCC 中增加签名步骤（`SignTool`）。

## 图标与许可隔离

应用图标（`src/FfMeowpeg.App/Assets/Branding/`）是 **YeiJ 的专有美术资源，不随源代码以 Apache-2.0 发布**：

- `LICENSE.txt`（同目录）声明 © 2026 YeiJ、All Rights Reserved、不在 Apache-2.0 覆盖范围内、不得单独复用；仓库根 `LICENSE` 正文不改。
- 仓库根 `NOTICE` 按 Apache-2.0 §4(d) 列出该例外，打包脚本把它复制进发布目录。
- `README.md` 的许可证一节说明同一件事。

图标在四个位置生效：`ffMeowpeg.exe` 的内嵌资源（`<ApplicationIcon>`，资源管理器/快捷方式/卸载条目）、运行时窗口与任务栏（`MainWindow` 启动时用 `AppWindow.SetIcon` 读 exe 同级的 `Assets\Branding\app.ico`）、安装向导与 `setup.exe`（`SetupIconFile`）、“应用和功能”里的卸载图标（`UninstallDisplayIcon` 指向 exe）。

`app.ico` 内含 16/20/24/32/40/48/64/128/256 九档 PNG 压缩条目，由 `Assets/Branding/make-app-ico.py` 从 `app-512.png` 生成；上游素材自带的 `favicon.ico` 只有 48/32/16，不使用。

## 配置位置

配置读写遵循“便携优先、不可写时回落”：

1. **可写时**：`<exe 所在目录>\config\settings.json`（首次启动会创建 `config\` 目录）；
2. **不可写时**（例如安装在 `Program Files`）：`%LOCALAPPDATA%\ffMeowpeg\config\settings.json`。

实现见 `src/FfMeowpeg.App/Services/SettingsService.cs` 的 `ConfigPaths`。便携版把整个目录放在可写位置即可保持配置随目录走；安装包默认装到 `Program Files`，标准用户不可写，因此配置实际落在 `%LOCALAPPDATA%\ffMeowpeg\config\settings.json`，卸载时的保留/删除询问也只针对这个目录。

FFmpeg 路径同样来自设置：留空表示使用 exe 同级的 `ffmpeg.exe`，也可以在设置页指定别的可执行文件或目录。

## FFmpeg 的版本固定与升级

FFmpeg 固定为 **gyan.dev 9.1 full build（GPL v3）**，`eng/fetch-ffmpeg.ps1` 里锁定了四类常量：

- 下载地址 `$DefaultDownloadUrl`（`https://www.gyan.dev/ffmpeg/builds/packages/ffmpeg-9.1-full_build.7z`）
- 下载归档的 SHA256（`1A86F2C8...C507B16`）
- `ffmpeg.exe` 的 SHA256（`3AB4A9C4...763B2CF`）
- `ffprobe.exe` 的 SHA256（`FF181A5B...F1A7BED`）

下载归档在解压前先校验 SHA256，解压后再校验两个二进制（双层校验）：任一哈希不匹配直接失败，绝不会把其他构建混进产物；覆盖安装前完成校验，失败时旧安装保持不动。已安装的 `ffmpeg.exe` 与 `ffprobe.exe` 都匹配时直接复用，可安全重复执行；显式 `-Source` 优先于复用（会重新检查来源），本地目录/归档只要求两个二进制匹配，不要求与原版 `.7z` 逐字节相同。打包脚本在把两个 exe 拷入发布目录后再次用哈希断言包内副本。

解压 `.7z` 时优先使用系统已安装的 7-Zip；没有时才把 `7zr.exe` 下载到 `.tools/7zip`，并校验固定 SHA256（当前 7-Zip 26.04）。`7zr.exe` 的下载 URL 不带版本号，7-Zip 发布新版本后哈希会不匹配而失败，需要人工确认后更新常量——这是有意保留的信任锚。

版本来源是 `.tools\ffmpeg\source.json`（fetch 脚本在哈希校验通过后写入）。若该文件缺失（例如手工放置 `.tools\ffmpeg` 并用了 `-SkipFfmpegFetch`），`ffmpeg-version.txt` 会写 `unknown (not verified)`，不会假装成 9.1；来源路径也不会写进产物。

升级步骤：

1. 选定向上的 gyan.dev full build（或自行构建），取得 `bin\ffmpeg.exe`、`bin\ffprobe.exe`、`LICENSE`、`README.txt`；
2. 更新 `eng/fetch-ffmpeg.ps1` 中的 `$FfmpegVersion`、`$FfmpegArchiveSha256`、`$FfmpegSha256` 与 `$FfprobeSha256`（`$DefaultDownloadUrl` 由版本模板生成）；
3. 删除 `.tools\ffmpeg`，重新运行 `.\eng\package-portable.ps1`；
4. 在报告里贴新的 `ffmpeg -version`、`ffprobe -version`、归档哈希与两个二进制哈希，并重跑 Core 的媒体相关测试。

> 注：gyan.dev 只保留各分支最新构建（当前 9.1 与 8.1.4，旧的 8.1.1 已下架），GitHub Releases 在受限网络上不可达。因此脚本支持 `-Source` 从只读的已验证本地目录安装，两个二进制的 SHA256 校验仍然生效。

## GPL 约束

- 便携版分发的是 **GPL v3** 的 FFmpeg 二进制（gyan.dev full build 启用了 `--enable-gpl --enable-version3`）。
- 分发时必须同时附带：GPL 许可全文（`ffmpeg-LICENSE.txt`）、构建信息与对应源码版本（`ffmpeg-README.txt` 内含 `Source Code` 提交号），以及 `ffmpeg-version.txt` 记录的版本与校验和。
- 不得移除这些文件；若替换 FFmpeg 构建，必须继续满足 GPL 的源码提供义务。
- ffMeowpeg 通过独立进程调用 `ffmpeg.exe`，自身代码保持 Apache-2.0；FFmpeg 及其衍生部分仍受 GPL 约束。

## 构建产物与仓库

- `artifacts/` 已被 `.gitignore` 忽略；发布目录、zip、`setup.exe` 与安装测试日志都不入库。
- `packaging/tmp/` 供打包脚本放临时文件，同样忽略。
- 服务器构建请只使用 `D:\Project\Code\Uni\ffMeowpeg\` 目录；下载的工具（7-Zip、.NET SDK、Inno Setup 等）放在 `.tools\`。
