using NordicHearthClose.Api.SafT;

namespace NordicHearthClose.Api.Demo;

public static class DemoRegistration
{
    /// <summary>Services of the demo. They do nothing while Demo:Enabled is false.</summary>
    public static IServiceCollection AddDemo(this IServiceCollection services)
    {
        services.AddScoped<DemoResetter>();
        services.AddSingleton<LastDemoOrder>();
        services.AddSingleton<DemoResetService>();
        services.AddHostedService(provider => provider.GetRequiredService<DemoResetService>());

        services.AddSingleton(XsdSource.Official);
        services.AddHttpClient(CashRegisterXsd.HttpClientName, http =>
        {
            http.Timeout = CashRegisterXsd.DownloadTimeout;
            http.MaxResponseContentBufferSize = 1024 * 1024;
        });
        services.AddSingleton<CashRegisterXsd>();
        services.AddHostedService(provider => provider.GetRequiredService<CashRegisterXsd>());
        return services;
    }
}
