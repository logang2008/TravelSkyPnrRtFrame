using TravelSkyPnrRt.Api.Models;
using TravelSkyPnrRt.Api.Parsing.TravelSky;

namespace TravelSkyPnrRt.Tests;

public class TravelSkyRtParserTests
{
    private static readonly TravelSkyRtParser Parser = new();

    private const string Sample1 = """
            1.ZHONG/XXXXXX H00000 
        2.  3U8085 H   WE19SEP  CTUNRT HK1   1145 1755          E T11  
        	-CA-M99999 
        3.  3U8086 Q   SU30SEP  NRTCTU HK1   2020 0030+1        E 1 T1 
        	-CA-M99999 
        4.PEK/T PEK/T010-00000000/xxxxxxxx (BEIJING) xxxxxxxxxx TRAVEL SERVICE CO.,   
           LTD ABCDEFG 
        5.TL/0945/19SEP/PEK000 
        6.SSR ADTK 1E BY PEK08SEP18/2147 OR CXL 3U8085 H19SEP  
        7.SSR DOCS 3U HK1 P/CN/E80000000/CN/12DEC53/M/08OCT26/ZHONG/xxxxxx/P1  
        8.OSI 3U CTCT10000000000   
        9.OSI 3U CTCM10000000000/P1                                                   
        10.RMK NAME xiiiiiixii                                                             

        12.RMK CA/M99999
        13.PEK000
        """;

    [Fact]
    public void ParsesSample1()
    {
        var pnr = Parser.Parse(Sample1, new DateOnly(2018, 9, 8));

        Assert.Equal("H00000", pnr.Code);
        Assert.Equal("PEK000", pnr.OfficeNumber);
        Assert.Equal(new AirlinePnr("CA", "M99999"), Assert.Single(pnr.AirlineCodes));
        Assert.Null(pnr.Price);
        Assert.Null(pnr.TicketNumber);
        Assert.Empty(pnr.Warnings);

        Assert.Collection(pnr.Journey,
            j =>
            {
                Assert.Equal((1, "3U8085", "H", "CTU", "NRT"), (j.RPH, j.FlightNumber, j.Combin, j.DepartCode, j.ArrCode));
                Assert.Equal(new DateTime(2018, 9, 19, 0, 0, 0, DateTimeKind.Utc), j.DepartDate);
                Assert.Equal(("1145", "1755"), (j.DepartTime, j.ArrTime));
                Assert.Equal(("T11", "T1", "T1"), (j.Terminal, j.DepartTerminal, j.ArrTerminal));
            },
            j =>
            {
                Assert.Equal(new DateTime(2018, 10, 1, 0, 0, 0, DateTimeKind.Utc), j.ArrDate);
                Assert.Equal(("1 T1", "T1", "T1"), (j.Terminal, j.DepartTerminal, j.ArrTerminal));
            });

        var person = Assert.Single(pnr.Person);
        Assert.Equal(("ZHONG/XXXXXX", PassengerType.Adult), (person.Name, person.Type));
        Assert.Equal(("P", "E80000000", "CN", "CN", "M"),
            (person.IDType, person.IDNumber, person.IDIssue, person.Nationality, person.Gender));
        Assert.Equal(("12DEC53", "08OCT26", "10000000000"), (person.Birthday, person.Expired, person.Mobile));
    }

