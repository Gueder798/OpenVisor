// SPDX-License-Identifier: GPL-3.0-or-later
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenVisor.Logging;
using OpenVisor.Services;
using OpenVisor.ViewModels;
using OpenVisor.Views;

namespace OpenVisor
{
    public static class ServiceCollectionExtensions
    {
        public static IServiceCollection AddAppServices(this IServiceCollection services)
        {
            // 复用 AppLogging 的 MEL 工厂，使注入的 ILogger<T> 与启动日志共用同一 Serilog 管道。
            // 用非释放包装避免 DI 容器退出时释放共享工厂，导致 Program 收尾日志失效 / 重复释放。
            services.AddSingleton<ILoggerFactory>(_ => new NonDisposingLoggerFactory(AppLogging.Factory));
            services.AddLogging();

            services.AddSingleton<MainViewModel>();
            services.AddSingleton<MainWindow>();

            services.AddSingleton<ICameraService, CameraService>();

            return services;
        }

        /// <summary>转发日志工厂能力但不负责释放，生命周期由 AppLogging 统一管理。</summary>
        private sealed class NonDisposingLoggerFactory(ILoggerFactory inner) : ILoggerFactory
        {
            public ILogger CreateLogger(string categoryName) => inner.CreateLogger(categoryName);

            public void AddProvider(ILoggerProvider provider) => inner.AddProvider(provider);

            public void Dispose() { }
        }
    }
}
