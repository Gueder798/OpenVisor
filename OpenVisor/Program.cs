// SPDX-License-Identifier: GPL-3.0-or-later
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Microsoft.Extensions.Logging;
using OpenVisor.Logging;
using System;
using System.IO.Pipes;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace OpenVisor;

/// <summary>
/// 应用入口：负责单实例控制与 Avalonia 桌面应用启动配置。
/// </summary>
sealed class Program
{
    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    /// <summary>
    /// 程序入口：抢占单实例所有权后启动应用；后续实例仅通知主实例激活窗口并退出。
    /// </summary>
    /// <param name="args">命令行参数。</param>
    [STAThread]
    public static void Main(string[] args)
    {
        var logger = AppLogging.CreateLogger<Program>();

        // 单实例：第二个进程只通知已有窗口激活，然后退出。
        if (!SingleInstance.TryAcquire())
        {
            logger.LogInformation("检测到已有实例，本进程仅通知其激活窗口后退出");
            SingleInstance.NotifyExistingInstance();
            AppLogging.CloseAndFlush();
            return;
        }

        SingleInstance.StartListener();
        try
        {
            logger.LogInformation("OpenVisor启动...");
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        catch(Exception ex)
        {
            logger.LogError(ex, "程序意外终止");
        }
        finally
        {
            SingleInstance.StopListener();
            logger.LogInformation("OpenVisor退出...");
            AppLogging.CloseAndFlush();
        }
    }

    /// <summary>
    /// 构建并配置 Avalonia 应用（视觉设计器也会调用，请勿删除）。
    /// </summary>
    /// <returns>配置完成的 <see cref="AppBuilder"/>。</returns>
    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithInterFont()
            .UseWaylandWithFallback()
            .With(new SkiaOptions
            {
                MaxGpuResourceSizeBytes = 256 * 1024 * 1024
            })
            .With(new Win32PlatformOptions
            {
                RenderingMode = [Win32RenderingMode.AngleEgl, Win32RenderingMode.Software],
                CompositionMode = [Win32CompositionMode.WinUIComposition, Win32CompositionMode.DirectComposition]
            })
            .LogToTrace();
}

/// <summary>
/// 基于命名 Mutex + NamedPipe 的单实例保障：Mutex 决定谁是主实例，Pipe 用于让后续进程通知主实例激活窗口。
/// 名称按当前用户隔离，避免多用户会话互相抢占。
/// </summary>
internal static class SingleInstance
{
    private static readonly ILogger Logger = AppLogging.Factory.CreateLogger("OpenVisor.SingleInstance");

    private static readonly string Scope = new string(Environment.UserName.Where(char.IsLetterOrDigit).ToArray()) is { Length: > 0 } scope
        ? scope
        : "default";

    private static readonly string MutexName = $"OpenVisor.SingleInstance.{Scope}";
    private static readonly string PipeName = $"OpenVisor.SingleInstance.{Scope}";

    private static Mutex? _mutex;
    private static CancellationTokenSource? _listenerCts;
    private static Task? _listenerTask;

    /// <summary>尝试获取单实例所有权；返回 false 表示已有实例在运行。</summary>
    public static bool TryAcquire()
    {
        _mutex = new Mutex(true, MutexName, out var createdNew);
        Logger.LogInformation("单实例所有权获取：createdNew={CreatedNew}, mutex={MutexName}", createdNew, MutexName);
        return createdNew;
    }

    /// <summary>启动 Pipe 监听，收到通知时把已有主窗口切到前台。</summary>
    public static void StartListener()
    {
        _listenerCts = new CancellationTokenSource();
        var token = _listenerCts.Token;
        _listenerTask = Task.Run(() => ListenAsync(token));
    }

    /// <summary>循环监听命名管道：每次收到连接即视为激活请求，调用主窗口激活逻辑。</summary>
    private static async Task ListenAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(
                    PipeName,
                    PipeDirection.In,
                    1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous);

                // 连接建立本身就是激活信号；不读取任何负载，避免半包/误读。
                await server.WaitForConnectionAsync(token);

                Logger.LogInformation("收到单实例激活请求，唤起主窗口");
                ActivateMainWindow();
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                // 管道偶发异常（例如残留管道文件）不应导致进程退出。
                Logger.LogWarning(ex, "单实例管道监听出现偶发异常，200ms 后重试");
                await Task.Delay(200, token);
            }
        }
    }

    /// <summary>在 UI 线程上恢复并激活已有主窗口（若最小化则先还原）。</summary>
    private static void ActivateMainWindow()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop) return;

            var window = desktop.MainWindow;
            if (window is null) return;

            if (window.WindowState == WindowState.Minimized)
                window.WindowState = WindowState.Normal;

            window.Activate();
        });
    }

    /// <summary>通知已有实例激活窗口；主实例尚未就绪时最多等待 1.5 秒。</summary>
    public static void NotifyExistingInstance()
    {
        try
        {
            // 只建立连接作为信号，不写入负载；服务端收到连接后立即激活。
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(1500);
        }
        catch (Exception ex)
        {
            // 首实例可能正在启动，或管道不可用；单实例语义仍然成立，忽略即可。
            Logger.LogDebug(ex, "通知已有实例失败（首实例可能仍在启动），忽略");
        }
        finally
        {
            _mutex?.Dispose();
            _mutex = null;
        }
    }

    /// <summary>停止监听并释放 Mutex。</summary>
    public static void StopListener()
    {
        _listenerCts?.Cancel();
        try
        {
            _listenerTask?.Wait(TimeSpan.FromSeconds(1));
        }
        catch (Exception ex)
        {
            // 进程退出阶段忽略等待异常。
            Logger.LogDebug(ex, "停止单实例监听时等待任务超时或异常，忽略");
        }

        _listenerCts?.Dispose();
        _listenerCts = null;
        _listenerTask = null;

        _mutex?.Dispose();
        _mutex = null;
    }
}
