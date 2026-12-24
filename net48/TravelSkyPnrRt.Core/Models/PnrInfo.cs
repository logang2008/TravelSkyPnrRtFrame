using System;
using System.Collections.Generic;
using System.Runtime.Serialization;

namespace TravelSkyPnrRt.Core.Models;

/// <summary>PNR 来源系统（GDS）。</summary>
public enum GdsType
{
    /// <summary>根据原文内容自动识别。</summary>
    Auto,
    /// <summary>中航信（eTerm），目前唯一已实现。</summary>
    TravelSky,
    /// <summary>Amadeus（待实现）。</summary>
    Amadeus,
    /// <summary>Sabre（待实现）。</summary>
    Sabre,
    /// <summary>Galileo（待实现）。</summary>
    Galileo,
}

/// <summary>乘客类型，JSON 中输出中文。</summary>
public enum PassengerType
{
    /// <summary>成人。</summary>
    [EnumMember(Value = "成人")] Adult,
    /// <summary>儿童：姓名带 CHD 后缀，或有 SSR CHLD。</summary>
    [EnumMember(Value = "儿童")] Child,
    /// <summary>婴儿：来自 XN/IN、SSR INFT 或性别为 MI/FI 的 SSR DOCS。</summary>
    [EnumMember(Value = "婴儿")] Infant,
}

/// <summary>字段块类型，即 RT 原文中一个序号条目的类别。</summary>
public enum BlockType
{
    /// <summary>姓名区：乘客姓名和 PNR 编码。</summary>
    Name,
    /// <summary>航段，含地面段 ARNK。</summary>
    Segment,
    /// <summary>婴儿项 XN/IN。</summary>
    Infant,
    /// <summary>特殊服务 SSR（证件、票号、手机号等）。</summary>
    Ssr,
    /// <summary>其他服务信息 OSI（联系方式等）。</summary>
    Osi,
    /// <summary>备注 RMK（含航司大编码）。</summary>
    Remark,
    /// <summary>票号项 TN。</summary>
    Ticket,
    /// <summary>运价项 FN。</summary>
    Price,
    /// <summary>出票时限 TL。</summary>
    TimeLimit,
    /// <summary>出票部门 Office 号。</summary>
    Office,
    /// <summary>其他未归类内容。</summary>
    Other,
}

/// <summary>PNR 解析结果。</summary>
public sealed class PnrInfo
{
    /// <summary>实际使用的解析来源。</summary>
    public GdsType Source { get; set; }

    /// <summary>PNR 编码（小编码），6 位字母数字，如 H00000。未识别到时为 null。</summary>
    public string? Code { get; set; }

    /// <summary>航空公司大编码，可能有多家航司。</summary>
    public List<AirlinePnr> AirlineCodes { get; } = new List<AirlinePnr>();

    /// <summary>出票部门 Office 号：城市三字码加 3 位数字，如 PEK000。</summary>
    public string? OfficeNumber { get; set; }

    /// <summary>出票时限（TL 项，Office 当地时间）；原文没有时为 null。</summary>
    public DateTime? TicketingTimeLimit { get; set; }

    /// <summary>是否 UATP 卡支付。</summary>
    public bool IsUATP { get; set; }

    /// <summary>航段列表，按原文顺序。</summary>
    public List<Journey> Journey { get; } = new List<Journey>();

    /// <summary>乘客列表，含婴儿。</summary>
    public List<Person> Person { get; } = new List<Person>();

    /// <summary>票价列表（成人、儿童、婴儿可能各一条）；原文没有运价时为 null。</summary>
    public List<Price>? Price { get; set; }

    /// <summary>PAT:A 运价方案（互为备选，不是按乘客累计）；原文未附 PAT 结果时为 null。</summary>
    public List<FareQuote>? FareQuotes { get; set; }

    /// <summary>票号列表，相同票号只保留一条；未出票时为 null。</summary>
    public List<TicketNumber>? TicketNumber { get; set; }

    /// <summary>原文按序号切分出的字段块。</summary>
    public List<PnrBlock> Blocks { get; } = new List<PnrBlock>();

