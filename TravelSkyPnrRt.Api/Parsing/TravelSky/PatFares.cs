using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using TravelSkyPnrRt.Api.Models;

namespace TravelSkyPnrRt.Api.Parsing.TravelSky;

/// <summary>PAT:A 运价查询结果解析（可与 RT 原文一起粘贴）。</summary>
internal static partial class PatFares
{
    /// <summary>
    /// 从原文中剥离 PAT 段并解析运价方案。PAT 行没有条目序号，不剥离会被并入上一个 RT 条目。
    /// </summary>
    /// <returns>去掉 PAT 段后的 RT 原文。</returns>
    public static string Extract(string text, PnrInfo pnr)
    {
        var rt = new StringBuilder();
        var quotes = new List<(PassengerType Type, StringBuilder Text)>();
        var type = PassengerType.Adult;
        var inPat = false;

        foreach (var line in text.ReplaceLineEndings("\n").Split('\n'))
        {
            var content = line.Trim().TrimStart('>').TrimStart();
            if (Command().Match(content) is { Success: true } command)
            {
                inPat = true;
                type = command.Groups["type"].Value switch
                {
                    "CH" or "CHD" => PassengerType.Child,
                    "IN" or "INF" => PassengerType.Infant,
                    _ => PassengerType.Adult,
                };
            }
            else if (QuoteStart().IsMatch(content))
            {
                inPat = true;
                quotes.Add((type, new StringBuilder(content)));
            }
            // 窄屏折行的 TAX/YQ/TOTAL
            else if (quotes.Count > 0 && inPat && Continuation().IsMatch(content))
            {
                quotes[^1].Text.Append(' ').Append(content);
            }
            // SFC/SFN 提示和空行属于 PAT 段；其他内容视为回到 RT
            else if (!(inPat && (content.Length == 0 || Footer().IsMatch(content))))
            {
                inPat = false;
                rt.Append(line).Append('\n');
            }
        }

        foreach (var (quoteType, body) in quotes)
            Add(pnr, quoteType, body.ToString());
        return rt.ToString();
    }

    private static void Add(PnrInfo pnr, PassengerType type, string body)
    {
        var head = QuoteStart().Match(body);
        var quote = new FareQuote
        {
            No = int.Parse(head.Groups["no"].Value, CultureInfo.InvariantCulture),
            Type = type,
            FareBasis = head.Groups["basis"].Value.Trim() is { Length: > 0 } basis ? basis : null,
            Text = body,
        };

        foreach (Match m in Amount().Matches(body))
        {
            // 免税写法 "TEXEMPTYQ" 记为 0
            var value = m.Groups["value"].Success
                ? decimal.Parse(m.Groups["value"].Value, CultureInfo.InvariantCulture)
                : 0m;
            if (m.Groups["currency"].Success) quote.Currency ??= m.Groups["currency"].Value;
            switch (m.Groups["name"].Value)
            {
                case "FARE": quote.Fare = value; break;
                case "TAX": quote.Tax = value; break;
                case "YQ": quote.YQ = value; break;
                default: quote.Total = value; break;
            }
        }

        if (quote.Fare is null || quote.Total is null) pnr.Warnings.Add($"PAT 运价不完整: {body}");
        (pnr.FareQuotes ??= []).Add(quote);
    }

    // PAT 指令行："PAT:A"、儿童 "PAT:A*CH"、婴儿 "PAT:A*IN"
    [GeneratedRegex(@"^PAT:\s*[A-Z]?(?:\*(?<type>[A-Z]+))?")]
    private static partial Regex Command();

    // 一个运价方案的首行，如 "01 Y FARE:CNY1370.00 ..."；no 方案序号，basis 舱位/运价基础
    [GeneratedRegex(@"^(?<no>\d{2})\s+(?<basis>[^:]*?)\s*FARE:")]
    private static partial Regex QuoteStart();

    [GeneratedRegex(@"^(?:TAX|YQ|TOTAL):")]
    private static partial Regex Continuation();

    [GeneratedRegex(@"^<?\s*SF[CN]:")]
    private static partial Regex Footer();

    // 金额项："FARE:CNY1370.00"、"YQ:TEXEMPTYQ"、"TOTAL:1420.00"
    [GeneratedRegex(@"\b(?<name>FARE|TAX|YQ|TOTAL):\s*(?:(?<currency>[A-Z]{3})?\s*(?<value>\d+(?:\.\d+)?)|TEXEMPT[A-Z]{2})")]
    private static partial Regex Amount();
}
