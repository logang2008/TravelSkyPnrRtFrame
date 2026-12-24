using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;
using NUnit.Framework;
using Serilog;
using TravelSkyPnrRt.Api;

namespace TravelSkyPnrRt.Tests;

public class LoggingTests
{
    [Test]
    public async Task WritesMaskedRequestResponseAndErrorFiles()
    {
        var directory = Path.Combine(Path.GetTempPath(), "pnrlog-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            Log.CloseAndFlush();
            TravelSkyPnrRt.Api.Logging.PnrLogging.Configure(directory);

            using (var server = new System.Web.Http.HttpServer(Startup.CreateConfiguration(mask: true)))
            using (var client = new HttpClient(server))
            {
                var ok = await client.PostAsync("http://localhost/api/pnr/parse",
                    new StringContent(
                        JsonConvert.SerializeObject(new { text = "1.张三 HXYZ12\n2.BJS001\n3.SSR FOID CA HK1 NI110101199001011234/P1" }),
                        Encoding.UTF8, "application/json"));
                var bad = await client.PostAsync("http://localhost/api/pnr/parse/text",
                    new StringContent("随便一段文字", Encoding.UTF8, "text/plain"));

                Assert.AreEqual(HttpStatusCode.OK, ok.StatusCode);
                StringAssert.Contains("成人", await ok.Content.ReadAsStringAsync());
                Assert.AreEqual((HttpStatusCode)422, bad.StatusCode);
            }

            string Read(string kind)
            {
                var files = Directory.GetFiles(directory, $"{kind}-*.log");
                Assert.AreEqual(1, files.Length, $"{kind} 日志文件数量");
                return File.ReadAllText(files[0]);
            }

            // 读取前先关闭 Serilog，释放文件句柄（否则 File.ReadAllText 会因文件被占用而报 IOException）
            Log.CloseAndFlush();

            var (request, response, error) = (Read("request"), Read("response"), Read("error"));

            StringAssert.Contains("NI110000000000000000/P1", request);
            StringAssert.Contains("\n2.BJS001\n", request);
            StringAssert.Contains("Status=200", response);
            StringAssert.DoesNotContain("110101199001011234", request + response + error);
            // 解析告警和 4xx 都进错误日志，并附原文
            StringAssert.Contains("未识别到航段", error);
            StringAssert.Contains("Status=422", error);
            StringAssert.Contains("随便一段文字", error);
        }
        finally
        {
            Log.CloseAndFlush();
            Directory.Delete(directory, recursive: true);
        }
    }
}
