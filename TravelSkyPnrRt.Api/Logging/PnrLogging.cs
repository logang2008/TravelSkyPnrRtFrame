using System;
using System.Configuration;
using System.IO;
using Serilog;
using Serilog.Events;
using Serilog.Filters;

namespace TravelSkyPnrRt.Api.Logging;

/// <summary>文本日志配置：按 入(request) / 出(response) / 错误(error) 分文件，按天滚动。</summary>
public static class PnrLogging
{
    /// <summary>日志事件上区分归类的属性名。</summary>
    public const string Kind = "LogKind";

    private const string Template = "===== {Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] ====={NewLine}{Message:lj}{NewLine}{Exception}";

    /// <summary>配置 Serilog。logDirectory 为空时取程序集目录下的 logs 子目录。</summary>
    public static void Configure(string logDirectory)
    {
        var directory = logDirectory;
        if (string.IsNullOrEmpty(directory))
            directory = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "logs");

        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .Enrich.FromLogContext()
            // 报文内容只写文件，不打到控制台
            .WriteTo.Logger(l => l.Filter.ByExcluding(e => e.Properties.ContainsKey(Kind)).WriteTo.Console())
            .WriteTo.Logger(l => WriteToFile(
                l.Filter.ByIncludingOnly(Matching.WithProperty(Kind, "request")), directory, "request"))
            .WriteTo.Logger(l => WriteToFile(
                l.Filter.ByIncludingOnly(Matching.WithProperty(Kind, "response")), directory, "response"))
            // 错误日志同时收集框架自身的告警和异常
            .WriteTo.Logger(l => WriteToFile(
                l.Filter.ByIncludingOnly(e => e.Level >= LogEventLevel.Warning), directory, "error"))
            .CreateLogger();
    }

    private static LoggerConfiguration WriteToFile(LoggerConfiguration logger, string directory, string name) =>
        logger.WriteTo.File(
            Path.Combine(directory, $"{name}-.log"),
            outputTemplate: Template,
            rollingInterval: RollingInterval.Day,
            fileSizeLimitBytes: 50 * 1024 * 1024,
            rollOnFileSizeLimit: true,
            retainedFileCountLimit: 30,
            buffered: false);
}
