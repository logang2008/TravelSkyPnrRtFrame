using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Serilog;

using TravelSkyPnrRt.Api.Logging;
using static TravelSkyPnrRt.Api.Logging.PnrLogging;

namespace TravelSkyPnrRt.Api.Logging;

/// <summary>
/// 记录 /api 请求的入参、出参和错误，三者用同一个 RequestId 关联。
/// 错误包括：异常、4xx/5xx 状态码、解析告警（附原文，便于据此改进解析规则）。
/// net48 版实现为 Web API 的 DelegatingHandler：自托管与内存服务器（测试）都能用。
/// </summary>
public sealed class PnrLoggingHandler : DelegatingHandler
{
    private const int MaxLoggedBytes = 256 * 1024;
    private readonly bool _mask;
    private static int _counter;

    public PnrLoggingHandler(bool mask)
    {
        _mask = mask;
        // InnerHandler 由 HttpServer / 调用方注入，这里留空
    }

    public PnrLoggingHandler(HttpMessageHandler innerHandler, bool mask)
    {
        _mask = mask;
        InnerHandler = innerHandler;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.RequestUri is null || !request.RequestUri.AbsolutePath.StartsWith("/api", StringComparison.OrdinalIgnoreCase))
            return await base.SendAsync(request, cancellationToken);

        var id = $"{DateTime.UtcNow:yyyyMMddHHmmssfff}-{System.Threading.Interlocked.Increment(ref _counter):x}";
        var watch = Stopwatch.StartNew();
        var input = Mask(await ReadRequestAsync(request));
        Log.Information("{LogKind} RequestId={RequestId} {Method} {Path}\n{Body}",
            "request", id, request.Method, request.RequestUri.PathAndQuery, input);

        HttpResponseMessage response;
        try
        {
            response = await base.SendAsync(request, cancellationToken);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "{LogKind} RequestId={RequestId} 处理异常\n{Body}", "error", id, input);
            response = request.CreateResponse(HttpStatusCode.InternalServerError, Problem("请求处理失败", 500));
        }

        var output = response.Content is null
            ? ""
            : await ReadResponseAsync(response);

        var code = (int)response.StatusCode;
        Log.ForContext(Kind, "response").Information(
            "{LogKind} RequestId={RequestId} Status={Status} Elapsed={Elapsed}ms\n{Body}",
            "response", id, code, watch.ElapsedMilliseconds, Mask(output));

        var warnings = ReadWarnings(output);
        if (code >= 400 || warnings.Length > 0)
        {
            var reason = code >= 400 ? Mask(output) : Mask(string.Join("\n", warnings));
            Log.ForContext(Kind, "error").Warning(
                "{LogKind} RequestId={RequestId} Status={Status}\n--- 原因 ---\n{Reason}\n--- 原文 ---\n{Body}",
                "error", id, code, reason, input);
        }

        return response;
    }

    /// <summary>读取请求体；JSON 请求把 text 字段还原成多行原文，方便阅读和复现。</summary>
    private static async Task<string> ReadRequestAsync(HttpRequestMessage request)
    {
        if (request.Content is null) return "";
        var bytes = await request.Content.ReadAsByteArrayAsync();
        if (bytes.Length > MaxLoggedBytes) bytes = bytes.Take(MaxLoggedBytes).ToArray();
        var contentType = request.Content.Headers.ContentType;
        request.Content = new ByteArrayContent(bytes);
        if (contentType is not null) request.Content.Headers.ContentType = contentType;
        var body = Encoding.UTF8.GetString(bytes);

        if (!IsJson(request.Content.Headers.ContentType)) return body;
        try
        {
            var json = JObject.Parse(body);
            if (json.Type != JTokenType.Object) return body;

            var text = "";
            var others = new List<string>();
            foreach (var property in json.Properties())
            {
                if (string.Equals(property.Name, "text", StringComparison.OrdinalIgnoreCase) && property.Value.Type == JTokenType.String)
                    text = property.Value.Value<string>()!;
                else
                    others.Add($"{property.Name}={property.Value}");
            }
            return others.Count == 0 ? text : $"[{string.Join(", ", others)}]\n{text}";
        }
        catch (Newtonsoft.Json.JsonException)
        {
            return body;
        }
    }

    /// <summary>读取响应体并替换内容（保持已读出的字节，便于日志与再次发送）。</summary>
    private static async Task<string> ReadResponseAsync(HttpResponseMessage response)
    {
        var bytes = await response.Content.ReadAsByteArrayAsync();
        if (bytes.Length > MaxLoggedBytes) bytes = bytes.Take(MaxLoggedBytes).ToArray();
        var mediaType = response.Content.Headers.ContentType;
        response.Content = new ByteArrayContent(bytes);
        if (mediaType is not null) response.Content.Headers.ContentType = mediaType;
        return Encoding.UTF8.GetString(bytes);
    }

    private static bool IsJson(MediaTypeHeaderValue? contentType) =>
        contentType is not null && contentType.MediaType?.Contains("json") == true;

    private static string[] ReadWarnings(string output)
    {
        if (output.Length == 0) return Array.Empty<string>();
        try
        {
            var json = JObject.Parse(output);
            if (json.Type != JTokenType.Object || json["Warnings"] is not JArray warnings) return Array.Empty<string>();
            return warnings.Select(w => w.Value<string>() ?? "").ToArray();
        }
        catch (Newtonsoft.Json.JsonException)
        {
            return Array.Empty<string>();
        }
    }

    /// <summary>脱敏：6 位以上连续数字（证件号、手机号、票号等）只保留前 3 位，其余置 0，长度和格式不变。</summary>
    private string Mask(string value) =>
        _mask ? LongNumber.Replace(value, m => m.Value.Substring(0, 3).PadRight(m.Length, '0')) : value;

    private static readonly Regex LongNumber = new(@"\d{6,}", RegexOptions.Compiled);

    private static object Problem(string detail, int status) =>
        new { title = detail, status, detail };
}
