using System.Net;
using System.Net.Http.Json;
using TurniejePro.Contracts.Auth;

namespace TurniejePro.Blazor.Services;

/// <summary>
/// Klient HTTP do endpointów rejestracji i logowania w TurniejePro.Api.
/// </summary>
public sealed class AuthApiClient(HttpClient http, ClientAddress clientAddress)
{
    /// <summary>Nagłówek z adresem przeglądarki; API ufa mu tylko od lokalnego serwera Blazora (KAN-350).</summary>
    public const string ForwardedForHeader = "X-Forwarded-For";

    public Task<AuthOutcome> RegisterAsync(RegisterRequest request, CancellationToken cancellationToken = default) =>
        SendAsync("api/v1/auth/register", request, cancellationToken);

    public Task<AuthOutcome> LoginAsync(LoginRequest request, CancellationToken cancellationToken = default) =>
        SendAsync("api/v1/auth/login", request, cancellationToken);

    public Task<AuthOutcome> RefreshAsync(string refreshToken, CancellationToken cancellationToken = default) =>
        SendAsync("api/v1/auth/refresh", new RefreshRequest(refreshToken), cancellationToken);

    /// <summary>
    /// Unieważnia refresh token w API (KAN-355). Błąd sieci jest pomijany: lokalne wylogowanie już się odbyło,
    /// a skradziony token i tak wygaśnie.
    /// </summary>
    public async Task LogoutAsync(string refreshToken, CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await http.PostAsJsonAsync("api/v1/auth/logout", new RefreshRequest(refreshToken), cancellationToken);
        }
        catch (HttpRequestException)
        {
            // Brak połączenia z API: nic więcej nie da się zrobić po stronie klienta.
        }
    }

    private async Task<AuthOutcome> SendAsync<T>(string url, T request, CancellationToken cancellationToken)
    {
        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(request) };
            if (!string.IsNullOrWhiteSpace(clientAddress.Value))
            {
                message.Headers.TryAddWithoutValidation(ForwardedForHeader, clientAddress.Value);
            }

            using var response = await http.SendAsync(message, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                var auth = await response.Content.ReadFromJsonAsync<AuthResponse>(cancellationToken);
                return auth is null
                    ? AuthOutcome.Failure("Serwer zwrócił pustą odpowiedź.")
                    : AuthOutcome.Success(auth);
            }

            return AuthOutcome.Failure(
                await DescribeErrorAsync(response, cancellationToken),
                rejected: response.StatusCode == HttpStatusCode.Unauthorized);
        }
        catch (HttpRequestException)
        {
            return AuthOutcome.Failure("Nie udało się połączyć z serwerem API.");
        }
    }

    private static async Task<string> DescribeErrorAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            return "Nieprawidłowy adres e-mail lub hasło.";
        }

        if (response.StatusCode == HttpStatusCode.Conflict)
        {
            return "Konto o podanym adresie e-mail już istnieje.";
        }

        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            // API podaje w detail, za ile sekund można spróbować ponownie
            return await ApiError.ReadMessageAsync(response, cancellationToken);
        }

        if (response.StatusCode == HttpStatusCode.BadRequest)
        {
            var problem = await response.Content.ReadFromJsonAsync<ProblemBody>(cancellationToken);
            return problem?.Errors is { Count: > 0 } errors
                ? string.Join(" ", errors.Values.SelectMany(messages => messages))
                : "Dane formularza są niepoprawne.";
        }

        return $"Błąd serwera ({(int)response.StatusCode}).";
    }

    // Tylko pole "errors" z ValidationProblemDetails jest potrzebne do wyświetlenia komunikatu.
    private sealed record ProblemBody(Dictionary<string, string[]>? Errors);
}

/// <summary>
/// Wynik wywołania API: albo odpowiedź z tokenem, albo komunikat dla użytkownika.
/// </summary>
/// <param name="Rejected">Prawda, gdy API odrzuciło token (401). Odróżnia to błąd sieci od wygaśnięcia sesji (KAN-355).</param>
public sealed record AuthOutcome(AuthResponse? Response, string? ErrorMessage, bool Rejected = false)
{
    public static AuthOutcome Success(AuthResponse response) => new(response, null);

    public static AuthOutcome Failure(string message, bool rejected = false) => new(null, message, rejected);
}