    [Fact]
    public void ParsesSample2()
    {
        const string text = """
            1.张三 HX650J 
            2.CZ3571 Q TH24DEC CANSHA RR1 1500 1715 E T2 T2 
            3.SHA/T SHA/T 4000000000/SHANGHAI EXAMPLE AVIATION TRAVEL AGENCY CO.,LTD/ZHANGSAN 
            4.13800000000 
            5.T 
            6.SSR FOID CZ HK1 NI110101196805110718/P1 
            7.SSR ADTK 1E BY SHA20DEC26/2123 OR CXL CZ BOOKING 
            8.SSR TKNE CZ HK1 CANSHA 3571 Q24DEC 7845049064137/1/P1 
            9.SSR CTCM CZ HK1 13900000000/P1 
            10.OSI CZ CTCE100000000//EXAMPLE.COM 
            11.OSI CZ CTCT15000000000 
            12.RMK CMS/A/** 
            13.RMK TJ SHA396 
            14.RMK CA/NEJ14B 
            15.FN/A/FCNY790.00/SCNY790.00/C0.00/XCNY200.00/TCNY50.00CN/TCNY150.00YQ/ACNY990.00 
            16.TN/784-5049064137/P1 
            17.FP/CASH,CNY 
            18.SHA396
            """;

        var pnr = Parser.Parse(text, new DateOnly(2026, 12, 22));

        Assert.Equal(("HX650J", "SHA396"), (pnr.Code, pnr.OfficeNumber));
        Assert.Empty(pnr.Warnings);

        var journey = Assert.Single(pnr.Journey);
        Assert.Equal(new DateTime(2026, 12, 24, 0, 0, 0, DateTimeKind.Utc), journey.DepartDate);
        Assert.Equal(("T2", "T2"), (journey.DepartTerminal, journey.ArrTerminal));

        var person = Assert.Single(pnr.Person);
        Assert.Equal(("张三", "NI", "110101196805110718"), (person.Name, person.IDType, person.IDNumber));
        Assert.Equal(("11MAY68", "M", "13900000000"), (person.Birthday, person.Gender, person.Mobile));

        var price = Assert.Single(pnr.Price!);
        Assert.Equal((790m, 200m, 990m), (price.Fare, price.TaxTotal, price.Total));

        var ticket = Assert.Single(pnr.TicketNumber!);
        Assert.Equal(("7845049064137", 1), (ticket.Number, ticket.PersonRPH));
    }

    [Fact]
    public void ParsesChildInfantTicketsAndPrices()
    {
        const string text = """
             1.张伟 2.张小明CHD 3.LI/NAMR JX1234
             4.  CA1831 Y   FR01JAN  PEKSHA RR2   2300 0110+1          E --T2 
             5.  *CA1832 Y1 SU03JAN  SHAPEK RR2   0800 1020          E T2T3 S
             6.SSR FOID CA HK1 NI11010119900307123X/P1
             7.SSR TKNE CA HK1 PEKSHA 1831 Y01JAN 9992000000001/1/P1
             8.SSR TKNE CA HK1 SHAPEK 1832 Y03JAN 9992000000001/2/P1
             9.SSR TKNE CA HK1 PEKSHA 1831 Y01JAN INF9992000000003/1/P1
            10.XN/IN/张宝INF(MAR26)/P1
            11.TN/999-2000000001/P1
            12.FN/FCNY1000.00/SCNY1000.00/C3.00/XCNY170.00/TCNY50.00CN/TCNY120.00YQ/
                ACNY1170.00/P1
            13.FN/FCNY500.00/SCNY500.00/C0.00/XCNY60.00/TCNY60.00YQ/ACNY560.00/P2
            14.FN/A/IN/FCNY100.00/SCNY100.00/C0.00/TCNYEXEMPT/ACNY100.00/P1
            15.PEK000
            """;

        var pnr = Parser.Parse(text, new DateOnly(2026, 12, 22));

        Assert.Equal("JX1234", pnr.Code);
        Assert.Equal(
            [("张伟", PassengerType.Adult), ("张小明", PassengerType.Child), ("LI/NAMR", PassengerType.Adult), ("张宝", PassengerType.Infant)],
            pnr.Person.Select(p => (p.Name, p.Type)));
        Assert.Equal("07MAR90", pnr.Person[0].Birthday);

        Assert.Equal(new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc), pnr.Journey[0].DepartDate);
        Assert.Null(pnr.Journey[0].DepartTerminal);
        Assert.Equal("T2", pnr.Journey[0].ArrTerminal);
        Assert.True(pnr.Journey[1].IsCodeShare);

