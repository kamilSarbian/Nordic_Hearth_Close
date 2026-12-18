using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using NordicHearthClose.Api.Common;
using NordicHearthClose.Api.Configuration;

namespace NordicHearthClose.Api.RateLimiting;

/// <summary>Endpoints of one group share their limits.</summary>
public enum RateLimitGroup
{
    Demo,
    Close,
    Export,
    Read,
}

public static class RateLimitingRegistration
{
    public const string RateLimitExceeded = "rate_limit_exceeded";

    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    /// <summary>Puts the endpoint in a group. Endpoints without a group have no limit.</summary>
    public static TBuilder WithRateLimit<TBuilder>(this TBuilder builder, RateLimitGroup group)
        where TBuilder : IEndpointConventionBuilder => builder.WithMetadata(new GroupMetadata(group));

    public static IServiceCollection AddCloseRateLimiting(this IServiceCollection services)
    {
        services.AddRateLimiter(_ => { });
        services.AddOptions<RateLimiterOptions>().Configure<IOptions<RateLimitOptions>>((limiter, limits) =>
        {
            // Per client first: a request refused there does not use up the global limit.
            limiter.GlobalLimiter = PartitionedRateLimiter.CreateChained(
                CreateLimiter(limits.Value, limit => limit.PerClient, ClientAddress.KeyFor),
                CreateLimiter(limits.Value, limit => limit.Global, _ => "everyone"));
            limiter.OnRejected = WriteRejectionAsync;
        });
        return services;
    }

    private static PartitionedRateLimiter<HttpContext> CreateLimiter(
        RateLimitOptions options,
        Func<RateLimit, int> permits,
        Func<HttpContext, string> key) =>
        PartitionedRateLimiter.Create<HttpContext, (RateLimitGroup? Group, string Key)>(context =>
        {
            if (context.GetEndpoint()?.Metadata.GetMetadata<GroupMetadata>() is not { } metadata)
            {
                return RateLimitPartition.GetNoLimiter<(RateLimitGroup?, string)>((null, string.Empty));
            }

            var limit = metadata.Group switch
            {
                RateLimitGroup.Demo => options.Demo,
                RateLimitGroup.Close => options.Close,
                RateLimitGroup.Export => options.Export,
                _ => options.Read,
            };
            return RateLimitPartition.GetFixedWindowLimiter<(RateLimitGroup?, string)>(
                (metadata.Group, key(context)),
                _ => new FixedWindowRateLimiterOptions { PermitLimit = permits(limit), Window = Window, QueueLimit = 0 });
        });

    private static async ValueTask WriteRejectionAsync(OnRejectedContext context, CancellationToken cancellationToken)
    {
        var wait = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter) ? retryAfter : Window;
        var seconds = Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
        var response = context.HttpContext.Response;
        response.StatusCode = StatusCodes.Status429TooManyRequests;
        response.Headers.RetryAfter = seconds;
        await Results.Json(
            new ApiError(RateLimitExceeded, $"Too many requests. Try again in {seconds} seconds."),
            statusCode: StatusCodes.Status429TooManyRequests).ExecuteAsync(context.HttpContext);
    }

    private sealed record GroupMetadata(RateLimitGroup Group);
}
