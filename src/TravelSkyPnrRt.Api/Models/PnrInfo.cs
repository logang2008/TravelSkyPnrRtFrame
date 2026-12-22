using System.Text.Json.Serialization;

namespace TravelSkyPnrRt.Api.Models;

public enum GdsType { Auto, TravelSky, Amadeus, Sabre, Galileo }

public enum PassengerType
{
    [JsonStringEnumMemberName("成人")] Adult,
    [JsonStringEnumMemberName("儿童")] Child,
    [JsonStringEnumMemberName("婴儿")] Infant,
}

public enum BlockType { Name, Segment, Infant, Ssr, Osi, Remark, Ticket, Price, TimeLimit, Office, Other }

public sealed class PnrInfo
{
    public GdsType Source { get; set; }
    /// <summary>PNR 编码（小编码）。</summary>
    public string? Code { get; set; }
    /// <summary>航空公司大编码。</summary>
    public List<AirlinePnr> AirlineCodes { get; } = [];
    public string? OfficeNumber { get; set; }
    /// <summary>是否 UATP 卡支付。</summary>
    public bool IsUATP { get; set; }
    public List<Journey> Journey { get; } = [];
    public List<Person> Person { get; } = [];
    public List<Price>? Price { get; set; }
    public List<TicketNumber>? TicketNumber { get; set; }
    /// <summary>原文按序号切分出的字段块。</summary>
    public List<PnrBlock> Blocks { get; } = [];
    public List<string> Warnings { get; } = [];
}

public sealed record AirlinePnr(string Airline, string Code);

public sealed record PnrBlock(int ItemNo, BlockType Type, string Text);

public sealed class Journey
{
    /// <summary>航段序号，从 1 开始。</summary>
    public int RPH { get; set; }
    /// <summary>地面段为 "ARNK"。</summary>
    public string FlightNumber { get; set; } = "";
    /// <summary>舱位。</summary>
    public string? Combin { get; set; }
    public DateTime? DepartDate { get; set; }
    public string? DepartTime { get; set; }
    public DateTime? ArrDate { get; set; }
    public string? ArrTime { get; set; }
    public string? DepartCode { get; set; }
    public string? ArrCode { get; set; }
    /// <summary>原文航站楼字段，如 "T11"、"T2 T2"。</summary>
    public string? Terminal { get; set; }
    public string? DepartTerminal { get; set; }
    public string? ArrTerminal { get; set; }
    public string? Status { get; set; }
    public bool IsCodeShare { get; set; }
}

public sealed class Person
{
    /// <summary>乘客序号（P1、P2…）。婴儿为其陪同成人的序号。</summary>
    public int RPH { get; set; }
    public string Name { get; set; } = "";
    public PassengerType Type { get; set; }
    public string? IDType { get; set; }
    public string? IDNumber { get; set; }
    public string? IDIssue { get; set; }
    public string? Nationality { get; set; }
    /// <summary>ddMMMyy，如 12DEC53。</summary>
    public string? Birthday { get; set; }
    /// <summary>M / F。</summary>
    public string? Gender { get; set; }
    /// <summary>证件有效期 ddMMMyy。</summary>
    public string? Expired { get; set; }
    public string? Mobile { get; set; }
}

public sealed class Price
{
    public PassengerType Type { get; set; }
    public List<int> PersonRPH { get; } = [];
    public string? Currency { get; set; }
    /// <summary>票面价 (FCNY)。</summary>
    public decimal? Fare { get; set; }
    /// <summary>实收价 (SCNY)。</summary>
    public decimal? SellingFare { get; set; }
    public decimal? CommissionRate { get; set; }
    /// <summary>税费合计 (XCNY)。</summary>
    public decimal? TaxTotal { get; set; }
    /// <summary>税费明细，如 CN（机建）、YQ（燃油）。</summary>
    public List<TaxItem> Taxes { get; } = [];
    /// <summary>总价 (ACNY)。</summary>
    public decimal? Total { get; set; }
}

public sealed record TaxItem(string Code, decimal Amount);

public sealed class TicketNumber
{
    /// <summary>13 位票号（不含横线）。</summary>
    public string Number { get; set; } = "";
    public int? PersonRPH { get; set; }
    public bool IsInfant { get; set; }
    /// <summary>使用该票号的航段。</summary>
    public List<TicketSegment> Segments { get; } = [];
}

public sealed record TicketSegment(string Airline, string Route, string FlightNumber);