    /// <summary>解析告警（未能解析、无法关联、缺少信息等），调用方应检查。</summary>
    public List<string> Warnings { get; } = new List<string>();
}

/// <summary>航空公司大编码。</summary>
/// <param name="Airline">航司二字码，如 CA。</param>
/// <param name="Code">该航司系统中的记录编号。</param>
public sealed record AirlinePnr(string Airline, string Code);

/// <summary>字段块：原文中的一个条目。</summary>
/// <param name="ItemNo">原文条目序号；原文缺序号时由解析器推算。</param>
/// <param name="Type">条目类别。</param>
/// <param name="Text">去掉序号、合并折行后的内容（已转半角、大写）。</param>
public sealed record PnrBlock(int ItemNo, BlockType Type, string Text);

/// <summary>航段日期输出为 DateOnly 风格（yyyy-MM-dd）。</summary>
public sealed class DateOnlyConverter : Newtonsoft.Json.Converters.IsoDateTimeConverter
{
    public const string DateOnlyFormat = "yyyy-MM-dd";

    public DateOnlyConverter() => DateTimeFormat = DateOnlyFormat;
}

/// <summary>航段。</summary>
public sealed class Journey
{
    /// <summary>航段序号，从 1 开始。</summary>
    public int RPH { get; set; }

    /// <summary>航班号（含航司二字码），如 3U8085；地面段为 "ARNK"。</summary>
    public string FlightNumber { get; set; } = "";

    /// <summary>舱位代码，如 Y、H、Q。</summary>
    public string? Combin { get; set; }

    /// <summary>起飞日期。原文无年份时按星期和参考日期推断。</summary>
    [Newtonsoft.Json.JsonConverter(typeof(DateOnlyConverter))]
    public DateTime? DepartDate { get; set; }

    /// <summary>起飞时间（当地时间），HHmm。</summary>
    public string? DepartTime { get; set; }

    /// <summary>到达日期，已按 +1、-1 跨天标记换算。</summary>
    [Newtonsoft.Json.JsonConverter(typeof(DateOnlyConverter))]
    public DateTime? ArrDate { get; set; }

    /// <summary>到达时间（当地时间），HHmm。</summary>
    public string? ArrTime { get; set; }

    /// <summary>出发机场三字码，如 CTU。</summary>
    public string? DepartCode { get; set; }

    /// <summary>到达机场三字码，如 NRT。</summary>
    public string? ArrCode { get; set; }

    /// <summary>原文航站楼字段，如 "T11"、"T2 T2"。</summary>
    public string? Terminal { get; set; }

    /// <summary>出发航站楼，如 T1；未提供时为 null。</summary>
    public string? DepartTerminal { get; set; }

    /// <summary>到达航站楼，如 T2；未提供时为 null。</summary>
    public string? ArrTerminal { get; set; }

    /// <summary>订座状态代码加人数，如 HK1（已订妥）、RR2（已证实）。</summary>
    public string? Status { get; set; }

    /// <summary>是否代码共享航班（原文航班号前带 *）。</summary>
    public bool IsCodeShare { get; set; }
}

/// <summary>乘客。</summary>
public sealed class Person
{
    /// <summary>乘客序号（P1、P2…）。婴儿为其陪同成人的序号。</summary>
    public int RPH { get; set; }

    /// <summary>姓名：中文姓名或拼音 "姓/名"，已去掉 CHD 和称谓后缀。</summary>
    public string Name { get; set; } = "";

    /// <summary>成人 / 儿童 / 婴儿。</summary>
    public PassengerType Type { get; set; }

    /// <summary>证件类型：P 护照（DOCS）、NI 身份证、PP 护照、ID 其他证件、CC 信用卡。</summary>
    public string? IDType { get; set; }

    /// <summary>证件号码。</summary>
    public string? IDNumber { get; set; }

    /// <summary>证件签发国二字码。</summary>
    public string? IDIssue { get; set; }

