using System;
using System.Configuration;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Web.Http;
using System.Web.Http.Controllers;
using System.Web.Http.Dispatcher;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json.Serialization;
using Owin;
using Swashbuckle.Application;
using TravelSkyPnrRt.Api.Logging;
using TravelSkyPnrRt.Core.Models;
using TravelSkyPnrRt.Core.Parsing;
using TravelSkyPnrRt.Core.Parsing.TravelSky;

namespace TravelSkyPnrRt.Api;

/// <summary>OWIN 启动配置：路由、JSON 格式、日志中间件。</summary>
public sealed class Startup
{
    public const int MaxTextLength = 50_000;

    public static HttpConfiguration CreateConfiguration(bool mask, IPnrParser? parser = null, bool swaggerEnabled = true)
    {
        var config = new HttpConfiguration();
        config.MapHttpAttributeRoutes();

        // 保持 PascalCase 属性名；枚举输出中文（EnumMember）；中文不转义
        var json = config.Formatters.JsonFormatter.SerializerSettings;
        json.ContractResolver = new DefaultContractResolver();
        json.Converters.Add(new StringEnumConverter());

        config.Services.Replace(typeof(IHttpControllerActivator), new ParserActivator(parser ?? new TravelSkyRtParser()));
        config.MessageHandlers.Add(new PnrLoggingHandler(mask));

        if (swaggerEnabled)
        {
            config
                .EnableSwagger(ConfigureSwagger)
                .EnableSwaggerUi();
        }
        return config;
    }

    private static void ConfigureSwagger(SwaggerDocsConfig swagger)
    {
        swagger.SingleApiVersion("v1", "TravelSkyPnrRt API")
            .Description("PNR 解析接口（目前支持中航信 RT）。UI 地址 /swagger/index（自动跳转 /swagger/ui/index）");
        var xml = FindXmlComments();
        if (xml != null)
            swagger.IncludeXmlComments(xml);
        swagger.OperationFilter<Swagger.PlainTextBodyFilter>();
        swagger.ResolveConflictingActions(desc => desc.First());
    }

    /// <summary>定位 XML 注释：IIS 部署在 bin 目录；找不到时 Swagger 仍可正常出文档（只是没有注释说明）。</summary>
    public static string? FindXmlComments()
    {
        var name = typeof(Startup).Assembly.GetName().Name + ".xml";
        var baseDir = AppDomain.CurrentDomain.BaseDirectory;
        var candidates = new[]
        {
            System.IO.Path.Combine(baseDir, name),
            System.IO.Path.Combine(baseDir, "bin", name),
            System.IO.Path.GetDirectoryName(typeof(Startup).Assembly.Location) is { Length: > 0 } asmDir
                ? System.IO.Path.Combine(asmDir, name)
                : null,
        };
        return candidates.FirstOrDefault(System.IO.File.Exists);
    }

    /// <summary>OWIN 启动入口。自托管（WebApp.Start）与 IIS（owin:AppStartup）都经由此处。</summary>
    public void Configuration(IAppBuilder app) => Setup(app);

    private static void Setup(IAppBuilder app)
    {
        var mask = ReadAppSetting("PnrLog:Mask", defaultValue: true);
        var swagger = ReadAppSetting("Swagger:Enabled", defaultValue: true);
        var parser = new TravelSkyRtParser();
        var config = CreateConfiguration(mask, parser, swagger);

        // Swagger UI 入口收敛：去掉 /ui/ 层级的访问地址统一 302 到 Swashbuckle 实际页面 /swagger/ui/index
        // （Swashbuckle.Core 5.6 的 UI 页面与静态资源都硬编码挂在 swagger/ui/ 下，无法用配置改前缀）
        app.Use(async (context, next) =>
        {
            var path = context.Request.Path.Value?.TrimEnd('/') ?? "";
            if (swagger)
            {
                // 去掉 /ui/ 的地址：/swagger、/swagger/index、/swagger/index.html → /swagger/ui/index
                if (path == "/swagger" || path == "/swagger/index" || path == "/swagger/index.html")
                {
                    context.Response.StatusCode = 302;
                    context.Response.Headers["Location"] = "/swagger/ui/index";
                    return;
                }
                // 旧地址 /swagger/ui、/swagger/ui/index.html 一并归一
                if (path == "/swagger/ui" || path == "/swagger/ui/index.html")
                {
                    context.Response.StatusCode = 302;
                    context.Response.Headers["Location"] = "/swagger/ui/index";
                    return;
                }
            }
            await next();
        });
        app.UseWebApi(config);
    }

    public static string ReadLogDirectory() =>
        ConfigurationManager.AppSettings["PnrLog:Directory"] ?? "logs";

    public static bool ReadAppSetting(string key, bool defaultValue) =>
        bool.TryParse(ConfigurationManager.AppSettings[key], out var value) ? value : defaultValue;
}

/// <summary>把解析器提供给控制器（简单起见不做完整 DI 容器）。</summary>
public sealed class ParserActivator : IHttpControllerActivator
{
    private readonly IPnrParser _parser;

    public ParserActivator(IPnrParser parser) => _parser = parser;

    public System.Web.Http.Controllers.IHttpController Create(
        HttpRequestMessage request, HttpControllerDescriptor controllerDescriptor, Type controllerType)
    {
        if (controllerType == typeof(PnrController))
            return new PnrController(_parser, Startup.ReadAppSetting("Swagger:Enabled", defaultValue: true));
        return (System.Web.Http.Controllers.IHttpController)Activator.CreateInstance(controllerType);
    }
}
