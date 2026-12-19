# OpenVisor

OpenVisor 是一个基于 [Avalonia](https://avaloniaui.net/) 的跨平台桌面工具：实时预览摄像头画面、随时拍照，并在画面上用画笔/橡皮做批注。应用以全屏方式运行，适合演示、教学讲解、屏幕标注等场景。

## 功能特性

- **摄像头实时预览**：枚举本机摄像头并持续采集，采集与解码两级节流。
- **一键拍照**：优先复用最新预览帧直接落盘，照片自动保存到「图片/OpenVisor」目录。
- **拍照历史**：右下角抽屉展示已拍照片，点击可回看。
- **墨迹批注**：移动 / 批注 / 橡皮三种工具，12 种预设颜色、3 档笔触粗细；笔迹按照片独立缓存，切换图层不丢失。
- **摄像头设置**：选择设备、刷新设备列表，枚举失败或设备被占用时有明确提示。
- **单实例运行**：重复启动只会唤起已有窗口，不会开多个进程。
- **全屏界面**：启动即全屏，左下角可最小化，菜单中可「关于 / 退出」。
- **结构化日志**：控制台 + 按天滚动文件双输出，日志位于程序目录下的 `Logs/` 文件夹。

## 使用说明

1. 启动后进入全屏界面，底部工具栏从左到右依次为：移动、批注、橡皮、拍照、设置。
2. 首次使用若未检测到摄像头，点「设置 → 刷新设备列表」重新枚举；请务必确认系统隐私设置已允许应用访问摄像头。
3. 选「批注」后可在画面上手写，点批注按钮弹出的面板可切换颜色与粗细；选「橡皮」后滑动面板底部滑块到底可清空笔迹。
4. 点「拍照」截取当前画面，照片保存到 `图片/OpenVisor/OpenVisor_yyyyMMdd_HHmmss.jpg`，右侧抽屉可回看。
5. 左下角「菜单 → 退出」关闭应用；最小化按钮可临时退出全屏。

## 项目结构

```
OpenVisor/
├── OpenVisor.slnx                 # 解决方案
├── Directory.Build.props          # 全局版本设置
└── OpenVisor/
    ├── Program.cs                 # 入口、单实例控制、Avalonia 启动配置
    ├── App.axaml / App.axaml.cs   # 应用资源与 DI 容器初始化
    ├── Logging/AppLogging.cs      # 日志工厂
    ├── Scripts/GenerateThirdPartyLicenses.cs  # MSBuild 内联任务：从 NuGet 依赖生成许可清单
    ├── Assets/ThirdPartyLicenses.json  # 自动生成的许可清单
    ├── ServiceCollectionExtensions.cs
    ├── Services/                  # 摄像头服务、帧缓冲池
    ├── ViewModels/                # MainViewModel、ViewModelBase
    ├── Views/                     # MainWindow 及交互逻辑
    ├── Controls/                  # 图标、页面切换等自定义控件
    ├── Helpers/                   # 图标字体、截图辅助
    ├── Assets/                    # 图标、字体、示例图
    ├── Properties/Resources.resx  # 开源许可清单（已废弃）
    └── OpenVisor.csproj
```



## 构建与运行

### 环境要求

- [.NET 10 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)
- 可用的摄像头设备（没有设备时应用仍可启动，会显示空状态提示）

在仓库根目录执行：

```bash
# 构建
dotnet build OpenVisor.slnx -p:Version=1.0.0

# 运行
dotnet run --project OpenVisor/OpenVisor.csproj -p:Version=1.0.0

# 发布（Windows x64）
dotnet publish OpenVisor/OpenVisor.csproj -c Release -r win-x64 --self-contained -p:Version=1.0.0
```

> 说明：`OpenVisor/Directory.Build.props` 中有一个从 git tag 读取版本号的构建目标（HEAD 恰好指向形如 `x.y.z` 的 tag 时自动采用该 tag）。该目标会检查 `git describe` 的退出码，无 tag 或非 git 仓库时安全回退到默认版本 `0.0.1`，不会因 git 的错误输出导致构建失败。因此上面的 `-p:Version=1.0.0` 只是示例，还请留意。

## 开源许可

本项目源码采用 **GNU General Public License v3.0（或更高版本）（GPL-3.0-or-later）** 许可证进行发布，你可以自由地使用、修改和重新分发本项目，但必须遵守 GPLv3 的全部条款。

Copyright (c) 2026 Gueder798

字体资源协议另见 `Assets/Fonts/Text/LICENSE.txt`。

>说明：HarmonyOS_Sans_SC_*系列字体在本软件中还暂未使用，但仍保留以为后续工作预留接口。

> 注意：源码的 GPL-3.0-or-later 与第三方依赖各自的许可证相互独立，第三方库的许可条款以其自身声明为准。
