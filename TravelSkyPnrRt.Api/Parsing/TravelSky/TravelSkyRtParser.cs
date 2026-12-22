using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using TravelSkyPnrRt.Api.Models;

namespace TravelSkyPnrRt.Api.Parsing.TravelSky;

/// <summary>中航信 RT 指令返回文本解析。</summary>
public sealed partial class TravelSkyRtParser : IPnrParser
{
    public GdsType Source => GdsType.TravelSky;

    /// <summary>出现航段、Office 号、SSR、FN 或 TN 任一特征即认为是中航信格式。</summary>
    public bool CanParse(string text)
    {
        return RtTextSplitter.Split(Normalize(text)).Any(i =>
            Segment().IsMatch(i.Text) || Office().IsMatch(i.Text)
            || i.Text.StartsWith("SSR ", StringComparison.Ordinal)
            || i.Text.StartsWith("FN/", StringComparison.Ordinal)
            || i.Text.StartsWith("TN/", StringComparison.Ordinal));
    }

    /// <summary>全角转半角并转大写。</summary>
    private static string Normalize(string text) => text.Normalize(NormalizationForm.FormKC).ToUpperInvariant();

    /// <summary>没有序号的首行是否是姓名行：末尾有编码，且含 "/" 或中文。</summary>
    internal static bool IsUnnumberedName(string text) =>
        RecordLocator().IsMatch(text) && (text.Contains('/') || text.Any(c => c is >= '\u4e00' and <= '\u9fff'));

    public PnrInfo Parse(string text, DateOnly referenceDate)
    {
        var pnr = new PnrInfo { Source = Source };
        var normalized = PatFares.Extract(Normalize(text), pnr);
        var items = RtTextSplitter.Split(normalized);

        // 第一个非姓名条目之前的都属于姓名区
        var nameCount = 0;
        while (nameCount < items.Count && !IsNonNameItem(items[nameCount].Text)) nameCount++;

        ParseNames(pnr, items.Take(nameCount).ToList());
        var blocks = items.Skip(nameCount).Select(i => new PnrBlock(i.No, Classify(i.Text), i.Text)).ToList();
        pnr.Blocks.AddRange(blocks);

        // 婴儿需先建立，后续证件、票号、运价才能关联到
        foreach (var block in blocks)
        {
            ParseInfant(pnr, block.Text);
            ParseChild(pnr, block.Text);
        }
        pnr.IsUATP = blocks.Any(b => Uatp().IsMatch(b.Text));

        foreach (var (no, type, body) in blocks)
        {
            switch (type)
            {
                case BlockType.Segment:
                    ParseSegment(pnr, body, referenceDate);
                    break;
                case BlockType.Ssr or BlockType.Osi:
                    ParseDocument(pnr, body);
                    ParseTkne(pnr, body);
                    break;
                case BlockType.Ticket:
                    ParseTn(pnr, body);
                    break;
                case BlockType.Remark:
                    if (RemarkPnr().Match(body) is { Success: true } rmk)
                        AddAirlineCode(pnr, rmk.Groups["airline"].Value, rmk.Groups["code"].Value);
                    break;
                case BlockType.Office:
                    pnr.OfficeNumber = body;
                    break;
                case BlockType.TimeLimit:
                    ParseTimeLimit(pnr, body, referenceDate);
                    break;
            }
        }

        AssignTickets(pnr);

        // 手机号：先处理 OSI 再处理 SSR，使 SSR CTCM 覆盖 OSI CTCM
        foreach (var block in blocks.Where(b => b.Type is BlockType.Ssr or BlockType.Osi).OrderBy(b => b.Type == BlockType.Ssr))
            ParseMobile(pnr, block.Text);

        // 运价按乘客类型归类，放在乘客信息之后
        foreach (var block in blocks.Where(b => b.Type == BlockType.Price))
            ParsePrice(pnr, block.Text);

        foreach (var block in blocks.Where(b => IsUnparsed(b.Text)))
            pnr.Warnings.Add($"未能解析: {block.Text}");

        pnr.Code ??= CommandLocator().Match(normalized) is { Success: true } rt ? rt.Groups[1].Value : null;
        if (pnr.Code is null) pnr.Warnings.Add("未识别到 PNR 编码");
        if (pnr.Journey.Count == 0) pnr.Warnings.Add("未识别到航段");
        return pnr;
    }

