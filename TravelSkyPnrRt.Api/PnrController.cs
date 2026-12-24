using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using System.Web.Http;
using TravelSkyPnrRt.Core.Models;
using TravelSkyPnrRt.Core.Parsing;

namespace TravelSkyPnrRt.Api;

/// <summary>PNR 解析接口。</summary>
public sealed class PnrController : ApiController
{
    private static readonly Dictionary<GdsType, string> GdsNames = new()
    {
        [GdsType.TravelSky] = "TravelSky",
        [GdsType.Amadeus] = "Amadeus",
        [GdsType.Sabre] = "Sabre",
        [GdsType.Galileo] = "Galileo",
    };

    private readonly IPnrParser _parser;

    public PnrController(IPnrParser parser) { _parser = parser; }

    public PnrController(IPnrParser parser, bool swaggerEnabled) { _parser = parser; }

    /// <summary>解析 PNR（JSON）。请求体：{ "text": "...", "source": "Auto", "referenceDate": "2026-12-22" }，后两项可省略。</summary>
    [HttpPost, Route("api/pnr/parse")]
    public IHttpActionResult ParseJson([FromBody] ParseRequest request)
    {
        request ??= new ParseRequest();
        return Execute(request.Text, request.Source, request.ReferenceDate);
    }

    /// <summary>解析 PNR（直接粘贴 RT 原文，text/plain）。</summary>
    [HttpPost, Route("api/pnr/parse/text")]
    public async Task<IHttpActionResult> ParseText()
    {
        // 与主分支一致：最多读取 MaxTextLength+1 字符，防止超大报文占用内存
        var stream = await Request.Content.ReadAsStreamAsync();
        var buffer = new char[Startup.MaxTextLength + 1];
        var total = 0;
        var readBuffer = new char[8192];
        using (var reader = new System.IO.StreamReader(stream, System.Text.Encoding.UTF8))
        {
            while (total < buffer.Length)
            {
                var read = reader.Read(readBuffer, 0, Math.Min(readBuffer.Length, buffer.Length - total));
                if (read == 0) break;
                Array.Copy(readBuffer, 0, buffer, total, read);
                total += read;
            }
        }
        return Execute(new string(buffer, 0, total), GdsType.Auto, null);
    }

    private IHttpActionResult Execute(string? text, GdsType source, DateTime? referenceDate)
    {
        if (string.IsNullOrWhiteSpace(text))
            return Problem("PNR 文本不能为空", (HttpStatusCode)400);
        if (text!.Length > Startup.MaxTextLength)
            return Problem("PNR 文本过长", (HttpStatusCode)413);

        IPnrParser? parser;
        if (source == GdsType.Auto)
        {
            parser = _parser.CanParse(text) ? _parser : null;
            if (parser is null)
                return Problem("无法识别 PNR 格式（目前仅支持中航信 RT）", (HttpStatusCode)422);
        }
        else
        {
            parser = _parser.Source == source ? _parser : null;
            if (parser is null)
                return Problem($"暂不支持 {(GdsNames.TryGetValue(source, out var name) ? name : source.ToString())} 解析", (HttpStatusCode)501);
        }

        var today = referenceDate?.Date ?? DateTime.Now.Date;
        return Ok(parser.Parse(text, today));
    }

    private IHttpActionResult Problem(string detail, HttpStatusCode status)
    {
        // net48/Newtonsoft 下用 application/json（problem+json 需要 MediaTypeMapping，不值得）
        var body = Request.CreateResponse(status, new { title = detail, status = (int)status, detail });
        return ResponseMessage(body);
    }
}

/// <summary>解析请求。</summary>
public sealed class ParseRequest
{
    /// <summary>PNR 原文。</summary>
    public string? Text { get; set; }

    /// <summary>来源系统，缺省自动识别。</summary>
    public GdsType Source { get; set; } = GdsType.Auto;

    /// <summary>推断航段年份的基准日期，缺省为今天。</summary>
    public DateTime? ReferenceDate { get; set; }
}
