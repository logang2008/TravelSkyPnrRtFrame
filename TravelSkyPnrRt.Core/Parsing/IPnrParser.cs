using System;
using TravelSkyPnrRt.Core.Models;

namespace TravelSkyPnrRt.Core.Parsing;

public interface IPnrParser
{
    GdsType Source { get; }

    /// <summary>自动识别：文本是否为本 GDS 的格式。</summary>
    bool CanParse(string text);

    // net48 没有 DateOnly，用当天 00:00 的 DateTime 表示参考日期
    PnrInfo Parse(string text, DateTime referenceDate);
}