    /// <summary>是否为姓名以外的条目（航段或其他已知项）。</summary>
    internal static bool IsNonNameItem(string text) =>
        Segment().IsMatch(text) || FlightLike().IsMatch(text) || NonName().IsMatch(text);

    /// <summary>看起来是已知类型，但格式不符、内容会丢失的条目。</summary>
    private static bool IsUnparsed(string text) =>
        (FlightLike().IsMatch(text) && !Segment().IsMatch(text))
        || (text.StartsWith("SSR DOCS", StringComparison.Ordinal) && !Docs().IsMatch(text))
        || (text.StartsWith("SSR FOID", StringComparison.Ordinal) && !Foid().IsMatch(text))
        || (text.StartsWith("SSR TKNE", StringComparison.Ordinal) && !LooseTicket().IsMatch(text))
        || (text.StartsWith("TN/", StringComparison.Ordinal) && !Tn().IsMatch(text))
        || (text.StartsWith("XN/", StringComparison.Ordinal) && !XnInfant().IsMatch(text))
        || (CtcmItem().IsMatch(text) && !Mobile().IsMatch(text))
        || OpenSegment().IsMatch(text);

    /// <summary>判断字段块类型。</summary>
    private static BlockType Classify(string text) => text switch
    {
        _ when Segment().IsMatch(text) || FlightLike().IsMatch(text) || Surface().IsMatch(text) => BlockType.Segment,
        _ when text.StartsWith("XN/", StringComparison.Ordinal) => BlockType.Infant,
        _ when text.StartsWith("SSR ", StringComparison.Ordinal) => BlockType.Ssr,
        _ when text.StartsWith("OSI ", StringComparison.Ordinal) => BlockType.Osi,
        _ when text.StartsWith("RMK ", StringComparison.Ordinal) => BlockType.Remark,
        _ when text.StartsWith("TN/", StringComparison.Ordinal) => BlockType.Ticket,
        _ when text.StartsWith("FN/", StringComparison.Ordinal) => BlockType.Price,
        _ when text.StartsWith("TL/", StringComparison.Ordinal) => BlockType.TimeLimit,
        _ when Office().IsMatch(text) => BlockType.Office,
        _ => BlockType.Other,
    };

    // ---------- 乘客 ----------

    /// <summary>从姓名区提取 PNR 编码和乘客（含儿童后缀、称谓）。</summary>
    private static void ParseNames(PnrInfo pnr, List<RtItem> items)
    {
        if (items.Count == 0) return;
        var region = string.Join(' ', items.Select(i => $"{i.No}.{i.Text}"));
        pnr.Blocks.Add(new PnrBlock(items[0].No, BlockType.Name, region));

        if (RecordLocator().Match(region) is { Success: true } code)
        {
            pnr.Code = code.Groups[1].Value;
            region = region[..code.Index];
        }

        var markers = NameMarker().Matches(region);
        for (var i = 0; i < markers.Count; i++)
        {
            var start = markers[i].Index + markers[i].Length;
            var end = i + 1 < markers.Count ? markers[i + 1].Index : region.Length;
            var name = region[start..end].Trim();
            if (name.Length == 0) continue;
            if (markers[i].Groups[1].Value == "0")
            {
                pnr.Warnings.Add($"团队记录，团队名称不作为乘客: {name}");
                continue;
            }

            var person = new Person { RPH = int.Parse(markers[i].Groups[1].Value), Type = PassengerType.Adult };
            if (ChildSuffix().Match(name) is { Success: true } child)
            {
                person.Type = PassengerType.Child;
                name = name[..child.Index];
            }
            if (Title().Match(name) is { Success: true } title)
            {
                person.Gender = title.Groups[1].Value is "MR" or "MSTR" ? "M" : "F";
                name = name[..title.Index];
            }
            person.Name = name.Trim();
            pnr.Person.Add(person);
        }
    }

    /// <summary>从 XN/IN 或 SSR INFT 建立婴儿乘客，同一陪同人只建一次。</summary>
    private static void ParseInfant(PnrInfo pnr, string body)
    {
        var match = XnInfant().Match(body);
        if (!match.Success) match = SsrInfant().Match(body);
        if (!match.Success) return;

        var parent = int.Parse(match.Groups["p"].Value);
        if (pnr.Person.Any(p => p.Type == PassengerType.Infant && p.RPH == parent)) return;
        pnr.Person.Add(new Person
        {
            RPH = parent,
            Type = PassengerType.Infant,
            Name = match.Groups["name"].Value.Trim(),
            Birthday = match.Groups["birth"].Value,
        });
    }

