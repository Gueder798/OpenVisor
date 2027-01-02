<p align="center">
  <img src="OpenVisor/Assets/icon.svg" alt="OpenVisor" width="96" height="96">
</p>

<h1 align="center">OpenVisor</h1>

<p align="center">
  <strong>把普通摄像头变成课堂实物展台：实时预览、一键拍照、即时批注，全屏开讲。</strong>
</p>

<p align="center">
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-GPL--3.0--or--later-blue.svg" alt="License: GPL-3.0-or-later"></a>
  <img src="https://img.shields.io/badge/.NET-10.0-512BD4" alt=".NET 10">
  <a href="https://avaloniaui.net/"><img src="https://img.shields.io/badge/Avalonia-12.2-8B44BB" alt="Avalonia 12.2"></a>
  <a href="https://github.com/Gueder798/OpenVisor/releases/latest"><img src="https://img.shields.io/github/v/release/Gueder798/OpenVisor?label=release" alt="Latest Release"></a>
  <a href="https://github.com/Gueder798/OpenVisor/stargazers"><img src="https://img.shields.io/github/stars/Gueder798/OpenVisor" alt="Stars"></a>
  <a href="https://github.com/Gueder798/OpenVisor/commits/main"><img src="https://img.shields.io/github/last-commit/Gueder798/OpenVisor" alt="Last Commit"></a>
</p>

OpenVisor 是一款基于 Avalonia 的**跨平台开源视频展台 / 实物展台工具**，面向中小学电教、班级一体机（希沃 / 鸿合 / 班班通等）的课堂讲解场景，也适用于会议演示、试卷讲评、实验操作和屏幕标注。

插上摄像头，启动即全屏：实时画面直接投到大屏，随手写画讲解，一键拍照留痕并回看，全程离线运行、无需账号、无需安装厂商展台套件。

## 为什么是 OpenVisor

- **轻**：打开即用，不依赖希沃白板或厂商展台程序，不捆绑账号与云服务。
- **快**：采集、压缩、解码三级异步流水线 + 帧池复用，预览约 30fps 节流，不卡界面；拍照复用当前预览会话的全幅原始帧，不二次打开摄像头，JPEG 直接落盘、零重编码。
- **全**：Windows / Linux 均提供预编译包，x64 / x86 / ARM64 全覆盖，既有单文件自包含版，也有依赖运行时的轻量版。
- **自由**：GPL-3.0-or-later 开源，第三方依赖许可清单可在应用「关于」页直接查看。

## 界面预览

> 示例截图（未接入摄像头）

![OpenVisor 运行界面](docs/screenshot.jpg)

## 功能特性

**实物展台与实时预览**
- 自动枚举本机摄像头，支持手动刷新设备列表；自动过滤 Windows 下的 VFW 伪设备。
- 自动选择传感器最高分辨率档位，优先 JPEG / MJPG 零拷贝路径；预览与拍照取景一致。
- 设备被占用、格式不兼容或无摄像头时给出明确提示，无摄像头时仍可启动并展示内置示例图。

**拍照与留痕**
- 一键拍照，复用最新全幅预览帧直接落盘，保存至 `图片/OpenVisor/OpenVisor_yyyyMMdd_HHmmss.jpg`。
- 右下角拍照历史抽屉，点击照片即可全屏回看，并自动切换为对应图层。

**墨迹批注**
- 移动 / 批注 / 橡皮三种工具，12 种预设颜色、3 档笔触粗细。
- 笔迹按照片 ID 独立缓存，切换历史照片再切回，批注不丢失；橡皮面板支持一键清空当前笔迹。
- 支持鼠标与触摸屏书写，缩放平移时笔迹随画面同步变换。

**课堂友好细节**
- 启动即全屏，左下角可临时最小化；菜单内可查看「关于」与第三方开源许可、退出程序。
- 单实例运行，重复启动只唤起已有窗口，不会开出一堆进程。
- 结构化日志：控制台 + 按天滚动文件双输出，位于程序目录 `Logs/`。

## 快速开始

### 下载安装（推荐）

