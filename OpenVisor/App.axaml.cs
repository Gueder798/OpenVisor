// SPDX-License-Identifier: GPL-3.0-or-later
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenVisor.ViewModels;
using OpenVisor.Views;

namespace OpenVisor;

/// <summary>
/// Avalonia 应用入口：加载 XAML 资源，并在桌面生命周期启动时创建主窗口。
/// </summary>
public partial class App : Application
{
    /// <summary>
    /// 应用的 Service 集合。
    /// </summary>
    public static IServiceCollection Services { get; private set; } = null!;

    /// <summary>应用级依赖注入容器，桌面生命周期退出时统一释放单例资源。</summary>
    private ServiceProvider? _serviceProvider;

    /// <summary>
    /// 加载应用的 XAML 资源（由 Avalonia 生成器调用）。
    /// </summary>
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    /// <summary>
    /// 框架初始化完成后，为经典桌面应用创建主窗口并绑定主视图模型。
    /// </summary>
    public override void OnFrameworkInitializationCompleted()
    {
        Services = new ServiceCollection();
        Services = ServiceCollectionExtensions.AddAppServices(Services);
        _serviceProvider = Services.BuildServiceProvider();
        var provider = _serviceProvider;
        var logger = provider.GetRequiredService<ILogger<App>>();
        logger.LogInformation("依赖注入容器已构建，开始创建主窗口");

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = provider.GetService<MainWindow>();
            desktop.Exit += (_, _) => DisposeServices();
            logger.LogInformation("主窗口已创建：{MainWindow}", desktop.MainWindow?.GetType().Name ?? "null");
        }
        else
        {
            logger.LogWarning("当前生命周期不是经典桌面模式，未创建主窗口：{Lifetime}",
                ApplicationLifetime?.GetType().Name ?? "null");
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>释放依赖注入容器中的单例资源（幂等）。</summary>
    private void DisposeServices()
    {
        var provider = _serviceProvider;
        _serviceProvider = null;
        provider?.Dispose();
    }
}