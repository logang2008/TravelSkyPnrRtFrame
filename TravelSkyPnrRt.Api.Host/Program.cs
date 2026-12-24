using System;
using System.Linq;
using Microsoft.Owin.Hosting;
using TravelSkyPnrRt.Api;

namespace TravelSkyPnrRt.Api.Host;

/// <summary>控制台自托管入口。启动参数：BaseUrl（可选，默认取 App.config 的 BaseUrl 或 http://localhost:5251）。</summary>
public static class Program
{
    public static int Main(string[] args)
    {
        var baseUrl = args.FirstOrDefault(a => !a.StartsWith("--"))
                      ?? System.Configuration.ConfigurationManager.AppSettings["BaseUrl"]
                      ?? "http://localhost:5251";

        TravelSkyPnrRt.Api.Logging.PnrLogging.Configure(Startup.ReadLogDirectory());

        using (WebApp.Start<Startup>(baseUrl))
        {
            Console.WriteLine($"TravelSkyPnrRt API (net48) listening on {baseUrl}");
            Console.WriteLine("POST /api/pnr/parse       { \"text\": \"...\" }");
            Console.WriteLine("POST /api/pnr/parse/text  text/plain");
            Console.WriteLine("Swagger: " + baseUrl.TrimEnd('/') + "/swagger/index");

            if (Array.IndexOf(args, "--no-input") >= 0)
            {
                // 无控制台输入时（如作为服务运行）一直等待，直到进程被结束
                Console.WriteLine("Running until killed (--no-input).");
                System.Threading.Thread.Sleep(-1);
            }

            Console.WriteLine("Press Enter to exit.");
            Console.ReadLine();
        }

        return 0;
    }
}
