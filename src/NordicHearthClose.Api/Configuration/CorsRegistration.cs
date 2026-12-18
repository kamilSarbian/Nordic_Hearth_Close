using Microsoft.AspNetCore.Cors.Infrastructure;
using Microsoft.Extensions.Options;

namespace NordicHearthClose.Api.Configuration;

public static class CorsRegistration
{
    /// <summary>One policy for every endpoint: GET and POST from Api:CorsOrigins, no credentials.</summary>
    public static IServiceCollection AddCloseCors(this IServiceCollection services)
    {
        services.AddCors();
        services.AddOptions<CorsOptions>().Configure<IOptions<ApiOptions>>((cors, api) =>
            cors.AddDefaultPolicy(policy => policy
                .WithOrigins([.. api.Value.CorsOrigins])
                .WithMethods("GET", "POST")
                .WithHeaders("Content-Type")));
        return services;
    }
}
