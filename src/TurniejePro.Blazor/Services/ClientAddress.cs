using Microsoft.AspNetCore.Components.Server.Circuits;

namespace TurniejePro.Blazor.Services;

/// <summary>
/// Adres IP przeglądarki użytkownika w obwodzie Blazor (KAN-350). Blazor Server woła API ze swojego serwera,
/// więc bez tego API widziałoby wszystkich użytkowników pod jednym adresem i limit prób logowania blokowałby
/// wszystkich naraz. <see cref="AuthApiClient"/> przekazuje ten adres w nagłówku <c>X-Forwarded-For</c>.
/// </summary>
public sealed class ClientAddress
{
    public string? Value { get; set; }
}

/// <summary>
/// Zapamiętuje adres przeglądarki przy podłączeniu obwodu. W obsłudze obwodu <see cref="IHttpContextAccessor"/>
/// zwraca kontekst połączenia SignalR z przeglądarką.
/// </summary>
public sealed class ClientAddressCircuitHandler(ClientAddress clientAddress, IHttpContextAccessor httpContextAccessor) : CircuitHandler
{
    public override Task OnConnectionUpAsync(Circuit circuit, CancellationToken cancellationToken)
    {
        var address = httpContextAccessor.HttpContext?.Connection.RemoteIpAddress;
        if (address is not null)
        {
            clientAddress.Value = (address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).ToString();
        }

        return Task.CompletedTask;
    }
}