    /// <summary>国籍二字码。</summary>
    public string? Nationality { get; set; }

    /// <summary>生日，ddMMMyy，如 12DEC53；XN/IN 婴儿项只有 MMMyy。</summary>
    public string? Birthday { get; set; }

    /// <summary>性别：M 男 / F 女。</summary>
    public string? Gender { get; set; }

    /// <summary>证件有效期，ddMMMyy。</summary>
    public string? Expired { get; set; }

    /// <summary>手机号（来自 CTCM）。</summary>
    public string? Mobile { get; set; }

    /// <summary>该乘客持有的票号（已去重）；未出票时为空。</summary>
    public List<string> TicketNumbers { get; } = new List<string>();
}

/// <summary>运价（FN 项）。金额缺失时为 null。</summary>
public sealed class Price
{
    /// <summary>适用的乘客类型。</summary>
    public PassengerType Type { get; set; }

    /// <summary>适用的乘客序号；原文未指明时为空。</summary>
    public List<int> PersonRPH { get; } = new List<int>();

    /// <summary>币种，如 CNY。</summary>
    public string? Currency { get; set; }

    /// <summary>票面价 (FCNY)；缺失时取 RCNY。</summary>
    public decimal? Fare { get; set; }

    /// <summary>实收价 (SCNY)。</summary>
    public decimal? SellingFare { get; set; }

    /// <summary>代理费率 (C 项)。</summary>
    public decimal? CommissionRate { get; set; }

    /// <summary>税费合计 (XCNY)。</summary>
    public decimal? TaxTotal { get; set; }

    /// <summary>税费明细，如 CN（机建）、YQ（燃油）。</summary>
    public List<TaxItem> Taxes { get; } = new List<TaxItem>();

    /// <summary>总价 (ACNY)。</summary>
    public decimal? Total { get; set; }
}

/// <summary>PAT:A 返回的一个运价方案（单人价格）。</summary>
public sealed class FareQuote
{
    /// <summary>方案序号，即 SFC:01 中的编号。</summary>
    public int No { get; set; }

    /// <summary>乘客类型：PAT:A*CH 为儿童，PAT:A*IN 为婴儿，否则成人。</summary>
    public PassengerType Type { get; set; }

    /// <summary>舱位 / 运价基础，如 Y、Y+Y。</summary>
    public string? FareBasis { get; set; }

    /// <summary>币种。</summary>
    public string? Currency { get; set; }

    /// <summary>票面价。</summary>
    public decimal? Fare { get; set; }

    /// <summary>机场建设费 (TAX)；免收为 0。</summary>
    public decimal? Tax { get; set; }

    /// <summary>燃油附加费 (YQ)；免收为 0。</summary>
    public decimal? YQ { get; set; }

    /// <summary>总价。</summary>
    public decimal? Total { get; set; }

    /// <summary>方案原文。</summary>
    public string Text { get; set; } = "";
}

/// <summary>单项税费。</summary>
/// <param name="Code">税费代码：CN 机场建设费、YQ 燃油附加费等。</param>
/// <param name="Amount">金额。</param>
public sealed record TaxItem(string Code, decimal Amount);

/// <summary>客票。</summary>
public sealed class TicketNumber
{
    /// <summary>13 位票号（不含横线）：前 3 位为航司结算代码。</summary>
    public string Number { get; set; } = "";

    /// <summary>持票乘客序号；原文未指明时为 null。</summary>
    public int? PersonRPH { get; set; }

    /// <summary>是否婴儿票。</summary>
    public bool IsInfant { get; set; }

    /// <summary>使用该票号的航段。</summary>
    public List<TicketSegment> Segments { get; } = new List<TicketSegment>();
}

/// <summary>票号对应的航段（来自 SSR TKNE）。</summary>
/// <param name="Airline">航司二字码。</param>
/// <param name="Route">航线：出发与到达三字码连写，如 CANSHA。</param>
/// <param name="FlightNumber">航班号数字部分，不含航司二字码。</param>
public sealed record TicketSegment(string Airline, string Route, string FlightNumber);
