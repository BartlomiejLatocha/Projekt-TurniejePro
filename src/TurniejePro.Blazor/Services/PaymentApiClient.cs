using System.Net.Http.Headers;
using System.Net.Http.Json;
using TurniejePro.Contracts.Payments;

namespace TurniejePro.Blazor.Services;

/// <summary>
/// Klient HTTP do opłaty wpisowej drużyny: konfiguracja PayPal, stan opłaty, zamówienie i potwierdzenie płatności.
/// </summary>
public sealed class PaymentApiClient(HttpClient http)
{
    /// <summary>Konfiguracja płatności (publiczna). Przy błędzie połączenia zwraca null.</summary>
    public async Task<PaymentConfigResponse?> GetConfigAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            return await http.GetFromJsonAsync<PaymentConfigResponse>("api/v1/payments/config", cancellationToken);
        }
        catch (HttpRequestException)
        {
            return null;
        }
    }

    public Task<PaymentCallResult<TeamPaymentResponse>> GetStateAsync(Guid teamId, string accessToken, CancellationToken cancellationToken = default) =>
        SendAsync<TeamPaymentResponse>(HttpMethod.Get, $"api/v1/teams/{teamId}/payment", null, accessToken, cancellationToken);

    /// <summary>Tworzy zamówienie PayPal na opłatę wpisową drużyny (kwota z turnieju).</summary>
    public Task<PaymentCallResult<PaymentOrderResponse>> CreateOrderAsync(Guid teamId, string accessToken, CancellationToken cancellationToken = default) =>
        SendAsync<PaymentOrderResponse>(HttpMethod.Post, $"api/v1/teams/{teamId}/payment/order", null, accessToken, cancellationToken);

    /// <summary>Potwierdza płatność po zatwierdzeniu zamówienia w PayPalu.</summary>
    public Task<PaymentCallResult<TeamPaymentResponse>> CaptureAsync(Guid teamId, string orderId, string accessToken, CancellationToken cancellationToken = default) =>
        SendAsync<TeamPaymentResponse>(HttpMethod.Post, $"api/v1/teams/{teamId}/payment/capture", new CapturePaymentRequest(orderId), accessToken, cancellationToken);

    private async Task<PaymentCallResult<T>> SendAsync<T>(
        HttpMethod method,
        string url,
        object? body,
        string accessToken,
        CancellationToken cancellationToken)
    {
        using var message = new HttpRequestMessage(method, url)
        {
            Content = body is null ? null : JsonContent.Create(body)
        };
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        try
        {
            using var response = await http.SendAsync(message, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return new PaymentCallResult<T>(default, await ApiError.ReadMessageAsync(response, cancellationToken));
            }

            var value = await response.Content.ReadFromJsonAsync<T>(cancellationToken);
            return value is null
                ? new PaymentCallResult<T>(default, "Serwer zwrócił pustą odpowiedź.")
                : new PaymentCallResult<T>(value, null);
        }
        catch (HttpRequestException)
        {
            return new PaymentCallResult<T>(default, "Nie udało się połączyć z serwerem API.");
        }
    }
}

/// <summary>
/// Wynik wywołania płatności: wartość albo komunikat o błędzie (np. kapitan nie zatwierdził płatności w PayPalu).
/// </summary>
public sealed record PaymentCallResult<T>(T? Value, string? ErrorMessage);
