using Microsoft.Extensions.Options;
using TurniejePro.Domain.Payments;

namespace TurniejePro.Api.Payments;

public static class PaymentsServiceCollectionExtensions
{
    /// <summary>
    /// Rejestruje konfigurację PayPala (sprawdzaną przy starcie) i klienta zależnie od trybu:
    /// <see cref="PayPalMode.Fake"/> → atrapa w pamięci, <see cref="PayPalMode.Sandbox"/> → prawdziwe API sandboxa.
    /// </summary>
    public static IServiceCollection AddPayPal(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<PayPalOptions>()
            .Bind(configuration.GetSection(PayPalOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<PayPalOptions>, PayPalOptionsValidator>();

        var mode = configuration.GetSection(PayPalOptions.SectionName).GetValue(nameof(PayPalOptions.Mode), PayPalMode.Fake);
        if (mode == PayPalMode.Sandbox)
        {
            services.AddSingleton<PayPalAccessTokenCache>();
            services.AddHttpClient<IPayPalClient, PayPalClient>(client => client.Timeout = TimeSpan.FromSeconds(30));
        }
        else
        {
            services.AddSingleton<IPayPalClient, FakePayPalClient>();
        }

        services.AddScoped<TeamPaymentService>();

        return services;
    }
}
