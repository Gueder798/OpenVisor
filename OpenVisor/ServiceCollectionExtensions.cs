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
            services.AddSingleton<ILoggerFactory>(AppLogging.Factory);
            services.AddLogging();

            services.AddSingleton<MainViewModel>();
            services.AddSingleton<MainWindow>();

            services.AddSingleton<ICameraService, CameraService>();

            return services;
        }
    }
}