    /// <summary>按 SSR CHLD 把乘客标记为儿童。</summary>
    private static void ParseChild(PnrInfo pnr, string body)
    {
        var match = SsrChild().Match(body);
        if (!match.Success) return;

        var person = FindPassenger(pnr, match.Groups["p"], infant: false);
        if (person is null) return;
        person.Type = PassengerType.Child;
        person.Birthday ??= match.Groups["birth"].Value;
    }

    /// <summary>解析证件信息（SSR FOID / SSR DOCS）。</summary>
    private static void ParseDocument(PnrInfo pnr, string body)
    {
        if (Foid().Match(body) is { Success: true } foid)
        {
            var person = FindPassenger(pnr, foid.Groups["p"], infant: false);
            // DOCS 信息更完整，优先
            if (person is null || person.IDNumber is not null) return;
            person.IDType = foid.Groups["type"].Value;
            person.IDNumber = foid.Groups["number"].Value;
            if (person.IDType == "NI") FillFromChineseId(person, person.IDNumber);
            return;
        }

        var docs = Docs().Match(body);
        if (!docs.Success) return;

        // 类型/签发国/号码/国籍/生日/性别/有效期/姓/名[/中间名][/H]/Pn，后部字段可能缺失
        var parts = docs.Groups["doc"].Value.Split('/').Select(s => s.Trim()).ToList();
        var reference = PassengerRef().Match(body).Groups["p"];
        if (reference.Success) parts.RemoveAt(parts.Count - 1);
        if (parts.Count < 3)
        {
            pnr.Warnings.Add($"DOCS 信息不完整: {body}");
            return;
        }
        if (parts.Count < 7)
        {
            pnr.Warnings.Add($"DOCS 信息不完整，仅解析部分字段: {body}");
            parts.AddRange(Enumerable.Repeat("", 7 - parts.Count));
        }

        var isInfant = parts[5] is "MI" or "FI";
        var target = FindPassenger(pnr, reference, isInfant);
        if (target is null && isInfant && reference.Success)
        {
            target = new Person
            {
                RPH = int.Parse(reference.Value.Split('/')[0]),
                Type = PassengerType.Infant,
                Name = parts.Count > 8 ? $"{parts[7]}/{parts[8]}" : "",
            };
            pnr.Person.Add(target);
        }
        if (target is null)
        {
            pnr.Warnings.Add($"DOCS 无法关联乘客: {body}");
            return;
        }

        target.IDType = NullIfEmpty(parts[0]);
        target.IDIssue = NullIfEmpty(parts[1]);
        target.IDNumber = NullIfEmpty(parts[2]);
        target.Nationality = NullIfEmpty(parts[3]);
        target.Birthday = NullIfEmpty(parts[4]) ?? target.Birthday;
        target.Gender = parts[5].Length > 0 ? parts[5][..1] : target.Gender;
        target.Expired = NullIfEmpty(parts[6]);
    }

    /// <summary>18 位身份证：第 7~14 位为生日，第 17 位奇数为男、偶数为女。</summary>
    private static void FillFromChineseId(Person person, string number)
    {
        if (number.Length != 18) return;
        if (DateOnly.TryParseExact(number.AsSpan(6, 8), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var birthday))
            person.Birthday ??= birthday.ToString("ddMMMyy", CultureInfo.InvariantCulture).ToUpperInvariant();
        if (char.IsAsciiDigit(number[16]))
            person.Gender ??= (number[16] - '0') % 2 == 1 ? "M" : "F";
        person.Nationality ??= "CN";
    }

    /// <summary>从 CTCM 提取手机号并关联乘客。</summary>
    private static void ParseMobile(PnrInfo pnr, string body)
    {
        var match = Mobile().Match(body);
        if (!match.Success) return;

        // 一个号码可挂多位乘客："/P1/P2"
        var reference = PassengerRef().Match(body).Groups["p"];
        var people = reference.Success
            ? reference.Value.Split('/').Select(r => int.Parse(r.TrimStart('P')))
                .Select(rph => pnr.Person.FirstOrDefault(p => p.RPH == rph && p.Type != PassengerType.Infant))
                .OfType<Person>().ToList()
            : FindPassenger(pnr, reference, infant: false) is { } only ? [only] : [];

        if (people.Count == 0) pnr.Warnings.Add($"手机号无法关联乘客: {body}");
        foreach (var person in people) person.Mobile = match.Groups["phone"].Value;
    }