直接下载 [最新版本 Release](https://github.com/Gueder798/OpenVisor/releases/latest)，解压后运行 `OpenVisor.exe`（Linux 版运行对应可执行文件）即可，无需安装。

| 平台 | 推荐包 | 说明 |
|---|---|---|
| Windows x64（大多数教室电脑） | `OpenVisor-1.0.1-win-x64-self-contained.zip` | 自包含运行时，免装 .NET |
| Windows x86 / ARM64 | `OpenVisor-1.0.1-win-{x86,arm64}-self-contained.zip` | 同上，按 CPU 选择 |
| Linux x64 / ARM64 | `OpenVisor-1.0.1-linux-{x64,arm64}-self-contained.zip` | 需要 Wayland / X11 桌面环境 |

每个平台同时提供 `framework-dependent` 轻量包（体积更小，需预装 [.NET 10 运行时](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)）。

### 从源码构建

环境要求：[.NET 10 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)；没有摄像头也能启动（显示空状态提示）。

```bash
# 构建
dotnet build OpenVisor.slnx -c Release

# 运行
dotnet run --project OpenVisor/OpenVisor.csproj

# 发布（Windows x64 自包含）
dotnet publish OpenVisor/OpenVisor.csproj -c Release -r win-x64 --self-contained
```

> `Directory.Build.props` 中有从 git tag 读取版本号的构建目标：HEAD 恰好指向 `x.y.z` 形式的 tag 时自动采用该版本，否则安全回退到 `0.0.1`。推送 tag 会由 GitHub Actions 自动生成 10 个平台的压缩包并创建 Release。

## 课堂里怎么用

1. **实物 / 试卷展台**：接上高拍仪或 USB 摄像头 → 启动 OpenVisor 进入全屏 → 把试卷、书本、实验器材放到镜头下，大屏实时展示。
2. **边展示边讲解**：选「批注」直接在画面上圈画重点，换颜色、换粗细；讲完点「拍照」存下这一页，右下角抽屉随时回看。
3. **多页对比**：连续拍下多张资料，在拍照历史中点击切换，每张照片的批注各自独立保留，适合讲评与复盘。

## 技术栈

| 层次 | 选型 |
|---|---|
| 运行时 / 语言 | .NET 10 / C# |
| UI 框架 | Avalonia 12.2、FluentAvaloniaUI 3.1 |
| 摄像头采集 | FlashCap（DirectShow / V4L2 / AVFoundation 抽象，零拷贝取帧） |
| 墨迹画布 | Gueder798.AvaloniaInkCanvas（Skia 墨迹） |
| 架构与日志 | CommunityToolkit.Mvvm、Microsoft.Extensions.DependencyInjection、Serilog |
| 构建与发版 | GitHub Actions（CI 构建 + tag 触发多平台 Release） |

**关键词**：`视频展台` `实物展台` `高拍仪` `屏幕批注` `桌面批注` `白板软件` `教学工具` `一体机` `希沃` `鸿合` `跨平台` `Avalonia` `C#` `开源`

## 常见问题

**Q：提示「未检测到可用摄像头」？**
先点底部「设置 → 刷新设备列表」重新枚举；确认系统隐私设置已允许应用访问摄像头，且摄像头未被希沃白板、OBS、腾讯会议等程序独占。

**Q：摄像头枚举到了，但打不开预览？**
通常是设备被其他程序占用，或所选视频格式不受支持；关闭占用程序后重启 OpenVisor 即可。错误详情可在程序目录 `Logs/` 中查看。

**Q：没有摄像头能试用吗？**
可以。应用仍可启动，会显示空状态提示，并加载内置示例图，方便先熟悉批注与拍照交互。

**Q：批注会被保存到照片里吗？**
拍照保存的是摄像头原始画面；笔迹以图层形式按照片独立缓存在内存中，可在回看时继续讲解，切换照片不会丢失。

## 项目结构

```
OpenVisor/
├── OpenVisor.slnx                 # 解决方案
├── Directory.Build.props          # 全局版本设置
└── OpenVisor/
    ├── Program.cs                 # 入口、单实例控制、Avalonia 启动配置
    ├── App.axaml / App.axaml.cs   # 应用资源与 DI 容器初始化
    ├── ServiceCollectionExtensions.cs
    ├── Contracts/                 # 工具模式与消息契约
    ├── Services/                  # FlashCap 摄像头服务、帧缓冲池、预览帧压缩
    ├── ViewModels/                # MainViewModel、ViewModelBase
    ├── Views/                     # MainWindow 及墨迹交互逻辑
    ├── Controls/                  # 图标、橡皮视图、页面切换等自定义控件
    ├── Helpers/                   # 图标字体、截图辅助
    ├── Logging/AppLogging.cs      # Serilog 日志工厂
    ├── Scripts/GenerateThirdPartyLicenses.cs  # MSBuild 内联任务：从 NuGet 依赖生成许可清单
    ├── Assets/                    # 图标、字体、示例图、第三方许可清单
    └── OpenVisor.csproj
```

## 参与贡献

欢迎提交 Issue 反馈问题、建议功能，也欢迎 Pull Request 改进代码与文档。如果你在真实课堂里试用过，非常欢迎分享使用体验与截图——这能帮更多老师判断它是否适合自己班的设备。

## 相关项目

- [Awesome IWB](https://github.com/awesome-iwb/awesome-iwb) — 中小学一体机 / 数字白板开源软件推荐清单与知识手册（官网：[aiwb.smart-teach.cn](https://aiwb.smart-teach.cn)）
- [ShowWrite](https://github.com/SECTL/ShowWrite) — 面向希沃展台与直播教学的功能更完整的视频展台方案；OpenVisor 更偏向轻量、跨平台的开箱即用场景

## 开源许可

本项目源码采用 **GNU General Public License v3.0（或更高版本）（GPL-3.0-or-later）** 发布，你可以自由使用、修改和重新分发，但须遵守 GPLv3 全部条款。

```
Copyright (c) 2026 Gueder798
```

字体资源协议另见 `Assets/Fonts/Text/LICENSE.txt`（HarmonyOS_Sans_SC_* 系列字体暂未启用，为后续扩展预留）。源码的 GPL-3.0-or-later 与第三方依赖各自的许可证相互独立，第三方库条款以其自身声明为准，完整清单见 `Assets/ThirdPartyLicenses.json` 与应用「关于」页。
