// SPDX-License-Identifier: GPL-3.0-or-later
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Extensions.Logging;
using System;
using System.IO;

namespace OpenVisor.Logging;

/// <summary>
/// 应用日志统一入口：以 Serilog 作为底层实现，通过 <see cref="SerilogLoggerFactory"/>
/// 暴露为 MEL（Microsoft.Extensions.Logging）的 <see cref="ILoggerFactory"/>。
/// 全应用各类型通过依赖注入获取 <see cref="ILogger{TCategoryName}"/>，不再直接使用 Serilog 静态 API。
/// </summary>
internal static class AppLogging
{
    private const string OutputTemplate =
        "[{Timestamp:yyyy-MM-dd HH:mm:ss.fff} {Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}";

    private static readonly Lazy<ILoggerFactory> FactoryLazy = new(CreateFactory);

    /// <summary>
    /// 全应用共享的 MEL 日志工厂。首次访问时创建，供 Program 启动日志与 DI 容器共用同一管道。
    /// </summary>
    internal static ILoggerFactory Factory => FactoryLazy.Value;

    /// <summary>
    /// 创建指定类型的 MEL 日志器（用于 Program 等尚未建立 DI 容器的启动阶段）。
    /// </summary>
    internal static ILogger<T> CreateLogger<T>() => Factory.CreateLogger<T>();

    private static ILoggerFactory CreateFactory()
    {
        var logDirectory = Path.Combine(AppContext.BaseDirectory, "Logs");
        Directory.CreateDirectory(logDirectory);

        var serilogLogger = new LoggerConfiguration()
            .MinimumLevel.Debug()
            .Enrich.FromLogContext()
            .WriteTo.Async(a => a.Console(outputTemplate: OutputTemplate))
            .WriteTo.Async(a => a.File(
                Path.Combine(logDirectory, "log-.txt"),
                rollingInterval: RollingInterval.Day,
                outputTemplate: OutputTemplate,
                shared: true))
            .CreateLogger();

        return new SerilogLoggerFactory(serilogLogger, dispose: true);
    }

    /// <summary>
    /// 释放日志工厂并刷新异步 sink 中尚未落盘的日志，应在进程退出前调用。
    /// </summary>
    internal static void CloseAndFlush()
    {
        if (FactoryLazy.IsValueCreated && FactoryLazy.Value is IDisposable disposable)
            disposable.Dispose();
    }
}
