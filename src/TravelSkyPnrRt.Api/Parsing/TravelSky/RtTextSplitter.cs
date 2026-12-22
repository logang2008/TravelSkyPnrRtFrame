using System.Text;
using System.Text.RegularExpressions;

namespace TravelSkyPnrRt.Api.Parsing.TravelSky;

public sealed record RtItem(int No, string Text);

/// <summary>把 RT 原文按行首序号切成条目，并合并折行、去掉翻页符。</summary>
public static partial class RtTextSplitter
{
    private const int ScreenWidth = 79;

    // 序号后紧跟两位小数（"100.00/"）的是折行的金额，不是新条目
    [GeneratedRegex(@"^\s*[-+]?(?<no>\d{1,3})\.(?!\d{2}(?:/|CN|YQ|\s|$))")]
    private static partial Regex ItemStart();

    [GeneratedRegex(@"(?<=^|\s|[^\x00-\x7F]|[A-Z])(\d{1,2})\.(?!\d)")]
    private static partial Regex InlineNumber();

    // 整段被粘贴成一行时，在可识别的条目序号前断行
    [GeneratedRegex(@"(?<=\s)(?=\d{1,3}\.\s*(?:(?:SSR|OSI|RMK) |(?:TL|FN|FC|FP|TN|XN)/|ARNK\b|\*?(?=\d?[A-Z])[A-Z0-9]{2}\s?\d{3,4}[A-Z]?\s+[A-Z]\d?\s))")]
    private static partial Regex EmbeddedItem();

    // 翻页符：行尾独立的 +/-，或紧跟在乘客序号后的 +/-
    [GeneratedRegex(@"(?:\s+(?:[+-]|-{3,})|(?<=/P\d{1,2})[+-]+)$")]
    private static partial Regex PageMarker();

    // 终端控制序列残留（ESC b 或解码失败后的 U+FFFD b）
    [GeneratedRegex(@"[\x1B\uFFFD]B", RegexOptions.IgnoreCase)]
    private static partial Regex EscapeResidue();

    [GeneratedRegex(@"[\x00-\x08\x0B-\x1F\uFFFD\u3000\u00A0\t]")]
    private static partial Regex Blank();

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

        foreach (var rawLine in EmbeddedItem().Replace(text.ReplaceLineEndings("\n"), "\n").Split('\n'))
        {
            var line = PageMarker().Replace(Blank().Replace(EscapeResidue().Replace(rawLine, " "), " ").TrimEnd(), "").TrimEnd();
            if (line.Trim() is "" or "+" or "-") continue;

            var match = ItemStart().Match(line);
            var number = match.Success ? int.Parse(match.Groups["no"].Value) : 0;
            // 序号必须递增；跳号较多时，仅接受可识别类型的条目。团队记录以 0. 开头
            var isStart = match.Success
                && ((number == 0 && !started)
                    || (number > lastNo
                        && (number <= lastNo + 5 || TravelSkyRtParser.IsNonNameItem(line[match.Length..].Trim()))));

            if (isStart)
            {
                Flush();
                started = true;
                no = lastNo = number;
                var body = line[match.Length..].Trim();
                if (inNames && items.Count > 0 && TravelSkyRtParser.IsNonNameItem(body)) inNames = false;
                buffer.Append(body);
            }
            else
            {
                var next = line.TrimStart();
                var glued = previousLine.Length >= ScreenWidth || previousLine.EndsWith('/') || next.StartsWith('/');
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
                foreach (Match inline in InlineNumber().Matches(line))
                    lastNo = Math.Max(lastNo, int.Parse(inline.Groups[1].Value));
            }

            previousLine = line;
        }

        Flush();
        return items;
    }
}
