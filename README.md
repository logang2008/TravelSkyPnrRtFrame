# TravelSkyPnrRt（net48 移植版）

面向 **Windows Server 2008 R2** 的 .NET Framework 4.8 移植版。主分支的 .NET 10 版本无法在 2008 R2 上运行，本分支把解析核心与 API 全部降级到 net48，行为与主分支保持一致。

## 结构

| 项目 | 说明 |
|---|---|
| `TravelSkyPnrRt.Core` | PNR 解析核心（纯 C# 字符串处理），与 UI 无关，可被任何 net40+ 程序引用 |
| `TravelSkyPnrRt.Api` | OWIN Web API 2 类库：IIS 托管（web.config + Owin.SystemWeb） |
| `TravelSkyPnrRt.Api.Host` | 自托管 exe 壳（本地调试 / Windows 服务），复用 Api 的 Startup |
| `TravelSkyPnrRt.Tests` | NUnitLite 测试（解析回归 + 日志/脱敏），`mono` 或 Windows 上直接运行 |

## 构建

```bash
dotnet build TravelSkyPnrRt.Api.Host   # 自托管 exe（本地调试/服务化）
dotnet build TravelSkyPnrRt.Api        # IIS 托管类库（产出 dll）
```

在 Windows 上也可以用 Visual Studio / msbuild 构建。

## 运行（自托管，本地调试）

```bash
TravelSkyPnrRt.Api.Host.exe                    # 默认监听 http://localhost:5251，见 App.config
TravelSkyPnrRt.Api.Host.exe http://localhost:8080
```

部署为 Windows 服务：用 NSSM 或 `sc create ... binPath=` 把 exe 注册成服务即可（程序是控制台程序，服务化由外部工具完成）。

**注意**：监听非 `localhost` 的地址需要在 Windows 上执行一次：

```bat
netsh http add urlacl url=http://+:5251/ user=Everyone
```

## IIS 托管部署（Api 类库项目）

1. VS 里发布 `TravelSkyPnrRt.Api`（或 `dotnet publish TravelSkyPnrRt.Api -c Release`）；**把输出目录里所有 dll 移进 `bin\` 子目录**（ASP.NET 只从 bin 加载程序集），web.config 留在根目录
2. 建站点/应用，**应用程序池：.NET Framework v4.0（即 4.x 运行时）+ 集成模式**（IIS Express 调试同理）
3. 服务器需安装 IIS 的 ASP.NET 4.x 角色（服务器管理器 → Web 服务器 → 应用程序开发 → ASP.NET 4.8），否则会报 ISAPI/CGI 或处理程序映射错误
4. 配置在 `web.config` 的 `appSettings`：`PnrLog:Mask`、`PnrLog:Directory`、`Swagger:Enabled`；端口/路径由站点绑定决定，`BaseUrl` 不生效
5. 访问 `http://<站点>/swagger/index`（302 跳转到 `/swagger/ui/index`）；若站点挂在子应用路径下，UI 地址为 `http://<站点>/<子路径>/swagger/ui/index`

### IIS 与自托管的区别

| | IIS 托管（web.config） | 自托管（exe） |
|---|---|---|
| 部署 | 拷到 IIS 站点目录 | 双击 exe / NSSM 服务 |
| 端口 | 站点绑定 | App.config 的 `BaseUrl` |
| 入口 | `owin:AppStartup` 指向 Api.Startup | Program.Main |
| 控制台 | 无 | 有 |

## 接口（与主分支一致）

| 接口 | 请求体 |
|------|--------|
| `POST /api/pnr/parse` | JSON：`{"text": "...", "source": "Auto", "referenceDate": "2026-12-22"}`（后两项可省略） |
| `POST /api/pnr/parse/text` | `text/plain`，直接粘贴 RT 原文 |

状态码：400 文本为空，413 超过 50,000 字符，422 无法识别格式，501 指定的 GDS 尚未实现。

返回 JSON：`Source`、`Code`、`AirlineCodes`、`OfficeNumber`、`TicketingTimeLimit`、`IsUATP`、`Journey`、`Person`、`Price`、`FareQuotes`、`TicketNumber`、`Blocks`、`Warnings`。枚举（`PassengerType` 等）以中文输出。**调用方应检查 `Warnings`。**

## Swagger

启动后访问 `http://localhost:<端口>/swagger/index`（自动 302 到 `/swagger/ui/index`；文档 JSON 为 `/swagger/docs/v1`）。关闭：`App.config` 中 `Swagger:Enabled=false`。

## 日志

`logs/` 目录（`App.config` 的 `PnrLog:Directory` 可改），按天滚动，单文件 50MB，最多 30 个：

| 文件 | 内容 |
|------|------|
| `request-日期.log` | 入参（RT 原文按多行记录） |
| `response-日期.log` | 状态码、耗时、返回 JSON |
| `error-日期.log` | 异常、4xx/5xx、解析告警（附原文） |

`PnrLog:Mask`（默认 `true`）把 6 位以上连续数字除前 3 位外置 0。

## 与主分支（.NET 10）的差异

- 运行时：ASP.NET Core 最小 API → **ASP.NET Web API 2 + OWIN**（IIS 经 Owin.SystemWeb，自托管经 Host 项目的 HttpListener）
- JSON：System.Text.Json → **Newtonsoft.Json**（属性名仍为 PascalCase，枚举中文用 `[EnumMember]`）
- 日志中间件：ASP.NET Core 中间件 → **DelegatingHandler**（自托管与内存服务器均可复用）
- `DateOnly`/`TimeOnly` → `DateTime`（`IPnrParser.Parse` 的参考日期参数改为当天 00:00 的 `DateTime`）
- `GeneratedRegex` → 普通 `Regex` 常量；records/switch 表达式等语言特性经 LangVersion=latest 保留
- Swagger：Swashbuckle 10 → **Swashbuckle.Core 5.6**（UI 入口 `/swagger/index`，实际页面 `/swagger/ui/index`）

## 测试

```bash
# Linux（CI）：需要 mono
mono TravelSkyPnrRt.Tests.exe
# Windows：直接运行
TravelSkyPnrRt.Tests.exe
```
