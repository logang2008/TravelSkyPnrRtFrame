using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using TravelSkyPnrRt.Api.Models;

namespace TravelSkyPnrRt.Api.Parsing.TravelSky;

/// <summary>中航信 RT 指令返回文本解析。</summary>
public sealed partial class TravelSkyRtParser : IPnrParser
{
    public GdsType Source => GdsType.TravelSky;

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

    internal static bool IsUnnumberedName(string text) =>
        RecordLocator().IsMatch(text) && (text.Contains('/') || text.Any(c => c is >= '\u4e00' and <= '\u9fff'));

    public PnrInfo Parse(string text, DateOnly referenceDate)
    {
        var pnr = new PnrInfo { Source = Source };
        var normalized = Normalize(text);
        var items = RtTextSplitter.Split(normalized);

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
                    ParseMobile(pnr, body);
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
            }
        }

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
        || (text.Contains("CTCM", StringComparison.Ordinal) && !Mobile().IsMatch(text))
        || OpenSegment().IsMatch(text);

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

    private static void ParseChild(PnrInfo pnr, string body)
    {
        var match = SsrChild().Match(body);
        if (!match.Success) return;

        var person = FindPassenger(pnr, match.Groups["p"], infant: false);
        if (person is null) return;
        person.Type = PassengerType.Child;
        person.Birthday ??= match.Groups["birth"].Value;
    }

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

    private static void FillFromChineseId(Person person, string number)
    {
        if (number.Length != 18) return;
        if (DateOnly.TryParseExact(number.AsSpan(6, 8), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var birthday))
            person.Birthday ??= birthday.ToString("ddMMMyy", CultureInfo.InvariantCulture).ToUpperInvariant();
        if (char.IsAsciiDigit(number[16]))
            person.Gender ??= (number[16] - '0') % 2 == 1 ? "M" : "F";
        person.Nationality ??= "CN";
    }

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

    private static string? TerminalName(string value) => value switch
    {
        "" or "--" => null,
        [var d] when char.IsAsciiDigit(d) => $"T{d}",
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

    // ---------- 运价 ----------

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

    [GeneratedRegex(@"^(?<share>\*)?\s*(?<flight>(?=\d?[A-Z])[A-Z0-9]{2} ?\d{1,4}[A-Z]?)\s+(?<cabin>[A-Z]\d?)\s+(?<date>(?:MO|TU|WE|TH|FR|SA|SU)?\d{2}[A-Z]{3}(?:\d{2})?)\s*(?<from>[A-Z]{3})\s*-?\s*(?<to>[A-Z]{3})\s+(?:(?<status>[A-Z]{2}\d{0,3})\s+)?(?<dep>\d{2}:?\d{2})[\s-]+(?<arr>\d{2}:?\d{2})(?<offset>[+-]\d)?(?<rest>.*)$")]
    private static partial Regex Segment();

    [GeneratedRegex(@"^\*?(?=\d?[A-Z])[A-Z0-9]{2} ?\d{3,4}[A-Z]?(?=\s)")]
    private static partial Regex FlightLike();

    [GeneratedRegex(@"(?<![A-Z0-9])(?<raw>(?<dep>T\d|--)\s*(?<arr>T\d|--))(?![A-Z0-9])")]
    private static partial Regex BareTerminals();

    [GeneratedRegex(@"(?<inf>INF\s*)?(?<!\d)(?<number>\d{3}-?\d{10})(?!\d)(?:.*/P(?<p>\d{1,3}))?")]
    private static partial Regex LooseTicket();

    [GeneratedRegex(@"^\s*>?\s*RT[:\s]*([A-Z0-9]{6})\s*$", RegexOptions.Multiline)]
    private static partial Regex CommandLocator();

    [GeneratedRegex(@"^ARNK\b")]
    private static partial Regex Surface();

    [GeneratedRegex(@"^ARNK\s+(?<from>[A-Z]{3})(?<to>[A-Z]{3})\b")]
    private static partial Regex SurfaceRoute();

    [GeneratedRegex(@"^(?:(?:SSR|OSI|RMK|ARNK)\b|(?:TL|TN|FN|FC|FP|EI|XN|TC|NM)/|T/|[A-Z]{3}/T[\s/]|[A-Z]{3}\d{3}$|\*?[A-Z0-9]{2}OPEN\b)")]
    private static partial Regex NonName();

    [GeneratedRegex(@"^[A-Z]{3}\d{3}$")]
    private static partial Regex Office();

    [GeneratedRegex(@"(?:\s|(?<=[^\x00-\x7F]))([A-Z0-9]{6})\s*$")]
    private static partial Regex RecordLocator();

    [GeneratedRegex(@"(?<=^|\s|[^\x00-\x7F]|[A-Z])(\d{1,3})\.")]
    private static partial Regex NameMarker();

    [GeneratedRegex(@"(?:\s+|(?<=\P{IsBasicLatin}))CHD$")]
    private static partial Regex ChildSuffix();

    [GeneratedRegex(@"\s+(MR|MRS|MS|MSTR|MISS)$")]
    private static partial Regex Title();

    [GeneratedRegex(@"^XN/IN/(?<name>.+?)(?:\s*INF)?\s*\((?<birth>[A-Z]{3}\d{2})\)\s*/P(?<p>\d{1,3})")]
    private static partial Regex XnInfant();

    [GeneratedRegex(@"^SSR INFT\s.*?\d{2}[A-Z]{3}\s+(?<name>[^/\s]+/[^/]+?)\s+(?<birth>\d{2}[A-Z]{3}\d{2})\s*/P(?<p>\d{1,3})")]
    private static partial Regex SsrInfant();

    [GeneratedRegex(@"^SSR FOID\s.*?\b(?<type>NI|PP|ID|CC)(?<number>[A-Z0-9]+)(?:/P(?<p>\d{1,3}))?")]
    private static partial Regex Foid();

    [GeneratedRegex(@"^SSR DOCS\s.*?\s(?<doc>[A-Z]{1,2}/.*)$")]
    private static partial Regex Docs();

    [GeneratedRegex(@"/P(?<p>\d{1,3}(?:/P?\d{1,3})*)(?:/S[\d/S-]*)?\s*$")]
    private static partial Regex PassengerRef();

    [GeneratedRegex(@"\bCTCM(?:\s+[A-Z0-9]{2}\s+[A-Z]{2}\d)?[\s/]*(?<phone>\d{7,15})")]
    private static partial Regex Mobile();

    [GeneratedRegex(@"-(?<airline>[A-Z0-9]{2})-(?<code>[A-Z0-9]{5,6})\b")]
    private static partial Regex InlineAirlinePnr();

    [GeneratedRegex(@"^RMK\s+(?<airline>[A-Z0-9]{2})/(?<code>[A-Z0-9]{5,6})$")]
    private static partial Regex RemarkPnr();

    // "E" 之后依次为出发、到达航站楼，如 "T2T3"、"--T2"、"T11"、"1 T1"
    [GeneratedRegex(@"(?:^|\s)E(?<gap>\s+)(?<raw>(?<dep>--|[A-Z]\d|\d|[A-Z](?=\s|$))\s*(?<arr>--|[A-Z]\d|\d|[A-Z](?=\s|$))?)")]
    private static partial Regex Terminals();

    [GeneratedRegex(@"^SSR TKNE\s+(?<airline>[A-Z0-9]{2})\s+[A-Z]{2}\d+\s+(?<route>[A-Z]{6})\s+(?<flight>\d{1,4}[A-Z]?)\s+[A-Z]\d{2}[A-Z]{3}\s+(?<inf>INF\s*)?(?<number>\d{3}-?\d{10})(?:/\d)?(?:/P(?<p>\d{1,3}))?")]
    private static partial Regex Tkne();

    [GeneratedRegex(@"^TN/(?<inf>IN/)?(?<number>\d{3}-?\d{10})(?:[-/]\d{2})?(?:/P(?<p>\d{1,3}))?")]
    private static partial Regex Tn();

    [GeneratedRegex(@"^\*?[A-Z0-9]{2}OPEN\b")]
    private static partial Regex OpenSegment();

    [GeneratedRegex(@"^SSR CHLD\s.*?(?<birth>\d{2}[A-Z]{3}\d{2})(?:/P(?<p>\d{1,3}))?")]
    private static partial Regex SsrChild();

    [GeneratedRegex(@"^(?:RMK\s+TP|FP/CC/TP)[0-9X]+")]
    private static partial Regex Uatp();

    [GeneratedRegex(@"^(?:(?<kind>[FSRXA])(?<currency>[A-Z]{3})\s*(?<value>\d{1,12}(?:\.\d{1,4})?)|(?<kind>T)(?<currency>[A-Z]{3})\s*(?<value>\d{1,12}(?:\.\d{1,4})?)(?<code>[A-Z0-9]{2}))$")]
    private static partial Regex Amount();

    [GeneratedRegex(@"^C(\d{1,3}(?:\.\d{1,4})?)$")]
    private static partial Regex Commission();

    [GeneratedRegex(@"^P?(?<p>\d{1,2})$")]
    private static partial Regex PriceRef();
}