    /// <summary>按 /Pn 查找乘客；没有 /Pn 且只有一位符合条件时归给他。</summary>
    private static Person? FindPassenger(PnrInfo pnr, Group reference, bool infant)
    {
        var candidates = pnr.Person.Where(p => (p.Type == PassengerType.Infant) == infant);
        if (reference.Success)
        {
            var rph = int.Parse(reference.Value.Split('/')[0]);
            return candidates.FirstOrDefault(p => p.RPH == rph);
        }
        var list = candidates.Take(2).ToList();
        return list.Count == 1 ? list[0] : null;
    }

    // ---------- 航段 ----------

    /// <summary>解析航段：航班、舱位、日期时间、三字码、航站楼及大编码。</summary>
    private static void ParseSegment(PnrInfo pnr, string body, DateOnly reference)
    {
        var rph = pnr.Journey.Count + 1;
        if (Surface().IsMatch(body))
        {
            var route = SurfaceRoute().Match(body);
            pnr.Journey.Add(new Journey
            {
                RPH = rph,
                FlightNumber = "ARNK",
                DepartCode = route.Success ? route.Groups["from"].Value : null,
                ArrCode = route.Success ? route.Groups["to"].Value : null,
            });
            return;
        }

        var m = Segment().Match(body);
        if (!m.Success) return;
        var flight = m.Groups["flight"].Value.Replace(" ", "");
        var date = RtDates.Flight(m.Groups["date"].Value, reference, out var mismatch);
        if (date is null) pnr.Warnings.Add($"航段日期无法解析: {body}");
        if (mismatch) pnr.Warnings.Add($"航段星期与日期不符，年份按参考日期推断: {body}");

        var offset = m.Groups["offset"].Success ? int.Parse(m.Groups["offset"].Value, CultureInfo.InvariantCulture) : 0;
        var departDate = date?.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var journey = new Journey
        {
            RPH = rph,
            IsCodeShare = m.Groups["share"].Success,
            FlightNumber = flight,
            Combin = m.Groups["cabin"].Value,
            Status = NullIfEmpty(m.Groups["status"].Value),
            DepartCode = m.Groups["from"].Value,
            ArrCode = m.Groups["to"].Value,
            DepartDate = departDate,
            DepartTime = m.Groups["dep"].Value.Replace(":", ""),
            ArrDate = departDate?.AddDays(offset),
            ArrTime = m.Groups["arr"].Value.Replace(":", ""),
        };

        var tail = m.Groups["rest"].Value;
        if (InlineAirlinePnr().Match(tail) is { Success: true } big)
        {
            AddAirlineCode(pnr, big.Groups["airline"].Value, big.Groups["code"].Value);
            tail = tail[..big.Index];
        }

        var t = Terminals().Match(tail);
        if (!t.Success) t = BareTerminals().Match(tail);
        if (t.Success)
        {
            var (dep, arr) = (t.Groups["dep"].Value, t.Groups["arr"].Value);
            // 固定列宽："E      N1" 表示出发航站楼为空
            if (arr.Length == 0 && t.Groups["gap"].Length >= 3) (dep, arr) = ("", dep);
            journey.Terminal = t.Groups["raw"].Value.Trim();
            journey.DepartTerminal = TerminalName(dep);
            journey.ArrTerminal = TerminalName(arr);
        }

        pnr.Journey.Add(journey);
    }

    /// <summary>统一航站楼写法："1" 转 "T1"、"2E" 转 "T2E"，"--" 视为无。</summary>
    private static string? TerminalName(string value) => value switch
    {
        "" or "--" => null,
        [var d, ..] when char.IsAsciiDigit(d) => $"T{value}",
        _ => value,
    };

    private static void AddAirlineCode(PnrInfo pnr, string airline, string code)
    {
        var item = new AirlinePnr(airline, code);
        if (!pnr.AirlineCodes.Contains(item)) pnr.AirlineCodes.Add(item);
    }

    // ---------- 票号 ----------

    private static void ParseTkne(PnrInfo pnr, string body)
    {
        if (!body.StartsWith("SSR TKNE", StringComparison.Ordinal)) return;
        var m = Tkne().Match(body);
        if (!m.Success)
        {
            // 航段部分格式不符时，至少保留票号
            if (LooseTicket().Match(body) is { Success: true } loose) AddTicket(pnr, loose);
            return;
        }

        var ticket = AddTicket(pnr, m);
        var segment = new TicketSegment(m.Groups["airline"].Value, m.Groups["route"].Value, m.Groups["flight"].Value);
        if (!ticket.Segments.Contains(segment)) ticket.Segments.Add(segment);
    }

