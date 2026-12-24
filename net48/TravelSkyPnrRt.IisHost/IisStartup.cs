using Owin;

namespace TravelSkyPnrRt.IisHost;

/// <summary>IIS 托管入口（由 web.config 的 owin:AppStartup 指定），复用 Api 项目的 Startup。</summary>
public class IisStartup
{
    public void Configuration(IAppBuilder app) => Api.Startup.ConfigurationForIis(app);
}