        // TKNE 与 TN 中重复的票号只保留一条
        Assert.Equal(["9992000000001", "9992000000003"], pnr.TicketNumber!.Select(t => t.Number));
        Assert.Equal(2, pnr.TicketNumber![0].Segments.Count);
        Assert.True(pnr.TicketNumber![1].IsInfant);

        Assert.Equal(
            [PassengerType.Adult, PassengerType.Child, PassengerType.Infant],
            pnr.Price!.Select(p => p.Type));
        Assert.Equal([new TaxItem("CN", 50m), new TaxItem("YQ", 120m)], pnr.Price![0].Taxes);
        Assert.Equal((1000m, 170m, 1170m), (pnr.Price![0].Fare, pnr.Price![0].TaxTotal, pnr.Price![0].Total));
    }

    [Fact]
    public void WarnsInsteadOfGuessingOnUnknownFormats()
    {
        const string text = """
             1.张三2.李四 HX650J
             3.CZ3571 Q TH24DEC CANSHA RR2
             4.SSR TKNE CZ HK2 UNKNOWN/P1
             5.SSR DOCS CZ HK1 UNKNOWN/P1
             6.TN/UNKNOWN/P1
            """;

        var pnr = Parser.Parse(text, new DateOnly(2026, 12, 22));

        Assert.Equal(["张三", "李四"], pnr.Person.Select(p => p.Name));
        Assert.Empty(pnr.Journey);
        foreach (var item in new[] { "CZ3571", "SSR TKNE", "SSR DOCS", "TN/UNKNOWN" })
            Assert.Contains(pnr.Warnings, w => w.StartsWith("未能解析") && w.Contains(item));
    }

    [Theory]
    // 全角字符
    [InlineData("１．张三　HX650J\n２．ＣＺ３５７１　Ｑ　ＴＨ２４ＤＥＣ　ＣＡＮＳＨＡ　ＲＲ１　１５００　１７１５　Ｅ　Ｔ２Ｔ２\n３．SSR CTCM CZ HK1 13900000000/P1")]
    // 整段粘贴成一行
    [InlineData("1.张三 HX650J 2.CZ3571 Q TH24DEC CANSHA RR1 1500 1715 E T2T2 3.SSR CTCM CZ HK1 13900000000/P1")]
    // 没有条目序号
    [InlineData("张三 HX650J\nCZ3571 Q TH24DEC CANSHA RR1 1500 1715 E T2T2\nSSR CTCM CZ HK1 13900000000/P1")]
    // 小写、航班号/航段带空格、时间带冒号、无 E 标记
    [InlineData("1.张三 hx650j\n2. cz 3571 q th24dec can sha rr1 15:00 17:15 T2 T2\n3.ssr ctcm cz hk1 13900000000/p1")]
    // PNR 编码只出现在 RT 指令行，航段无状态码
    [InlineData(">RT HX650J\n1.张三\n2.CZ3571 Q 24DEC26 CANSHA 1500 1715 E T2T2\n3.OSI CZ CTCM13900000000/P1")]
    public void ToleratesFormatVariants(string text)
    {
        var pnr = Parser.Parse(text, new DateOnly(2026, 12, 22));

        Assert.True(Parser.CanParse(text));
        Assert.Equal("HX650J", pnr.Code);
        var person = Assert.Single(pnr.Person);
        Assert.Equal(("张三", "13900000000"), (person.Name, person.Mobile));
        var j = Assert.Single(pnr.Journey);
        Assert.Equal(("CZ3571", "CAN", "SHA", "1500", "1715"), (j.FlightNumber, j.DepartCode, j.ArrCode, j.DepartTime, j.ArrTime));
        Assert.Equal(new DateTime(2026, 12, 24, 0, 0, 0, DateTimeKind.Utc), j.DepartDate);
        Assert.Equal(("T2", "T2"), (j.DepartTerminal, j.ArrTerminal));
    }

    // 以下场景取自 travelskypnr 与 MTTWebSite ASP 版的处理逻辑
    [Fact]
    public void HandlesCasesFromReferenceImplementations()
    {
        const string text = "**ELECTRONIC TICKET PNR** \n" +
            " 1.张三 2.李小明 NT0ER3\n" +
            " 3.\n" +
            "   3U8948 N   MO14DEC  TNAKMG RR2   0050 1355+1          E      N1\n" +
            " 4.  CAOPEN Y   KMGTNA\n" +
            " 5.SSR CHLD CA HK1/01JAN20/P2\n" +
            " 6.SSR DOCS CA HK1 P/CN/E12345678/P1\n" +
            "-7.OSI 3U CTCM13800000000/P1/P2                          +\n" +
            " 8.RMK  TP1876XXXXXXX8820 0123\u001bb\n" +
            " 9.FN/A/FCNY640.00/SCNY0.00/RCNY640.00/BCNY50.00/C0.00/XCNY50.00/TCNY50.00CN/       TEXEMPTYQ/ACNY690.00\n" +
            "10.TN/876-2090170000-01/P1-\n" +
            "11.TN/876-2090170002/03/P2+\n" +
            "12.BJS001";

        var pnr = Parser.Parse(text, new DateOnly(2026, 12, 1));

        Assert.Equal(("NT0ER3", "BJS001", true), (pnr.Code, pnr.OfficeNumber, pnr.IsUATP));
        Assert.Equal([PassengerType.Adult, PassengerType.Child], pnr.Person.Select(p => p.Type));
        Assert.Equal("01JAN20", pnr.Person[1].Birthday);
        Assert.All(pnr.Person, p => Assert.Equal("13800000000", p.Mobile));
        Assert.Equal("E12345678", pnr.Person[0].IDNumber);

        var j = Assert.Single(pnr.Journey);
        Assert.Equal((null, "N1"), (j.DepartTerminal, j.ArrTerminal));

        Assert.Equal([("8762090170000", 1), ("8762090170002", 2)],
            pnr.TicketNumber!.Select(t => (t.Number, t.PersonRPH!.Value)));
        Assert.Equal(690m, Assert.Single(pnr.Price!).Total);
        Assert.Collection(pnr.Warnings,
            w => Assert.StartsWith("DOCS 信息不完整", w),
            w => Assert.Contains("OPEN", w));
    }

    [Fact]
    public void ParsesWrappedSegmentWithYearInDate()
    {
        var pnr = Parser.Parse("1.张三 HXYZ12\n2.  *CA1234\n   Y   MO10MAR25XIYPEK HK1   0800 1000          E T3 T1\n3.BJS001", new DateOnly(2026, 12, 1));

        var j = Assert.Single(pnr.Journey);
        Assert.Equal(("CA1234", "XIY", "PEK", new DateOnly(2025, 3, 10), "T3", "T1"),
            (j.FlightNumber, j.DepartCode, j.ArrCode, DateOnly.FromDateTime(j.DepartDate!.Value), j.DepartTerminal, j.ArrTerminal));
    }

    // 真实样本（已脱敏）：已出票的国内单程
    [Fact]
    public void ParsesTicketedDomesticSample()
    {
        const string text = """
            1.张小明 HXYZ12
            2.HU7614 A SA13SEP PVGPEK RR1 1115 1345 E T2 T2
            3.SHA/T SHA/T 4000000000/SHANGHAI EXAMPLE AVIATION TRAVEL AGENCY CO.,LTD/ZHANGSAN
            4.T
            5.SSR FOID HU HK1 NI110101196205271234/P1
            6.SSR CKIN HU
            7.SSR FQTV HU HK1 PVGPEK 7614 A13SEP HU0000000000/P1
            8.SSR ADTK 1E BY SHA12SEP25/0939 OR CXL HU7614 A13SEP
            9.SSR TKNE HU HK1 PVGPEK 7614 A13SEP 8800000000001/1/P1
            10.SSR CTCM HU HK1 13800000001/P1
            11.OSI HU CTCM13800000002/P1
            12.OSI HU CTCT13800000003
            13.RMK CMS/A/**
            14.RMK TJ SHA396
            15.RMK CA/MXXXX7
            16.RMK AUTOMATIC FARE QUOTE
            17.FN/A/FCNY700.00/SCNY700.00/C0.00/XCNY70.00/TCNY50.00CN/TCNY20.00YQ/ACNY770.00
            18.TN/880-0000000001/P1
            19.FP/CASH,CNY
            20.SHA396
            """;

        var pnr = Parser.Parse(text, new DateOnly(2026, 12, 22));

        Assert.Equal(("HXYZ12", "SHA396"), (pnr.Code, pnr.OfficeNumber));
        Assert.Equal(new AirlinePnr("CA", "MXXXX7"), Assert.Single(pnr.AirlineCodes));

        var j = Assert.Single(pnr.Journey);
        Assert.Equal(("HU7614", "A", "PVG", "PEK", "1115", "1345", "T2", "T2", "RR1"),
            (j.FlightNumber, j.Combin, j.DepartCode, j.ArrCode, j.DepartTime, j.ArrTime, j.DepartTerminal, j.ArrTerminal, j.Status));
        Assert.Equal(new DateTime(2025, 9, 13), j.DepartDate);

        var p = Assert.Single(pnr.Person);
        Assert.Equal(("张小明", PassengerType.Adult, "NI", "110101196205271234", "27MAY62", "M"),
            (p.Name, p.Type, p.IDType, p.IDNumber, p.Birthday, p.Gender));
        // SSR CTCM 优先于靠后的 OSI CTCM
        Assert.Equal("13800000001", p.Mobile);

        var price = Assert.Single(pnr.Price!);
        Assert.Equal((700m, 70m, 770m), (price.Fare!.Value, price.TaxTotal!.Value, price.Total!.Value));

        var ticket = Assert.Single(pnr.TicketNumber!);
        Assert.Equal(("8800000000001", 1), (ticket.Number, ticket.PersonRPH!.Value));
        Assert.Empty(pnr.Warnings);
    }

    // 真实样本（已脱敏）：同一 PNR 的黑屏（固定列宽、硬折行）与白屏复制结果
    private const string BlackScreen =
        " 1.ZHANG/SAN 2.LI/SI HXYZ12                                                     \n" +
        " 3.  MU707  S   MO13OCT  PVGCPH HK2   1355 1900          E T1T2                 \n" +
        " 4.  SK687  U   FR17OCT  CPHMXP HK2   1710 1915      SEAME  3 1                 \n" +
        " 5.  MU244  S   FR17OCT  MXPPVG HK2   2155 1520+1        E                      \n" +
        " 6.SHA/T SHA/T 4000000000/SHANGHAI EXAMPLE AVIATION TRAVEL AGENCY CO.,LTD/      \n" +
        "    /ZHANGSAN                                                                   \n" +
        " 7.T                                                                            \n" +
        " 8.SSR OTHS 1E MISSING SSR CTCM MOBILE OR SSR CTCE EMAIL OR SSR CTCR            \n" +
        "     NON-CONSENT FOR SK                                                         \n" +
        " 9.SSR OTHS 1E KK2 MU0244SMXPPVG17OCT25 MXPPVG MXPPVG                           \n" +
        "10.SSR OTHS 1E KK2 MU0707SPVGCPH13OCT25 PVGCPH PVGCPH                           \n" +
        "11.SSR OTHS 1E SK 687 17OCT OPERATED BY SAS CONNECT PLS ADD PAX MOBILE CTC FOR  \n" +
        "    IRREG COMMUNICATION                                                         \n" +
        "12.SSR CKIN SK HK2 CPHMXP 687 U17OCT BRND/ES                                    \n" +
        "13.SSR CKIN SK HK2 CPHMXP 687 U17OCT FABS/S15CP1SA                              \n" +
        "14.SSR ADTK 1E TO SK BY 17SEP 2359 SHA TIME ZONE OTHERWISE WILL BE XLD          \n" +
        "15.SSR ADTK 1E BY SHA19SEP25/1049 OR CXL MU707 S13OCT         \n";

    private const string WhiteScreen = """
        1.ZHANG/SAN 2.LI/SI HXYZ12 
        3.MU707 S MO13OCT PVGCPH HK2 1355 1900 E T1 T2 
        4.SK687 U FR17OCT CPHMXP HK2 1710 1915 E 3 1 
        5.MU244 S FR17OCT MXPPVG HK2 2155 1520+1 
        6.SHA/T SHA/T 4000000000/SHANGHAI EXAMPLE AVIATION TRAVEL AGENCY CO.,LTD/ZHANGSAN 
        7.T 
        8.SSR OTHS 1E MISSING SSR CTCM MOBILE OR SSR CTCE EMAIL OR SSR CTCR NON-CONSENT FOR SK 
        9.SSR OTHS 1E KK2 MU0244SMXPPVG17OCT25 MXPPVG MXPPVG 
        10.SSR OTHS 1E KK2 MU0707SPVGCPH13OCT25 PVGCPH PVGCPH 
        11.SSR OTHS 1E SK 687 17OCT OPERATED BY SAS CONNECT PLS ADD PAX MOBILE CTC FOR IRREG COMMUNICATION 
        12.SSR CKIN SK HK2 CPHMXP 687 U17OCT BRND/ES 
        13.SSR CKIN SK HK2 CPHMXP 687 U17OCT FABS/S15CP1SA 
        14.SSR ADTK 1E TO SK BY 17SEP 2359 SHA TIME ZONE OTHERWISE WILL BE XLD 
        15.SSR ADTK 1E BY SHA19SEP25/1049 OR CXL MU707 S13OCT 
        16.SSR TKNE MU HK1 PVGCPH 707 S13OCT 7810000000002/1/P2 
        17.SSR TKNE MU HK1 PVGCPH 707 S13OCT 7810000000001/1/P1 
        18.SSR TKNE SK HK1 CPHMXP 687 U17OCT 7810000000002/2/P2 
        19.SSR TKNE SK HK1 CPHMXP 687 U17OCT 7810000000001/2/P1 
        20.SSR TKNE MU HK1 MXPPVG 244 S17OCT 7810000000002/3/P2 
        21.SSR TKNE MU HK1 MXPPVG 244 S17OCT 7810000000001/3/P1 
        22.SSR DOCS MU HK1 P/CN/EP0000000/CN/01JAN80/F/05JAN35/LI/SI/P2 
        23.SSR DOCS SK HK1      
        """;

    [Theory]
    [InlineData(BlackScreen)]
    [InlineData(WhiteScreen)]
    public void ParsesBlackAndWhiteScreenItinerary(string text)
    {
        var pnr = Parser.Parse(text, new DateOnly(2026, 12, 22));

        Assert.Equal("HXYZ12", pnr.Code);
        Assert.Equal(["ZHANG/SAN", "LI/SI"], pnr.Person.Select(p => p.Name));
        Assert.Equal(
            [
                ("MU707", "PVG", "CPH", new DateTime(2025, 10, 13), "1355", "1900", "T1", "T2"),
                ("SK687", "CPH", "MXP", new DateTime(2025, 10, 17), "1710", "1915", "T3", "T1"),
                ("MU244", "MXP", "PVG", new DateTime(2025, 10, 17), "2155", "1520", null, null),
            ],
            pnr.Journey.Select(j => (j.FlightNumber, j.DepartCode!, j.ArrCode!, j.DepartDate!.Value,
                j.DepartTime!, j.ArrTime!, j.DepartTerminal, j.ArrTerminal)));
        Assert.Equal(new DateTime(2025, 10, 18), pnr.Journey[2].ArrDate);
        // "MISSING SSR CTCM" 是系统提示语，不应告警
        Assert.DoesNotContain(pnr.Warnings, w => w.Contains("CTCM"));
    }

    [Fact]
    public void ParsesWhiteScreenTicketsAndDocuments()
    {
        var pnr = Parser.Parse(WhiteScreen, new DateOnly(2026, 12, 22));

        Assert.Equal([("7810000000002", 2, 3), ("7810000000001", 1, 3)],
            pnr.TicketNumber!.Select(t => (t.Number, t.PersonRPH!.Value, t.Segments.Count)));
        Assert.Equal("EP0000000", pnr.Person[1].IDNumber);
        Assert.Equal(["7810000000001"], pnr.Person[0].TicketNumbers);
        Assert.Equal(["7810000000002"], pnr.Person[1].TicketNumbers);
        // 末尾被截断的 DOCS 需提示
        Assert.Equal("未能解析: SSR DOCS SK HK1", Assert.Single(pnr.Warnings));
    }

    [Theory]
    [InlineData("SEAME  12E", "T1", "T2E")]
    [InlineData("E 2E1", "T2E", "T1")]
    [InlineData("E 1T2", "T1", "T2")]
    [InlineData("E  3 C", "T3", "C")]
    [InlineData("SEAME", null, null)]
    public void ParsesTerminalVariants(string tail, string? depart, string? arrive)
    {
        var pnr = Parser.Parse($"1.LI/SI HXYZ12\n2.  AF111  B1  SA01FEB  PVGCDG HK1   2205 0550+1  {tail}\n3.BJS001",
            new DateOnly(2025, 1, 1));

        var journey = Assert.Single(pnr.Journey);
        Assert.Equal((depart, arrive), (journey.DepartTerminal, journey.ArrTerminal));
    }

    [Fact]
    public void ParsesTicketingTimeLimit()
    {
        var pnr = Parser.Parse(Sample1, new DateOnly(2018, 9, 8));

        Assert.Equal(new DateTime(2018, 9, 19, 9, 45, 0), pnr.TicketingTimeLimit);
    }

    [Fact]
    public void GroupHeaderIsNotAPassenger()
    {
        var pnr = Parser.Parse("0.10TEAM/ABC NM1 HXYZ12\n1.张三 HXYZ12\n2.BJS001", new DateOnly(2026, 12, 1));

        Assert.Equal("张三", Assert.Single(pnr.Person).Name);
        Assert.Contains(pnr.Warnings, w => w.StartsWith("团队记录"));
    }

    [Fact]
    public void RejoinsWrappedLinesAndPageMarkers()
    {
        var docs = "3.SSR DOCS CA HK1 P/CN/E12345678/CN/01JAN90/F/01JAN30/WANGWANGWANG/XIAOXIAOXI".PadRight(79, 'A');
        var text = $"""
             1.WANG/XIAO ABC123
             2.  CA981  J   TU22DEC  PEKJFK HK1   1300 1420          E T3T1    +
            -{docs}
            O/P1
            15.FN/FCNY100.00/ACNY100.00
            """;

        var pnr = Parser.Parse(text, new DateOnly(2026, 12, 1));

        Assert.Equal(100m, Assert.Single(pnr.Price!).Total);
        Assert.Equal("E12345678", Assert.Single(pnr.Person).IDNumber);
        Assert.Equal("T1", Assert.Single(pnr.Journey).ArrTerminal);
    }

    [Fact]
    public void ParsesPatQuotesPastedWithRt()
    {
        const string text = """
             1.张甲 HXYZ12
             2.  FM9073 B   TH21JAN  SHAYNT HK1   0815 1005          E T2--
             3.SZV173
            >PAT:A
            01 Y FARE:CNY1370.00 TAX:CNY50.00 YQ:TEXEMPTYQ TOTAL:1420.00
            >SFC:01   SFN:01
            02 B+B FARE:CNY990.00 TAX:CNY50.00 YQ:CNY 30.00
              TOTAL:1070.00
            SFC:02

            >PAT:A*CH
            01 YCH FARE:CNY690.00 TAX:TEXEMPTCN YQ:CNY10.00 TOTAL:700.00
            """;

        var pnr = Parser.Parse(text, new DateOnly(2016, 1, 10));

        Assert.Equal(
            [
                (1, PassengerType.Adult, "Y", 1370m, 50m, 0m, 1420m),
                (2, PassengerType.Adult, "B+B", 990m, 50m, 30m, 1070m),
                (1, PassengerType.Child, "YCH", 690m, 0m, 10m, 700m),
            ],
            pnr.FareQuotes!.Select(q => (q.No, q.Type, q.FareBasis!, q.Fare!.Value, q.Tax!.Value, q.YQ!.Value, q.Total!.Value)));
        Assert.Equal("SZV173", pnr.OfficeNumber);
        Assert.Null(pnr.Price);
        Assert.Empty(pnr.Warnings);
    }

    // 版式参考 github.com/bastarder/Normal 的公开样例，个人信息均已替换
    [Fact]
    public void ParsesTicketedPnrWithBannerAndTwoDigitYear()
    {
        const string text = """
              **ELECTRONIC TICKET PNR**
            1.张甲
            2.张乙 HXYZ12
            3.  HU7603 K   SU17JAN16PEKSHA RR2   2045 2255          E T1T2
            4.SZV/T SZV/T0000-00000000/XXXX BUSINESS CONSULTING CO.,LTD/XXX         ABCDEFG
            5.END
            6.T
            7.SSR FOID HU HK1 NI000000000000000000/P1
            8.SSR FOID HU HK1 NI000000000000000001/P2
            9.SSR ADTK 1E BY SZV17JAN16/1914 OR CXL HU7603 K17JAN
            10.SSR TKNE HU HK1 PEKSHA 7603 K17JAN 8800000000002/1/P2
            11.SSR TKNE HU HK1 PEKSHA 7603 K17JAN 8800000000001/1/P1
            12.OSI HU CTCT10000000000
            13.RMK TJ SZV173
            14.RMK AO/ABE/KH-/OP-NN /DT-20160117190911
            15.RMK CA/NH66SX
            16.RMK AUTOMATIC FARE QUOTE
            17.FN/A/FCNY990.00/SCNY990.00/C0.00/XCNY50.00/TCNY50.00CN/TEXEMPTYQ/ACNY1040.00
            18.TN/880-0000000001/P1
            20.FP/CASH,CNY
            21.SZV173
            """;

        var pnr = Parser.Parse(text, new DateOnly(2016, 1, 10));

        Assert.Equal("HXYZ12", pnr.Code);
        Assert.Equal(["张甲", "张乙"], pnr.Person.Select(p => p.Name));
        Assert.Equal(new DateTime(2016, 1, 17), Assert.Single(pnr.Journey).DepartDate);
        Assert.Equal(1040m, Assert.Single(pnr.Price!).Total);
        Assert.Equal(2, pnr.TicketNumber!.Count);
        Assert.Equal("SZV173", pnr.OfficeNumber);
        Assert.Empty(pnr.Warnings);
    }

    [Fact]
    public void ParsesFrequentFlyerItemAndMissingArrivalTerminal()
    {
        const string text = """
             1.张甲 HXYZ12
             2.  FM9073 B   TH21JAN  SHAYNT HK1   0815 1005          E T2--
             3.SZV/T SZV/T0000-00000000/XXXX BUSINESS CONSULTING CO.,LTD/XXX
                 ABCDEFG
             4.END
             5.TL/0715/21JAN/SZV173
             6.SSR FOID FM HK1 NI000000000000000000/P1
             7.SSR CKIN FM
             8.SSR FQTV FM HK1 SHAYNT 9073 B21JAN MU000000000000/P1
             9.SSR ADTK 1E BY SZV18JAN16/1616 OR CXL FM9073 B21JAN
            10.OSI FM CTCT10000000000
            11.RMK AO/ABE/KH-/OP-NN /DT-20160228791655
            12.RMK CA/PW5SZ9
            13.SZV173
            """;

        var pnr = Parser.Parse(text, new DateOnly(2016, 1, 10));

        var journey = Assert.Single(pnr.Journey);
        Assert.Equal(("T2", null), (journey.DepartTerminal, journey.ArrTerminal));
        Assert.Equal(new DateTime(2016, 1, 21, 7, 15, 0), pnr.TicketingTimeLimit);
        Assert.Equal("PW5SZ9", Assert.Single(pnr.AirlineCodes).Code);
        Assert.Empty(pnr.Warnings);
    }
}