    private static void ParseTn(PnrInfo pnr, string body)
    {
        var m = Tn().Match(body);
        if (m.Success) AddTicket(pnr, m);
    }

    /// <summary>同一票号只保留一条（多航段、SSR TKNE 与 TN 重复）。</summary>
    private static TicketNumber AddTicket(PnrInfo pnr, Match match)
    {
        var number = match.Groups["number"].Value.Replace("-", "");
        pnr.TicketNumber ??= [];
        var ticket = pnr.TicketNumber.FirstOrDefault(t => t.Number == number);
        if (ticket is null)
        {
            ticket = new TicketNumber { Number = number };
            pnr.TicketNumber.Add(ticket);
        }
        if (match.Groups["p"].Success) ticket.PersonRPH ??= int.Parse(match.Groups["p"].Value);
        ticket.IsInfant |= match.Groups["inf"].Success;
        return ticket;
    }

    /// <summary>把票号挂到持票乘客名下；未指明乘客的票号仅在只有一位乘客时归属。</summary>
    private static void AssignTickets(PnrInfo pnr)
    {
        foreach (var ticket in pnr.TicketNumber ?? [])
        {
            var candidates = pnr.Person.Where(p => (p.Type == PassengerType.Infant) == ticket.IsInfant).ToList();
            var person = ticket.PersonRPH is { } rph
                ? candidates.FirstOrDefault(p => p.RPH == rph)
                : candidates.Count == 1 ? candidates[0] : null;
            person?.TicketNumbers.Add(ticket.Number);
        }
    }

