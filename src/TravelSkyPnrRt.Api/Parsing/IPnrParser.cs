using TravelSkyPnrRt.Api.Models;

namespace TravelSkyPnrRt.Api.Parsing;

public interface IPnrParser
{
    GdsType Source { get; }

    /// <summary>自动识别：文本是否为本 GDS 的格式。</summary>
    bool CanParse(string text);

    PnrInfo Parse(string text, DateOnly referenceDate);
}
