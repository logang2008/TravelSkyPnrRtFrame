using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;
using Serilog;
using TravelSkyPnrRt.Api.Logging;
using TravelSkyPnrRt.Api.Models;
using TravelSkyPnrRt.Api.Parsing;
using TravelSkyPnrRt.Api.Parsing.TravelSky;
using TravelSkyPnrRt.Api.Swagger;

const int MaxTextLength = 50_000;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton<IPnrParser, TravelSkyRtParser>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.ConfigureHttpJsonOptions(o => ConfigureJson(o.SerializerOptions));
// Swashbuckle 生成文档结构时读取的是 MVC 的 JSON 选项，需保持一致
builder.Services.Configure<Microsoft.AspNetCore.Mvc.JsonOptions>(o => ConfigureJson(o.JsonSerializerOptions));
builder.Services.AddProblemDetails();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(o =>
{
    o.SwaggerDoc("v1", new() { Title = "TravelSkyPnrRt API", Version = "v1", Description = "PNR 解析接口（目前支持中航信 RT）" });
    o.IncludeXmlComments(Path.Combine(AppContext.BaseDirectory, "TravelSkyPnrRt.Api.xml"));
    o.OperationFilter<PlainTextBodyFilter>();
});
builder.Host.UseSerilog(PnrLogging.Configure);

var app = builder.Build();

if (app.Configuration.GetValue("Swagger:Enabled", true))
{
    app.UseSwagger();
    app.UseSwaggerUI();
}
app.UseMiddleware<PnrLoggingMiddleware>();

// JSON 请求：{ "text": "...", "source": "Auto", "referenceDate": "2026-01-01" }
app.MapPost("/api/pnr/parse", (ParseRequest request, IEnumerable<IPnrParser> parsers, TimeProvider clock) =>
    Parse(request.Text, request.Source, request.ReferenceDate, parsers, clock))
    .WithSummary("解析 PNR（JSON）")
    .Produces<PnrInfo>()
    .ProducesProblem(StatusCodes.Status400BadRequest)
    .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
    .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
    .ProducesProblem(StatusCodes.Status501NotImplemented);

// 直接粘贴 RT 原文 (text/plain)，免去 JSON 转义
app.MapPost("/api/pnr/parse/text", async (HttpRequest request, IEnumerable<IPnrParser> parsers, TimeProvider clock) =>
{
    using var reader = new StreamReader(request.Body);
    var buffer = new char[MaxTextLength + 1];
    var length = await reader.ReadBlockAsync(buffer);
    return Parse(new string(buffer, 0, length), GdsType.Auto, null, parsers, clock);
})
    .WithSummary("解析 PNR（直接粘贴原文）")
    .Produces<PnrInfo>()
    .ProducesProblem(StatusCodes.Status400BadRequest)
    .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
    .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

app.Run();

// 公共处理：校验长度、按 source 或自动识别选择解析器
static IResult Parse(string? text, GdsType source, DateOnly? referenceDate, IEnumerable<IPnrParser> parsers, TimeProvider clock)
{
    if (string.IsNullOrWhiteSpace(text))
        return Results.Problem("PNR 文本不能为空", statusCode: StatusCodes.Status400BadRequest);
    if (text.Length > MaxTextLength)
        return Results.Problem("PNR 文本过长", statusCode: StatusCodes.Status413PayloadTooLarge);

    var parser = source == GdsType.Auto
        ? parsers.FirstOrDefault(p => p.CanParse(text))
        : parsers.FirstOrDefault(p => p.Source == source);

    if (parser is null)
    {
        return source == GdsType.Auto
            ? Results.Problem("无法识别 PNR 格式（目前仅支持中航信 RT）", statusCode: StatusCodes.Status422UnprocessableEntity)
            : Results.Problem($"暂不支持 {source} 解析", statusCode: StatusCodes.Status501NotImplemented);
    }

    var today = referenceDate ?? DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
    return Results.Ok(parser.Parse(text, today));
}

static void ConfigureJson(JsonSerializerOptions options)
{
    options.PropertyNamingPolicy = null;
    options.Converters.Add(new JsonStringEnumConverter());
    // 中文直接输出，不转成 \uXXXX
    options.Encoder = JavaScriptEncoder.Create(UnicodeRanges.All);
}

/// <summary>解析请求。</summary>
/// <param name="Text">PNR 原文。</param>
/// <param name="Source">来源系统，缺省自动识别。</param>
/// <param name="ReferenceDate">推断航段年份的基准日期，缺省为今天。</param>
public sealed record ParseRequest(string? Text, GdsType Source = GdsType.Auto, DateOnly? ReferenceDate = null);