    /// <summary>出票时限："TL/0945/19SEP/PEK000"（当地时间）。</summary>
    private static void ParseTimeLimit(PnrInfo pnr, string body, DateOnly reference)
    {
        var m = TimeLimit().Match(body);
        if (!m.Success
            || !TimeOnly.TryParseExact(m.Groups["time"].Value, "HHmm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
            || RtDates.Flight(m.Groups["date"].Value, reference, out _) is not { } date)
            return;
        pnr.TicketingTimeLimit = date.ToDateTime(time);
    }

    // ---------- 运价 ----------

    /// <summary>解析 FN 运价项：按 / 拆分，逐段识别金额、费率和乘客引用。</summary>
    private static void ParsePrice(PnrInfo pnr, string body)
    {
        var price = new Price();
        var isInfant = false;
        decimal? netFare = null;

        foreach (var token in body.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (token == "IN")
            {
                isInfant = true;
            }
            else if (Amount().Match(token) is { Success: true } a)
            {
                var value = decimal.Parse(a.Groups["value"].Value, CultureInfo.InvariantCulture);
                var kind = a.Groups["kind"].Value;
                if (kind == "T")
                {
                    price.Taxes.Add(new TaxItem(a.Groups["code"].Value, value));
                    continue;
                }
                price.Currency ??= a.Groups["currency"].Value;
                if (kind == "F") price.Fare = value;
                else if (kind == "S") price.SellingFare = value;
                else if (kind == "R") netFare = value;
                else if (kind == "X") price.TaxTotal = value;
                else price.Total = value;
            }
            else if (Commission().Match(token) is { Success: true } c)
            {
                price.CommissionRate = decimal.Parse(c.Groups[1].Value, CultureInfo.InvariantCulture);
            }
            else if (PriceRef().Match(token) is { Success: true } p)
            {
                price.PersonRPH.Add(int.Parse(p.Groups["p"].Value));
            }
        }

        price.Fare ??= netFare;
        if (price.Fare is null && price.Total is null)
        {
            pnr.Warnings.Add($"运价无法解析: {body}");
            return;
        }

        var isChild = price.PersonRPH.Count > 0 && price.PersonRPH.All(i =>
            pnr.Person.Any(x => x.RPH == i && x.Type == PassengerType.Child));
        price.Type = isInfant ? PassengerType.Infant : isChild ? PassengerType.Child : PassengerType.Adult;
        (pnr.Price ??= []).Add(price);
    }

    private static string? NullIfEmpty(string value) => value.Length == 0 ? null : value;

    // ---------- 正则 ----------
    // 匹配对象都是经 Normalize（半角、大写）和 RtTextSplitter 切分（已去掉条目序号）后的文本。

    // 航段行，如 "3U8085 H   WE19SEP  CTUNRT HK1   1145 1755+1          E T11"
    //   share  代码共享标记 *（可选）
    //   flight 航班号：航司二字码（至少含一个字母，如 CA、3U）+ 1~4 位数字 + 后缀字母，中间允许一个空格
    //   cabin  舱位，如 H、Y1
    //   date   日期 ddMMM，可带星期前缀和两位年份：19SEP、WE19SEP、MO10MAR25
    //   from/to 出发、到达三字码，可连写或用 - 分隔，可紧贴日期
    //   status 订座状态，如 HK1、RR2（可选）
    //   dep/arr 起飞、到达时间 HHMM 或 HH:MM
    //   offset 跨天标记，如 +1、-1
    //   rest   剩余部分：电子客票标记 E、航站楼、航司大编码
    [GeneratedRegex(@"^(?<share>\*)?\s*(?<flight>(?=\d?[A-Z])[A-Z0-9]{2} ?\d{1,4}[A-Z]?)\s+(?<cabin>[A-Z]\d?)\s+(?<date>(?:MO|TU|WE|TH|FR|SA|SU)?\d{2}[A-Z]{3}(?:\d{2})?)\s*(?<from>[A-Z]{3})\s*-?\s*(?<to>[A-Z]{3})\s+(?:(?<status>[A-Z]{2}\d{0,3})\s+)?(?<dep>\d{2}:?\d{2})[\s-]+(?<arr>\d{2}:?\d{2})(?<offset>[+-]\d)?(?<rest>.*)$")]
    private static partial Regex Segment();

    // "像航段"的行：以航班号（3~4 位数字）开头即可。
    // 用于识别格式异常的航段：匹配它但不匹配 Segment() 时记入告警，避免静默丢失。
    [GeneratedRegex(@"^\*?(?=\d?[A-Z])[A-Z0-9]{2} ?\d{3,4}[A-Z]?(?=\s)")]
    private static partial Regex FlightLike();

    // 缺少 E 标记时的航站楼兜底匹配：只认 "T2 T1"、"--T2" 这类明确写法
    [GeneratedRegex(@"(?<![A-Z0-9])(?<raw>(?<dep>T\d|--)\s*(?<arr>T\d|--))(?![A-Z0-9])")]
    private static partial Regex BareTerminals();

    // 宽松票号匹配：SSR TKNE 的航段部分不规范时，仍提取 13 位票号（可带 INF 和 /Pn）
    [GeneratedRegex(@"(?<inf>INF\s*)?(?<!\d)(?<number>\d{3}-?\d{10})(?!\d)(?:.*/P(?<p>\d{1,3}))?")]
    private static partial Regex LooseTicket();

    // 连同指令一起复制时的指令行，如 ">RT H00000"、"RT:H00000"；姓名区没有编码时从这里取
    [GeneratedRegex(@"^\s*>?\s*RT[:\s]*([A-Z0-9]{6})\s*$", RegexOptions.Multiline)]
    private static partial Regex CommandLocator();

    // 地面段（到达与下一段出发地不同，中间不乘机）
    [GeneratedRegex(@"^ARNK\b")]
    private static partial Regex Surface();

    // 带航线的地面段，如 "ARNK PEKTSN"
    [GeneratedRegex(@"^ARNK\s+(?<from>[A-Z]{3})(?<to>[A-Z]{3})\b")]
    private static partial Regex SurfaceRoute();

    // 非姓名条目的开头特征，用来确定姓名区在哪里结束：
    //   SSR/OSI/RMK/ARNK；TL/ TN/ FN/ FC/ FP/ EI/ XN/ TC/ NM/ 开头的项；
    //   代理人联系项 "T/..."、"SHA/T ..."；Office 号 "PEK000"；不定期航段 "CAOPEN"
    [GeneratedRegex(@"^(?:(?:SSR|OSI|RMK|ARNK)\b|(?:TL|TN|FN|FC|FP|EI|XN|TC|NM)/|T/|[A-Z]{3}/T[\s/]|[A-Z]{3}\d{3}$|\*?[A-Z0-9]{2}OPEN\b)")]
    private static partial Regex NonName();

    // Office 号：整条只有城市三字码 + 3 位数字，如 "PEK000"
    [GeneratedRegex(@"^[A-Z]{3}\d{3}$")]
    private static partial Regex Office();

    // PNR 编码：姓名区末尾的 6 位字母数字，前面是空格或直接紧跟中文姓名
    [GeneratedRegex(@"(?:\s|(?<=[^\x00-\x7F]))([A-Z0-9]{6})\s*$")]
    private static partial Regex RecordLocator();

    // 姓名区里的乘客序号 "1."，支持连写："1.张三2.李四"、"1.LI/SI2.WANG/WU"
    [GeneratedRegex(@"(?<=^|\s|[^\x00-\x7F]|[A-Z])(\d{1,3})\.")]
    private static partial Regex NameMarker();

    // 儿童后缀："ZHANG/SAN CHD"、"张小明CHD"（拼音名必须有空格，避免误切名字本身）
    [GeneratedRegex(@"(?:\s+|(?<=\P{IsBasicLatin}))CHD$")]
    private static partial Regex ChildSuffix();

    // 称谓后缀，同时用于推断性别：MR/MSTR 为男，其余为女
    [GeneratedRegex(@"\s+(MR|MRS|MS|MSTR|MISS)$")]
    private static partial Regex Title();

    // 婴儿项，如 "XN/IN/张小宝INF(MAR25)/P1"
    //   name 婴儿姓名；birth 出生月年 MMMyy；p 陪同成人序号
    [GeneratedRegex(@"^XN/IN/(?<name>.+?)(?:\s*INF)?\s*\((?<birth>[A-Z]{3}\d{2})\)\s*/P(?<p>\d{1,3})")]
    private static partial Regex XnInfant();

    // 婴儿服务项，如 "SSR INFT CA KK1 PEKSHA 1831 Y12OCT ZHANG/BAOBAO 01JAN26/P1"
    //   name 拼音姓名；birth 生日 ddMMMyy；p 陪同成人序号
    [GeneratedRegex(@"^SSR INFT\s.*?\d{2}[A-Z]{3}\s+(?<name>[^/\s]+/[^/]+?)\s+(?<birth>\d{2}[A-Z]{3}\d{2})\s*/P(?<p>\d{1,3})")]
    private static partial Regex SsrInfant();

    // 证件项，如 "SSR FOID CA HK1 NI000000000000000000/P1"
    //   type 证件类型：NI 身份证、PP 护照、ID 其他、CC 信用卡；number 号码；p 乘客序号
    [GeneratedRegex(@"^SSR FOID\s.*?\b(?<type>NI|PP|ID|CC)(?<number>[A-Z0-9]+)(?:/P(?<p>\d{1,3}))?")]
    private static partial Regex Foid();

    // 护照信息项，如 "SSR DOCS 3U HK1 P/CN/E00000000/CN/12DEC53/M/08OCT26/ZHANG/SAN/P1"
    //   doc 从证件类型开始的部分，再按 / 拆成各字段
    [GeneratedRegex(@"^SSR DOCS\s.*?\s(?<doc>[A-Z]{1,2}/.*)$")]
    private static partial Regex Docs();

    // 行尾乘客引用："/P1"、"/P1/P2"、"/P1/2"，后面可跟航段引用 "/S2"
    [GeneratedRegex(@"/P(?<p>\d{1,3}(?:/P?\d{1,3})*)(?:/S[\d/S-]*)?\s*$")]
    private static partial Regex PassengerRef();

    // 乘客手机号：兼容 "SSR CTCM CZ HK1 13800000000/P1" 和 "OSI 3U CTCM13800000000/P1"
    //   phone 7~15 位号码
    [GeneratedRegex(@"\bCTCM(?:\s+[A-Z0-9]{2}\s+[A-Z]{2}\d)?[\s/]*(?<phone>\d{7,15})")]
    private static partial Regex Mobile();

    // 手机号条目本身（"SSR CTCM ..."、"OSI 3U CTCM..."）；
    // 系统提示语里提到的 CTCM（如 "SSR OTHS 1E MISSING SSR CTCM ..."）不算
    [GeneratedRegex(@"^(?:SSR|OSI)(?: [A-Z0-9]{2})? ?CTCM")]
    private static partial Regex CtcmItem();

    // 航段行尾的航司大编码，如 "-CA-M99999"
    [GeneratedRegex(@"-(?<airline>[A-Z0-9]{2})-(?<code>[A-Z0-9]{5,6})\b")]
    private static partial Regex InlineAirlinePnr();

    // 备注项里的航司大编码，如 "RMK CA/M99999"
    [GeneratedRegex(@"^RMK\s+(?<airline>[A-Z0-9]{2})/(?<code>[A-Z0-9]{5,6})$")]
    private static partial Regex RemarkPnr();

    // "E" 之后依次为出发、到达航站楼，如 "T2T3"、"--T2"、"T11"、"1 T1"
    //   gap 是 E 后的空格：固定列宽下空格很多且只有一个值时，该值是到达航站楼
    //   dep/arr 可为 --（无）、字母+数字（T1、N1、S1）、数字+字母（巴黎 2A~2G）、单个数字或单个字母
    //   E 前可能粘着餐食等代码（黑屏固定列宽），如 "SEAME  3 1"
    [GeneratedRegex(@"(?:^|\s)[A-Z]{0,4}E(?<gap>\s+)(?<raw>(?<dep>--|[A-Z]\d|\d[A-G]|\d|[A-Z](?=\s|$))\s*(?<arr>--|[A-Z]\d|\d[A-G]|\d|[A-Z](?=\s|$))?)")]
    private static partial Regex Terminals();

    // 电子票号项，如 "SSR TKNE CZ HK1 CANSHA 3571 Q24DEC 7840000000000/1/P1"
    //   airline 航司；route 航线六字码；flight 航班数字；inf 婴儿票；number 13 位票号；p 乘客序号
    [GeneratedRegex(@"^SSR TKNE\s+(?<airline>[A-Z0-9]{2})\s+[A-Z]{2}\d+\s+(?<route>[A-Z]{6})\s+(?<flight>\d{1,4}[A-Z]?)\s+[A-Z]\d{2}[A-Z]{3}\s+(?<inf>INF\s*)?(?<number>\d{3}-?\d{10})(?:/\d)?(?:/P(?<p>\d{1,3}))?")]
    private static partial Regex Tkne();

    // 票号项，如 "TN/784-0000000000/P1"、婴儿 "TN/IN/..."；
    // 连续客票后缀 "-01"、"/03" 只取首张票号
    [GeneratedRegex(@"^TN/(?<inf>IN/)?(?<number>\d{3}-?\d{10})(?:[-/]\d{2})?(?:/P(?<p>\d{1,3}))?")]
    private static partial Regex Tn();

    // 出票时限项，如 "TL/0945/19SEP/PEK000"；time 时分，date 日期（可带两位年份）
    [GeneratedRegex(@"^TL/(?<time>\d{4})/(?<date>\d{2}[A-Z]{3}(?:\d{2})?)(?![A-Z0-9])")]
    private static partial Regex TimeLimit();

    // 不定期（OPEN）航段，如 "CAOPEN Y KMGTNA"：暂不解析，记入告警
    [GeneratedRegex(@"^\*?[A-Z0-9]{2}OPEN\b")]
    private static partial Regex OpenSegment();

    // 儿童服务项，如 "SSR CHLD CA HK1/01JAN20/P2"；birth 生日，p 乘客序号
    [GeneratedRegex(@"^SSR CHLD\s.*?(?<birth>\d{2}[A-Z]{3}\d{2})(?:/P(?<p>\d{1,3}))?")]
    private static partial Regex SsrChild();

    // UATP 卡支付标记："RMK TP1876XXXXXXX0000" 或 "FP/CC/TP..."
    [GeneratedRegex(@"^(?:RMK\s+TP|FP/CC/TP)[0-9X]+")]
    private static partial Regex Uatp();

    // FN 运价项按 / 拆分后的单个金额，如 "FCNY790.00"、"TCNY50.00CN"
    //   kind：F 票面价、S 实收价、R 净价、X 税费合计、A 总价、T 单项税费
    //   currency 币种；value 金额；code 税费代码（仅 T，如 CN 机建、YQ 燃油）
    //   免税写法如 "TEXEMPTYQ" 不匹配，直接忽略
    [GeneratedRegex(@"^(?:(?<kind>[FSRXA])(?<currency>[A-Z]{3})\s*(?<value>\d{1,12}(?:\.\d{1,4})?)|(?<kind>T)(?<currency>[A-Z]{3})\s*(?<value>\d{1,12}(?:\.\d{1,4})?)(?<code>[A-Z0-9]{2}))$")]
    private static partial Regex Amount();

    // 代理费率，如 "C3.00"
    [GeneratedRegex(@"^C(\d{1,3}(?:\.\d{1,4})?)$")]
    private static partial Regex Commission();

    // FN 项里的乘客引用："P1" 或续写的 "2"
    [GeneratedRegex(@"^P?(?<p>\d{1,2})$")]
    private static partial Regex PriceRef();
}
