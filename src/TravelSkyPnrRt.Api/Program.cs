using System.Text.Json.Serialization;
using TravelSkyPnrRt.Api.Models;
using TravelSkyPnrRt.Api.Parsing;
using TravelSkyPnrRt.Api.Parsing.TravelSky;

const int MaxTextLength = 50_000;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton<IPnrParser, TravelSkyRtParser>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.PropertyNamingPolicy = null;
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
});
builder.Services.AddProblemDetails();

var app = builder.Build();

// JSON 请求：{ "text": "...", "source": "Auto", "referenceDate": "2026-01-01" }
app.MapPost("/api/pnr/parse", (ParseRequest request, IEnumerable<IPnrParser> parsers, TimeProvider clock) =>
    Parse(request.Text, request.Source, request.ReferenceDate, parsers, clock));

// 直接粘贴 RT 原文 (text/plain)，免去 JSON 转义
app.MapPost("/api/pnr/parse/text", async (HttpRequest request, IEnumerable<IPnrParser> parsers, TimeProvider clock) =>
{
    using var reader = new StreamReader(request.Body);
    var buffer = new char[MaxTextLength + 1];
    var length = await reader.ReadBlockAsync(buffer);
    return Parse(new string(buffer, 0, length), GdsType.Auto, null, parsers, clock);
});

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

/// <param name="ReferenceDate">推断航段年份的基准日期，缺省为今天。</param>
public sealed record ParseRequest(string? Text, GdsType Source = GdsType.Auto, DateOnly? ReferenceDate = null);
