# OpenVisor

OpenVisor 是一个基于 [Avalonia](https://avaloniaui.net/) 的跨平台桌面小工具：实时预览摄像头画面、随时拍照，并在画面上用画笔/橡皮做批注。应用以全屏方式运行，适合演示、教学讲解、屏幕标注等场景。

## 功能特性

- **摄像头实时预览**：枚举本机摄像头并持续采集，采集与解码两级节流，界面流畅不卡顿。
- **一键拍照**：优先复用最新预览帧直接落盘（原始帧为 JPEG 时零重编码），照片自动保存到「图片/OpenVisor」目录。
- **拍照历史**：右下角抽屉展示已拍照片，点击可回看；查看历史时自动让出摄像头预览。
- **墨迹批注**：移动 / 批注 / 橡皮三种工具，12 种预设颜色、3 档笔触粗细；笔迹按照片独立缓存，切换图层不丢失。
- **橡皮擦**：滑动到底一键清除当前画面全部笔迹。
- **摄像头设置**：选择设备、刷新设备列表，枚举失败或设备被占用时有明确提示。
- **单实例运行**：重复启动只会唤起已有窗口，不会开多个进程。
- **全屏界面**：启动即全屏，左下角可最小化，菜单中可「关于 / 神秘宝物 / 退出」。
- **结构化日志**：控制台 + 按天滚动文件双输出，日志位于程序目录下的 `Logs/` 文件夹。

## 技术栈

| 领域    | 选型                                                            |
| ----- | ------------------------------------------------------------- |
| UI 框架 | Avalonia 12.2.2 + FluentAvaloniaUI 3.1.0                      |
| 目标框架  | .NET 10（`net10.0`，Windows 可执行文件）                              |
| MVVM  | CommunityToolkit.Mvvm 8.4.2（源生成器）                             |
| 摄像头采集 | FlashCap 1.14.0                                               |
| 墨迹绘制  | Gueder798.AvaloniaInkCanvas 1.0.0 + SkiaSharp                 |
| 依赖注入  | Microsoft.Extensions.DependencyInjection 11.0.1               |
| 日志    | Microsoft.Extensions.Logging 抽象 + Serilog 后端（控制台 / 异步文件 Sink） |

## 项目结构

```
OpenVisor/
├── OpenVisor.slnx                 # 解决方案（.slnx 格式）
├── Directory.Build.props          # 全局版本设置
└── OpenVisor/
    ├── Program.cs                 # 入口、单实例控制、Avalonia 启动配置
    ├── App.axaml / App.axaml.cs   # 应用资源与 DI 容器初始化
    ├── Logging/AppLogging.cs      # 日志工厂（Serilog → MEL）
    ├── Scripts/GenerateThirdPartyLicenses.cs  # MSBuild 内联任务：从 NuGet 依赖生成许可清单
    ├── Assets/ThirdPartyLicenses.json  # 自动生成的许可清单（构建产物）
    ├── ServiceCollectionExtensions.cs
    ├── Services/                  # 摄像头服务、帧缓冲池
    ├── ViewModels/                # MainViewModel、ViewModelBase
    ├── Views/                     # MainWindow 及交互逻辑
    ├── Controls/                  # 图标、页面切换等自定义控件
    ├── Helpers/                   # 图标字体、截图辅助
    ├── Assets/                    # 图标、字体、示例图
    ├── Properties/Resources.resx  # 开源许可清单
    └── OpenVisor.csproj
```

## 环境要求

- [.NET 10 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)
- 可用的摄像头设备（没有设备时应用仍可启动，会显示空状态提示）

## 构建与运行

在仓库根目录执行：

```bash
# 构建
dotnet build OpenVisor.slnx -p:Version=1.0.0

# 运行
dotnet run --project OpenVisor/OpenVisor.csproj -p:Version=1.0.0

# 发布（Windows x64）
dotnet publish OpenVisor/OpenVisor.csproj -c Release -r win-x64 --self-contained -p:Version=1.0.0
```

> 说明：`OpenVisor/Directory.Build.props` 中有一个从 git tag 读取版本号的构建目标（HEAD 恰好指向形如 `x.y.z` 的 tag 时自动采用该 tag）。该目标会检查 `git describe` 的退出码，无 tag 或非 git 仓库时安全回退到默认版本 `0.0.1`，不会因 git 的错误输出导致构建失败。因此上面的 `-p:Version=1.0.0` 只是示例，日常构建可省略。

## 发布流程

推送 tag 即触发 `.github/workflows/release.yml`：自动编译 5 个平台 × 2 种部署形态，打包 zip，创建 GitHub Release 并全部上传。

| 平台 | RID |
| ---- | --- |
| Windows x64 / x86 / ARM64 | `win-x64` / `win-x86` / `win-arm64` |
| Linux x64 / ARM64 | `linux-x64` / `linux-arm64` |

每种平台同时产出两套：

- `self-contained`：自带 .NET 运行时，开箱即用，体积较大；
- `framework-dependent`：需目标机器预装 .NET 10 运行时，体积小巧。

安装包命名为 `OpenVisor-<版本>-<RID>-<形态>.zip`。

```bash
git tag 1.2.3          && git push origin 1.2.3           # 正式版
git tag 1.2.3-beta.1   && git push origin 1.2.3-beta.1    # Pre-Release
git tag 1.2.3-rc.2     && git push origin 1.2.3-rc.2      # Pre-Release
```

版本号由项目既有的 `Directory.Build.props`（`SetVersionFromGitTag`）从 tag 读取，workflow 不重复注入，因此 tag 需以数字开头（如 `1.2.3`，不支持 `v` 前缀）。tag 中含 `-beta.` 或 `-rc.` 会自动标记为 Pre-Release，不会挤占「最新版本」。

### Changelog：零手写

Release Notes 由 [git-cliff](https://git-cliff.org/) 按 **commit message 前缀**自动分组生成，配置在 `cliff.toml`。日常只需在开分支、提交时按约定写信息：

| 前缀 | 分组 | 示例 |
| ---- | ---- | ---- |
| `feat:` | 🚀 新功能 | `feat: 拍照后支持撤销` |
| `fix:` | 🐛 问题修复 | `fix: 修复切换摄像头崩溃` |
| `perf:` | ⚡ 性能优化 | `perf: 降低预览帧延迟` |
| `docs:` | 📚 文档 | `docs: 更新使用说明` |
| `refactor:` / `style:` / `test:` / `chore:` / `ci:` / `build:` | 对应分组 | `chore: 升级 Avalonia` |
| 其他写法 | 💼 其他变更 | 不丢信息，照常收录 |

不用 Conventional Commit 的工具、不用打标签、不用维护 `CHANGELOG.md`——开分支、写完合并、推 tag，changelog 随 Release 一起生成。破坏性改动在信息体里带上 `BREAKING CHANGE:` 会自动加 `[**breaking**]` 标记。

范围规则：正式版从**上一个正式版**算起（跳过中间的 beta/rc，内容完整）；预发布从上一个 tag 算起（只含本次增量）。

## 使用说明

1. 启动后进入全屏界面，底部工具栏从左到右依次为：移动、批注、橡皮、拍照、设置。
2. 首次使用若未检测到摄像头，点「设置 → 刷新设备列表」重新枚举；确认系统隐私设置已允许应用访问摄像头。
3. 选「批注」后可在画面上手写，点批注按钮弹出的面板可切换颜色与粗细；选「橡皮」后滑动面板底部滑块到底可清空笔迹。
4. 点「拍照」截取当前画面，照片保存到 `图片/OpenVisor/OpenVisor_yyyyMMdd_HHmmss.jpg`，右侧抽屉可回看。
5. 左下角「菜单 → 退出」关闭应用；最小化按钮可临时退出全屏。

## 日志

日志统一走 MEL 的 `ILogger<T>` 抽象，底层由 Serilog 落到两个 Sink：

- **控制台**：带时间戳、级别、来源上下文的彩色输出。
- **文件**：`Logs/log-yyyyMMdd.txt`，按天滚动，异步写入，进程退出前统一刷新。

## 开源许可

本项目源码采用 **GPL-3.0-or-later** 许可证，所有源码文件（`.cs` / `.axaml`）头部均带有 SPDX 标识：

```
SPDX-License-Identifier: GPL-3.0-or-later
```

「菜单 → 关于」窗口展示的第三方库清单是**自动生成**的，无需手动维护：

- 每次构建时，MSBuild 目标（`OpenVisor.csproj` 中的 `GenerateThirdPartyLicenses`）会运行纯 C# 内联任务（`Scripts/GenerateThirdPartyLicenses.cs`，基于 SDK 自带的 `RoslynCodeTaskFactory`），读取 `obj/project.assets.json` 和每个 NuGet 包的 `.nuspec`，把全部依赖（含传递依赖）的名称、版本、许可证写入 `Assets/ThirdPartyLicenses.json`，并作为 Avalonia 资源嵌入程序集。
- 仅在 `project.assets.json` 变化（即增删/升级依赖）时才重新生成，因此**更新依赖后无需改任何清单文件**，直接重新构建即可。
- 「关于」页面优先读取该 JSON；读取失败时才回退到 `Properties/Resources.resx` 中旧的 `Lib_` 条目（历史兼容，已无需手动更新）。

主要依赖包括 Avalonia、FluentAvaloniaUI、FlashCap、CommunityToolkit.Mvvm、SkiaSharp、Serilog 系列等；字体资源另见 `Assets/Fonts/Text/LICENSE.txt`。

> 注意：源码的 GPL-3.0-or-later 与第三方依赖各自的许可证相互独立，第三方库的许可条款以其自身声明为准。  
> 该生成任务仅使用 .NET SDK 自带的 MSBuild，不依赖 PowerShell 或任何外部工具，适用于编译环境不确定的场景。
