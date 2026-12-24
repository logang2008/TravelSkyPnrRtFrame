using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace TravelSkyPnrRt.Core.Parsing.TravelSky;

/// <summary>切分出的一个条目。</summary>
/// <param name="No">条目序号。</param>
/// <param name="Text">去掉序号后的内容。</param>
public sealed record RtItem(int No, string Text);

/// <summary>把 RT 原文按行首序号切成条目，并合并折行、去掉翻页符。</summary>
public static class RtTextSplitter
{
    // eTerm 屏幕行宽：上一行写满时，下一行视为它的折行
    private const int ScreenWidth = 79;

    // 行首条目序号，如 " 2."、"-10."（前面可带翻页符）；no 为序号
    // 序号后紧跟两位小数（"100.00/"）的是折行的金额，不是新条目
    private static readonly Regex ItemStart = new(@"^\s*[-+]?(?<no>\d{1,3})\.(?!\d{2}(?:/|CN|YQ|\s|$))", RegexOptions.Compiled);

    // 行内的乘客序号（一行多位乘客时），用于更新已见到的最大序号
    private static readonly Regex InlineNumber = new(@"(?<=^|\s|[^\x00-\x7F]|[A-Z])(\d{1,2})\.(?!\d)", RegexOptions.Compiled);

    // 整段被粘贴成一行时，在可识别的条目序号前断行
    private static readonly Regex EmbeddedItem = new(@"(?<=\s)(?=\d{1,3}\.\s*(?:(?:SSR|OSI|RMK) |(?:TL|FN|FC|FP|TN|XN)/|ARNK\b|\*?(?=\d?[A-Z])[A-Z0-9]{2}\s?\d{3,4}[A-Z]?\s+[A-Z]\d?\s))", RegexOptions.Compiled);

    // 翻页符：行尾独立的 +/-，或紧跟在乘客序号后的 +/-
    private static readonly Regex PageMarker = new(@"(?:\s+(?:[+-]|-{3,})|(?<=/P\d{1,2})[+-]+)$", RegexOptions.Compiled);

    // 终端控制序列残留（ESC b 或解码失败后的 U+FFFD b）
    private static readonly Regex EscapeResidue = new(@"[\x1B\uFFFD]B", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // 控制字符、乱码替换符、全角/不换行空格和制表符，统一换成空格
    private static readonly Regex Blank = new(@"[\x00-\x08\x0B-\x1F\uFFFD\u3000\u00A0\t]", RegexOptions.Compiled);

    /// <summary>逐行切分 RT 原文，容忍折行、缺序号、整段粘贴成一行等情况。</summary>
    public static List<RtItem> Split(string text)
    {
        var items = new List<RtItem>();
        var buffer = new StringBuilder();
        var previousLine = "";
        var no = 0;
        var lastNo = 0;
        var inNames = true;
        var started = false;

        void Flush()
        {
            if (started) items.Add(new RtItem(no, buffer.ToString().Trim()));
            buffer.Clear();
        }

        var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        foreach (var rawLine in EmbeddedItem.Replace(normalized, "\n").Split('\n'))
        {
            var line = PageMarker.Replace(Blank.Replace(EscapeResidue.Replace(rawLine, " "), " ").TrimEnd(), "").TrimEnd();
            if (line.Trim() is "" or "+" or "-") continue;

            var match = ItemStart.Match(line);
            var number = match.Success ? int.Parse(match.Groups["no"].Value) : 0;
            // 序号必须递增；跳号较多时，仅接受可识别类型的条目。团队记录以 0. 开头
            var isStart = match.Success
                && ((number == 0 && !started)
                    || (number > lastNo
                        && (number <= lastNo + 5 || TravelSkyRtParser.IsNonNameItem(line.Substring(match.Length).Trim()))));

            if (isStart)
            {
                Flush();
                started = true;
                no = lastNo = number;
                var body = line.Substring(match.Length).Trim();
                if (inNames && items.Count > 0 && TravelSkyRtParser.IsNonNameItem(body)) inNames = false;
                buffer.Append(body);
            }
            else
            {
                var next = line.TrimStart();
                var glued = previousLine.Length >= ScreenWidth || previousLine.EndsWith("/") || next.StartsWith("/");
                // 序号单独占一行，本行才是该条目的内容
                if (started && buffer.Length == 0)
                {
                    if (TravelSkyRtParser.IsNonNameItem(next)) inNames = false;
                }
                // 序号丢失的条目：按内容识别
                else if (!glued && TravelSkyRtParser.IsNonNameItem(next))
                {
                    Flush();
                    started = true;
                    no++;
                    inNames = false;
                }
                else if (!started)
                {
                    if (!TravelSkyRtParser.IsUnnumberedName(next)) continue;
                    started = true;
                    no = 1;
                }
                else if (!glued)
                {
                    buffer.Append(' ');
                }
                buffer.Append(next);
            }

            // 一行内可能有多个乘客序号："1.张三 2.李四"
            if (inNames)
            {
                foreach (Match inline in InlineNumber.Matches(line))
                    lastNo = Math.Max(lastNo, int.Parse(inline.Groups[1].Value));
            }

            previousLine = line;
        }

        Flush();
        return items;
    }
}
