# TravelSkyPnrRt

基于 .NET 10 的 PNR 解析 API。当前支持 **中航信 RT**；Amadeus / Sabre / Galileo 预留了 `IPnrParser` 接口，尚未实现。

## 运行

```bash
dotnet run --project src/TravelSkyPnrRt.Api
dotnet test
```

## 接口

| 接口 | 请求体 |
|------|--------|
| `POST /api/pnr/parse` | JSON：`{"text": "...", "source": "Auto", "referenceDate": "2026-12-22"}`（后两项可省略） |
| `POST /api/pnr/parse/text` | `text/plain`，直接粘贴 RT 原文 |

```bash
curl -H "Content-Type: text/plain; charset=utf-8" --data-binary @rt.txt http://localhost:<端口>/api/pnr/parse/text
```

状态码：400 文本为空，413 超过 50,000 字符，422 无法识别格式，501 指定的 GDS 尚未实现。

手机号：`SSR CTCM` 优先，没有时取 `OSI CTCM`。

## Swagger

启动后访问 `http://localhost:<端口>/swagger`。关闭：配置 `Swagger:Enabled=false`。

## 日志

`/api` 请求写入 `logs/`（相对项目目录），按天滚动，单文件 50MB，最多保留 30 个：

| 文件 | 内容 |
|------|------|
| `request-日期.log` | 入参（RT 原文按多行记录） |
| `response-日期.log` | 状态码、耗时、返回 JSON |
| `error-日期.log` | 异常、4xx/5xx、解析告警（附原文） |

同一请求用 `RequestId` 关联。**排查解析问题时，把 `error` 日志里的原文发来即可。**

配置项：`PnrLog:Directory` 改目录；`PnrLog:Mask`（默认 `true`）把 6 位以上连续数字（证件号、手机号、票号）除前 3 位外置 0。**姓名及字母数字混合的短号码不脱敏**，请控制日志访问权限。

## 返回字段

| 字段 | 内容 |
|------|------|
| `Code` / `AirlineCodes` / `OfficeNumber` / `TicketingTimeLimit` | PNR 编码、航司大编码、Office 号、出票时限（TL 项） |
| `Journey` | `RPH`、`FlightNumber`、`Combin`（舱位）、`DepartDate/Time`、`ArrDate/Time`、`DepartCode`、`ArrCode`、`Terminal`（原文）、`DepartTerminal`、`ArrTerminal`、`Status`、`IsCodeShare` |
| `Person` | `RPH`、`Name`、`Type`（成人/儿童/婴儿）、`IDType`、`IDNumber`、`IDIssue`、`Nationality`、`Birthday`、`Gender`、`Expired`、`Mobile`（优先 SSR CTCM）、`TicketNumbers` |
| `Price` | FN 项：票面价、实收价、代理费率、税费明细（CN 机建 / YQ 燃油）、总价；无则 `null` |
| `TicketNumber` | 票号（多航段及 TKNE/TN 重复自动去重）、乘客序号、航段；无则 `null` |
| `FareQuotes` | 与 RT 一起粘贴的 `PAT:A` 运价方案：序号、乘客类型（`*CH` 儿童 / `*IN` 婴儿）、运价基础、票面价、`Tax`、`YQ`、总价；方案互为备选；无则 `null` |
| `Blocks` | 原文按序号切分的字段块（类型 + 原文） |
| `Warnings` | 未能解析或关联的内容 |

## 容错

支持全角字符、大小写混用、整段粘贴成一行、缺少条目序号、姓名连写、折行与翻页符、航班号/航段内带空格、时间带冒号、无 `E` 航站楼标记等写法；以及终端控制符残留、序号单独成行、出发航站楼留空（`E      N1`）、团队记录、`SSR CHLD`、一个手机号挂多位乘客、字段不全的 DOCS、连续客票号（`-01`/`/03`）和 UATP 支付（`isUATP`）。

RT 写法无法穷尽：识别出类型但解析不了的内容会记入 `Warnings`（`未能解析: …`），原文保留在 `Blocks`。**调用方应检查 `Warnings`**；遇到新写法，请脱敏后加入测试用例再调整规则。

## 说明

- RT 航段不带年份：按星期匹配 `referenceDate`（缺省今天）附近的年份。
- 身份证 (`SSR FOID ... NI`) 会自动推出生日和性别。
- 返回内容含证件号、手机号等个人信息；本 API 不含鉴权，公网部署前请自行添加。

参考：[xiongdashan/travelskypnr](https://github.com/xiongdashan/travelskypnr)
