using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using TravelSkyPnrRt.Core.Models;

namespace TravelSkyPnrRt.Core.Parsing.TravelSky;

/// <summary>PAT:A 运价查询结果解析（可与 RT 原文一起粘贴）。</summary>
internal static class PatFares
{
    /// <summary>
    /// 从原文中剥离 PAT 段并解析运价方案。PAT 行没有条目序号，不剥离会被并入上一个 RT 条目。
    /// </summary>
    /// <returns>去掉 PAT 段后的 RT 原文。</returns>
    public static string Extract(string text, PnrInfo pnr)
    {
        var rt = new StringBuilder();
        var quotes = new List<KeyValuePair<PassengerType, StringBuilder>>();
        var type = PassengerType.Adult;
        var inPat = false;

        foreach (var line in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var content = line.Trim().TrimStart('>').TrimStart();
            var command = Command.Match(content);
            if (command.Success)
            {
                inPat = true;
                switch (command.Groups["type"].Value)
                {
                    case "CH":
                    case "CHD":
                        type = PassengerType.Child;
                        break;
                    case "IN":
                    case "INF":
                        type = PassengerType.Infant;
                        break;
                    default:
                        type = PassengerType.Adult;
                        break;
                }
            }
            else if (QuoteStart.IsMatch(content))
            {
                inPat = true;
                quotes.Add(new KeyValuePair<PassengerType, StringBuilder>(type, new StringBuilder(content)));
            }
            // 窄屏折行的 TAX/YQ/TOTAL
            else if (quotes.Count > 0 && inPat && Continuation.IsMatch(content))
            {
                quotes[quotes.Count - 1].Value.Append(' ').Append(content);
            }
            // SFC/SFN 提示和空行属于 PAT 段；其他内容视为回到 RT
            else if (!(inPat && (content.Length == 0 || Footer.IsMatch(content))))
            {
                inPat = false;
                rt.Append(line).Append('\n');
            }
        }

        foreach (var quote in quotes)
            Add(pnr, quote.Key, quote.Value.ToString());
        return rt.ToString();
    }

    private static void Add(PnrInfo pnr, PassengerType type, string body)
    {
        var head = QuoteStart.Match(body);
        var basis = head.Groups["basis"].Value.Trim();
        var quote = new FareQuote
        {
            No = int.Parse(head.Groups["no"].Value, CultureInfo.InvariantCulture),
            Type = type,
            FareBasis = basis.Length > 0 ? basis : null,
            Text = body,
        };

        foreach (Match m in Amount.Matches(body))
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
        if (pnr.FareQuotes is null) pnr.FareQuotes = new List<FareQuote>();
        pnr.FareQuotes.Add(quote);
    }

    // PAT 指令行："PAT:A"、儿童 "PAT:A*CH"、婴儿 "PAT:A*IN"
    private static readonly Regex Command = new(@"^PAT:\s*[A-Z]?(?:\*(?<type>[A-Z]+))?", RegexOptions.Compiled);

    // 一个运价方案的首行，如 "01 Y FARE:CNY1370.00 ..."；no 方案序号，basis 舱位/运价基础
    private static readonly Regex QuoteStart = new(@"^(?<no>\d{2})\s+(?<basis>[^:]*?)\s*FARE:", RegexOptions.Compiled);

    private static readonly Regex Continuation = new(@"^(?:TAX|YQ|TOTAL):", RegexOptions.Compiled);

    private static readonly Regex Footer = new(@"^<?\s*SF[CN]:", RegexOptions.Compiled);

    // 金额项："FARE:CNY1370.00"、"YQ:TEXEMPTYQ"、"TOTAL:1420.00"
    private static readonly Regex Amount = new(@"\b(?<name>FARE|TAX|YQ|TOTAL):\s*(?:(?<currency>[A-Z]{3})?\s*(?<value>\d+(?:\.\d+)?)|TEXEMPT[A-Z]{2})", RegexOptions.Compiled);
}
