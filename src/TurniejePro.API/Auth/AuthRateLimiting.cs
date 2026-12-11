using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using TurniejePro.Api.Errors;

namespace TurniejePro.Api.Auth;

/// <summary>
/// Limit prób logowania i rejestracji z jednego adresu IP (KAN-350, docs/authorization.md).
/// Wartości z sekcji <c>RateLimiting:Auth</c>.
/// </summary>
public sealed class AuthRateLimitOptions
{
    public const string SectionName = "RateLimiting:Auth";

    /// <summary>Ile żądań do jednego endpointu może wysłać jeden adres IP w oknie.</summary>
    public int PermitLimit { get; set; } = 10;

    /// <summary>Długość okna w sekundach.</summary>
    public int WindowSeconds { get; set; } = 60;
}

/// <summary>Nazwy polityk limitu żądań.</summary>
public static class RateLimitPolicies
{
    /// <summary>Logowanie i rejestracja: osobny limit dla każdego endpointu i adresu IP.</summary>
    public const string Auth = "auth";
}

public static partial class AuthRateLimitingExtensions
{
    public static IServiceCollection AddAuthRateLimiting(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<AuthRateLimitOptions>()
            .Bind(configuration.GetSection(AuthRateLimitOptions.SectionName))
            .Validate(o => o.PermitLimit > 0, "RateLimiting:Auth:PermitLimit musi być większe od 0.")
            .Validate(o => o.WindowSeconds > 0, "RateLimiting:Auth:WindowSeconds musi być większe od 0.")
            .ValidateOnStart();

        // Blazor Server woła API ze swojego serwera, więc przekazuje adres przeglądarki w X-Forwarded-For.
        // Nagłówek jest brany pod uwagę tylko od zaufanych proxy (domyślnie loopback, czyli lokalny serwer Blazora),
        // inaczej każdy mógłby obejść limit, podając w nagłówku losowy adres.
        services.Configure<ForwardedHeadersOptions>(options => options.ForwardedHeaders = ForwardedHeaders.XForwardedFor);

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = WriteRejectionAsync;

            options.AddPolicy(RateLimitPolicies.Auth, httpContext =>
            {
                var settings = httpContext.RequestServices.GetRequiredService<IOptions<AuthRateLimitOptions>>().Value;

                return RateLimitPartition.GetFixedWindowLimiter(PartitionKey(httpContext), _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = settings.PermitLimit,
                    Window = TimeSpan.FromSeconds(settings.WindowSeconds),
                    QueueLimit = 0,
                    AutoReplenishment = true
                });
            });
        });

        return services;
    }

    /// <summary>Nagłówki proxy i limit żądań. Wywołać przed uwierzytelnianiem.</summary>
    public static WebApplication UseAuthRateLimiting(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.UseForwardedHeaders();
        app.UseRateLimiter();

        return app;
    }

    /// <summary>Klucz licznika: adres IP i ścieżka. Osobny licznik dla logowania i rejestracji, więc nieudane logowania nie blokują założenia konta.</summary>
    public static string PartitionKey(HttpContext httpContext)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        var address = httpContext.Connection.RemoteIpAddress?.ToString() ?? "nieznany";
        return $"{address}|{httpContext.Request.Path.Value?.ToUpperInvariant()}";
    }

    private static async ValueTask WriteRejectionAsync(OnRejectedContext context, CancellationToken cancellationToken)
    {
        var httpContext = context.HttpContext;
        var seconds = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter)
            ? Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds))
            : (int?)null;

        if (seconds is not null)
        {
            httpContext.Response.Headers.RetryAfter = seconds.Value.ToString(CultureInfo.InvariantCulture);
        }

        LogRejected(
            httpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(AuthRateLimitingExtensions)),
            httpContext.Request.Path,
            httpContext.Connection.RemoteIpAddress?.ToString());

        var problem = new ProblemDetails
        {
            Status = StatusCodes.Status429TooManyRequests,
            Title = ProblemTitles.TooManyRequests,
            Detail = seconds is null
                ? "Zbyt wiele prób. Spróbuj ponownie za chwilę."
                : $"Zbyt wiele prób. Spróbuj ponownie za {seconds} s."
        };

        var problemDetails = httpContext.RequestServices.GetRequiredService<IProblemDetailsService>();
        await problemDetails.WriteAsync(new ProblemDetailsContext { HttpContext = httpContext, ProblemDetails = problem });
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Przekroczony limit prób dla {Path} z adresu {Address}")]
    private static partial void LogRejected(ILogger logger, PathString path, string? address);
}
