using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TravelSkyPnrRt.Api.Logging;

/// <summary>
/// 记录 /api 请求的入参、出参和错误，三者用同一个 RequestId 关联。
/// 错误包括：异常、4xx/5xx 状态码、解析告警（附原文，便于据此改进解析规则）。
/// </summary>
public sealed partial class PnrLoggingMiddleware(
    RequestDelegate next, ILogger<PnrLoggingMiddleware> logger, IConfiguration configuration)
{
    private const int MaxLoggedBytes = 256 * 1024;
    private readonly bool _mask = configuration.GetValue("PnrLog:Mask", true);

    public async Task InvokeAsync(HttpContext context)
    {
        if (!context.Request.Path.StartsWithSegments("/api"))
        {
            await next(context);
            return;
        }

        var id = context.TraceIdentifier;
        var watch = Stopwatch.StartNew();
        var input = Mask(await ReadRequestAsync(context.Request));
        logger.LogInformation("{LogKind} RequestId={RequestId} {Method} {Path}\n{Body}",
            "request", id, context.Request.Method, context.Request.Path.Value, input);

        // 先写入内存，才能拿到返回内容
        var original = context.Response.Body;
        using var buffer = new MemoryStream();
        context.Response.Body = buffer;
        try
        {
            await next(context);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "{LogKind} RequestId={RequestId} 处理异常\n{Body}", "error", id, input);
            var status = ex is BadHttpRequestException bad ? bad.StatusCode : StatusCodes.Status500InternalServerError;
            buffer.SetLength(0);
            context.Response.Clear();
            await Results.Problem("请求处理失败", statusCode: status).ExecuteAsync(context);
        }
        finally
        {
            context.Response.Body = original;
        }

        var output = Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
        var code = context.Response.StatusCode;
        logger.LogInformation("{LogKind} RequestId={RequestId} Status={Status} Elapsed={Elapsed}ms\n{Body}",
            "response", id, code, watch.ElapsedMilliseconds, Mask(output));

        var warnings = ReadWarnings(output);
        if (code >= 400 || warnings.Length > 0)
        {
            var reason = code >= 400 ? Mask(output) : Mask(string.Join('\n', warnings));
            logger.LogWarning("{LogKind} RequestId={RequestId} Status={Status}\n--- 原因 ---\n{Reason}\n--- 原文 ---\n{Body}",
                "error", id, code, reason, input);
        }

        buffer.Position = 0;
        await buffer.CopyToAsync(original, context.RequestAborted);
    }

    /// <summary>读取请求体；JSON 请求把 text 字段还原成多行原文，方便阅读和复现。</summary>
    private static async Task<string> ReadRequestAsync(HttpRequest request)
    {
        request.EnableBuffering();
        var bytes = new byte[MaxLoggedBytes];
        var length = await request.Body.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false);
        request.Body.Position = 0;
        var body = Encoding.UTF8.GetString(bytes, 0, length);

        if (!request.HasJsonContentType()) return body;
        try
        {
            using var json = JsonDocument.Parse(body);
            if (json.RootElement.ValueKind != JsonValueKind.Object) return body;

            var text = "";
            var others = new List<string>();
            foreach (var property in json.RootElement.EnumerateObject())
            {
                if (property.Name.Equals("text", StringComparison.OrdinalIgnoreCase) && property.Value.ValueKind == JsonValueKind.String)
                    text = property.Value.GetString()!;
                else
                    others.Add($"{property.Name}={property.Value}");
            }
            return others.Count == 0 ? text : $"[{string.Join(", ", others)}]\n{text}";
        }
        catch (JsonException)
        {
            return body;
        }
    }

    private static string[] ReadWarnings(string output)
    {
        if (output.Length == 0) return [];
        try
        {
            using var json = JsonDocument.Parse(output);
            return json.RootElement.ValueKind == JsonValueKind.Object
                && json.RootElement.TryGetProperty("Warnings", out var warnings)
                ? warnings.EnumerateArray().Select(w => w.GetString() ?? "").ToArray()
                : [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>脱敏：6 位以上连续数字（证件号、手机号、票号等）只保留前 3 位，其余置 0，长度和格式不变。</summary>
    private string Mask(string value) =>
        _mask ? LongNumber().Replace(value, m => m.Value[..3].PadRight(m.Length, '0')) : value;

    [GeneratedRegex(@"\d{6,}")]
    private static partial Regex LongNumber();
}
