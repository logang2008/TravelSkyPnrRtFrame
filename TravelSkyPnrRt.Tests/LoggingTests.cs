using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace TravelSkyPnrRt.Tests;

public class LoggingTests
{
    [Fact]
    public async Task WritesMaskedRequestResponseAndErrorFiles()
    {
        var directory = Directory.CreateTempSubdirectory("pnrlog").FullName;
        try
        {
            await using (var factory = new WebApplicationFactory<Program>()
                .WithWebHostBuilder(b => b.UseSetting("PnrLog:Directory", directory)))
            {
                var client = factory.CreateClient();
                var ok = await client.PostAsJsonAsync("/api/pnr/parse", new
                {
                    text = "1.张三 HXYZ12\n2.BJS001\n3.SSR FOID CA HK1 NI110101199001011234/P1",
                });
                var bad = await client.PostAsync("/api/pnr/parse/text", new StringContent("随便一段文字"));

                Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
                Assert.Contains("成人", await ok.Content.ReadAsStringAsync());
                Assert.Equal(HttpStatusCode.UnprocessableEntity, bad.StatusCode);
            }

            string Read(string kind) => File.ReadAllText(Assert.Single(Directory.GetFiles(directory, $"{kind}-*.log")));
            var (request, response, error) = (Read("request"), Read("response"), Read("error"));

            Assert.Contains("NI110000000000000000/P1", request);
            Assert.Contains("\n2.BJS001\n", request);
            Assert.Contains("Status=200", response);
            Assert.DoesNotContain("110101199001011234", request + response + error);
            // 解析告警和 4xx 都进错误日志，并附原文
            Assert.Contains("未识别到航段", error);
            Assert.Contains("Status=422", error);
            Assert.Contains("随便一段文字", error);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
