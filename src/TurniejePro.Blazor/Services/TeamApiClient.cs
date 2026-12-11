using System.Net.Http.Headers;
using System.Net.Http.Json;
using TurniejePro.Contracts.Teams;

namespace TurniejePro.Blazor.Services;

/// <summary>
/// Klient HTTP do zgłaszania drużyn w TurniejePro.Api.
/// </summary>
public sealed class TeamApiClient(HttpClient http)
{
    public async Task<TeamRegistrationResult> RegisterTeamAsync(
        CreateTeamRequest request,
        string accessToken,
        CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "api/v1/teams")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        try
        {
            using var response = await http.SendAsync(message, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return TeamRegistrationResult.Failure(await ApiError.ReadMessageAsync(response, cancellationToken));
            }

            var team = await response.Content.ReadFromJsonAsync<TeamResponse>(cancellationToken);
            return team is null
                ? TeamRegistrationResult.Failure("Serwer zwrócił pustą odpowiedź.")
                : TeamRegistrationResult.Success(team);
        }
        catch (HttpRequestException)
        {
            return TeamRegistrationResult.Failure("Nie udało się połączyć z serwerem API.");
        }
    }

    /// <summary>
    /// Wysyła logo drużyny (PNG lub JPG). Wymaga tokenu kapitana albo organizatora turnieju.
    /// </summary>
    public async Task<TeamRegistrationResult> UploadLogoAsync(
        Guid teamId,
        byte[] data,
        string contentType,
        string accessToken,
        CancellationToken cancellationToken = default)
    {
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(data);
        file.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        form.Add(file, "file", contentType == "image/png" ? "logo.png" : "logo.jpg");

        using var message = new HttpRequestMessage(HttpMethod.Put, $"api/v1/teams/{teamId}/logo")
        {
            Content = form
        };
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        try
        {
            using var response = await http.SendAsync(message, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return TeamRegistrationResult.Failure(await ApiError.ReadMessageAsync(response, cancellationToken));
            }

            var team = await response.Content.ReadFromJsonAsync<TeamResponse>(cancellationToken);
            return team is null
                ? TeamRegistrationResult.Failure("Serwer zwrócił pustą odpowiedź.")
                : TeamRegistrationResult.Success(team);
        }
        catch (HttpRequestException)
        {
            return TeamRegistrationResult.Failure("Nie udało się połączyć z serwerem API.");
        }
    }

    /// <summary>
    /// Zwraca zgłoszenia drużyn do turnieju. Przy błędzie połączenia zwraca null.
    /// Z tokenem organizatora API zwraca też e-mail kontaktowy i ID kapitana (KAN-348); bez tokenu tych pól nie ma.
    /// </summary>
    public async Task<IReadOnlyList<TeamResponse>?> GetTeamsAsync(Guid tournamentId, string? accessToken = null, CancellationToken cancellationToken = default)
    {
        try
        {
            return await GetJsonAsync<IReadOnlyList<TeamResponse>>($"api/v1/teams/tournament/{tournamentId}", accessToken, cancellationToken);
        }
        catch (HttpRequestException)
        {
            return null;
        }
    }

    /// <summary>
    /// Akceptuje zgłoszenie drużyny. Wymaga tokenu organizatora.
    /// </summary>
    public Task<TeamRegistrationResult> AcceptTeamAsync(Guid teamId, string accessToken, CancellationToken cancellationToken = default) =>
        SendDecisionAsync($"api/v1/teams/{teamId}/accept", accessToken, cancellationToken);

    /// <summary>
    /// Odrzuca zgłoszenie drużyny. Wymaga tokenu organizatora.
    /// </summary>
    public Task<TeamRegistrationResult> RejectTeamAsync(Guid teamId, string accessToken, CancellationToken cancellationToken = default) =>
        SendDecisionAsync($"api/v1/teams/{teamId}/reject", accessToken, cancellationToken);

    /// <summary>
    /// Wycofuje zgłoszenie drużyny przed startem (KAN-367). Wymaga tokenu kapitana. Opłacone wpisowe wraca przez PayPal.
    /// </summary>
    public Task<TeamRegistrationResult> WithdrawTeamAsync(Guid teamId, string accessToken, CancellationToken cancellationToken = default) =>
        SendDecisionAsync($"api/v1/teams/{teamId}/withdraw", accessToken, cancellationToken);

    /// <summary>
    /// Pobiera drużynę wraz ze składem (publiczny endpoint). Przy błędzie zwraca null.
    /// Kapitan dostaje e-mail i ID kapitana tylko z własnym tokenem (KAN-348).
    /// </summary>
    public async Task<TeamResponse?> GetTeamAsync(Guid teamId, string? accessToken = null, CancellationToken cancellationToken = default)
    {
        try
        {
            return await GetJsonAsync<TeamResponse>($"api/v1/teams/{teamId}", accessToken, cancellationToken);
        }
        catch (HttpRequestException)
        {
            return null;
        }
    }

    private async Task<T?> GetJsonAsync<T>(string url, string? accessToken, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (accessToken is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        }

        using var response = await http.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();

        return await response.Content.ReadFromJsonAsync<T>(cancellationToken);
    }

    /// <summary>
    /// Zapisuje zmiany drużyny: nazwę, kontakt i skład (1–30 zawodników). Wymaga tokenu kapitana albo organizatora.
    /// </summary>
    public async Task<TeamRegistrationResult> UpdateTeamAsync(
        Guid teamId,
        UpdateTeamRequest request,
        string accessToken,
        CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Put, $"api/v1/teams/{teamId}")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        try
        {
            using var response = await http.SendAsync(message, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return TeamRegistrationResult.Failure(await ApiError.ReadMessageAsync(response, cancellationToken));
            }

            var team = await response.Content.ReadFromJsonAsync<TeamResponse>(cancellationToken);
            return team is null
                ? TeamRegistrationResult.Failure("Serwer zwrócił pustą odpowiedź.")
                : TeamRegistrationResult.Success(team);
        }
        catch (HttpRequestException)
        {
            return TeamRegistrationResult.Failure("Nie udało się połączyć z serwerem API.");
        }
    }

    private async Task<TeamRegistrationResult> SendDecisionAsync(string url, string accessToken, CancellationToken cancellationToken)
    {
        using var message = new HttpRequestMessage(HttpMethod.Patch, url);
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        try
        {
            using var response = await http.SendAsync(message, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return TeamRegistrationResult.Failure(await ApiError.ReadMessageAsync(response, cancellationToken));
            }

            var team = await response.Content.ReadFromJsonAsync<TeamResponse>(cancellationToken);
            return team is null
                ? TeamRegistrationResult.Failure("Serwer zwrócił pustą odpowiedź.")
                : TeamRegistrationResult.Success(team);
        }
        catch (HttpRequestException)
        {
            return TeamRegistrationResult.Failure("Nie udało się połączyć z serwerem API.");
        }
    }
}

/// <summary>
/// Wynik zgłoszenia drużyny: zgłoszona drużyna albo komunikat o błędzie.
/// </summary>
public sealed record TeamRegistrationResult(TeamResponse? Team, string? ErrorMessage)
{
    public static TeamRegistrationResult Success(TeamResponse team) => new(team, null);

    public static TeamRegistrationResult Failure(string message) => new(null, message);
}
