using System.Net.Http.Headers;
using System.Net.Http.Json;
using TurniejePro.Contracts.Common;
using TurniejePro.Contracts.Matches;
using TurniejePro.Contracts.Standings;
using TurniejePro.Contracts.Statistics;
using TurniejePro.Contracts.Tournaments;

namespace TurniejePro.Blazor.Services;

/// <summary>
/// Klient HTTP do turniejów w TurniejePro.Api (lista publiczna i tworzenie przez organizatora).
/// </summary>
public sealed class TournamentApiClient(HttpClient http)
{
    private const int PageSize = 100;

    /// <summary>
    /// Tworzy turniej. Wymaga tokenu organizatora.
    /// </summary>
    public async Task<TournamentCreationResult> CreateTournamentAsync(
        CreateTournamentRequest request,
        string accessToken,
        CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "api/v1/tournaments")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        try
        {
            using var response = await http.SendAsync(message, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return TournamentCreationResult.Failure(await ApiError.ReadMessageAsync(response, cancellationToken));
            }

            var tournament = await response.Content.ReadFromJsonAsync<TournamentDetailsResponse>(cancellationToken);
            return tournament is null
                ? TournamentCreationResult.Failure("Serwer zwrócił pustą odpowiedź.")
                : TournamentCreationResult.Success(tournament);
        }
        catch (HttpRequestException)
        {
            return TournamentCreationResult.Failure("Nie udało się połączyć z serwerem API.");
        }
    }

    /// <summary>
    /// Szkic → Zapisy. Wymaga tokenu organizatora.
    /// </summary>
    public Task<TournamentCreationResult> OpenRegistrationAsync(Guid tournamentId, string accessToken, CancellationToken cancellationToken = default) =>
        SendStatusChangeAsync($"api/v1/tournaments/{tournamentId}/open-registration", accessToken, cancellationToken);

    /// <summary>
    /// Rozpoczyna turniej (W trakcie). Wymaga tokenu organizatora.
    /// </summary>
    public Task<TournamentCreationResult> StartTournamentAsync(Guid tournamentId, string accessToken, CancellationToken cancellationToken = default) =>
        SendStatusChangeAsync($"api/v1/tournaments/{tournamentId}/start", accessToken, cancellationToken);

    /// <summary>
    /// Generuje terminarz turnieju (POST). Wymaga tokenu organizatora. Błąd (np. terminarz już istnieje) wraca jako komunikat.
    /// </summary>
    public async Task<ScheduleLoadResult> GenerateScheduleAsync(
        Guid tournamentId,
        string accessToken,
        GenerateScheduleRequest? request = null,
        CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, $"api/v1/tournaments/{tournamentId}/schedule")
        {
            Content = request is null ? null : JsonContent.Create(request)
        };
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        try
        {
            using var response = await http.SendAsync(message, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return new ScheduleLoadResult(null, await ApiError.ReadMessageAsync(response, cancellationToken));
            }

            var schedule = await response.Content.ReadFromJsonAsync<ScheduleResponse>(cancellationToken);
            return schedule is null
                ? new ScheduleLoadResult(null, "Serwer zwrócił pustą odpowiedź.")
                : new ScheduleLoadResult(schedule, null);
        }
        catch (HttpRequestException)
        {
            return new ScheduleLoadResult(null, "Nie udało się połączyć z serwerem API.");
        }
    }

    /// <summary>
    /// Zmienia datę rundy terminarza (PUT). Wymaga tokenu organizatora. Null usuwa datę („termin do ustalenia”).
    /// </summary>
    public async Task<RoundDateResult> SetRoundDateAsync(
        Guid tournamentId,
        int round,
        DateTimeOffset? date,
        string accessToken,
        CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Put, $"api/v1/tournaments/{tournamentId}/rounds/{round}/date")
        {
            Content = JsonContent.Create(new SetRoundDateRequest(date))
        };
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        try
        {
            using var response = await http.SendAsync(message, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return new RoundDateResult(null, await ApiError.ReadMessageAsync(response, cancellationToken));
            }

            var updated = await response.Content.ReadFromJsonAsync<ScheduleRoundResponse>(cancellationToken);
            return updated is null
                ? new RoundDateResult(null, "Serwer zwrócił pustą odpowiedź.")
                : new RoundDateResult(updated, null);
        }
        catch (HttpRequestException)
        {
            return new RoundDateResult(null, "Nie udało się połączyć z serwerem API.");
        }
    }

    /// <summary>
    /// Aktualizuje dane turnieju (PUT). Wymaga tokenu organizatora.
    /// </summary>
    public async Task<TournamentCreationResult> UpdateTournamentAsync(
        Guid tournamentId,
        UpdateTournamentRequest request,
        string accessToken,
        CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Put, $"api/v1/tournaments/{tournamentId}")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        try
        {
            using var response = await http.SendAsync(message, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return TournamentCreationResult.Failure(await ApiError.ReadMessageAsync(response, cancellationToken));
            }

            var tournament = await response.Content.ReadFromJsonAsync<TournamentDetailsResponse>(cancellationToken);
            return tournament is null
                ? TournamentCreationResult.Failure("Serwer zwrócił pustą odpowiedź.")
                : TournamentCreationResult.Success(tournament);
        }
        catch (HttpRequestException)
        {
            return TournamentCreationResult.Failure("Nie udało się połączyć z serwerem API.");
        }
    }

    /// <summary>
    /// Usuwa turniej (DELETE). Wymaga tokenu organizatora. Zwraca null przy sukcesie albo komunikat o błędzie.
    /// </summary>
    public async Task<string?> DeleteTournamentAsync(Guid tournamentId, string accessToken, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Delete, $"api/v1/tournaments/{tournamentId}");
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        try
        {
            using var response = await http.SendAsync(message, cancellationToken);
            return response.IsSuccessStatusCode
                ? null
                : await ApiError.ReadMessageAsync(response, cancellationToken);
        }
        catch (HttpRequestException)
        {
            return "Nie udało się połączyć z serwerem API.";
        }
    }

    private async Task<TournamentCreationResult> SendStatusChangeAsync(string url, string accessToken, CancellationToken cancellationToken)
    {
        using var message = new HttpRequestMessage(HttpMethod.Patch, url);
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        try
        {
            using var response = await http.SendAsync(message, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return TournamentCreationResult.Failure(await ApiError.ReadMessageAsync(response, cancellationToken));
            }

            var tournament = await response.Content.ReadFromJsonAsync<TournamentDetailsResponse>(cancellationToken);
            return tournament is null
                ? TournamentCreationResult.Failure("Serwer zwrócił pustą odpowiedź.")
                : TournamentCreationResult.Success(tournament);
        }
        catch (HttpRequestException)
        {
            return TournamentCreationResult.Failure("Nie udało się połączyć z serwerem API.");
        }
    }

    /// <summary>
    /// Zwraca terminarz turnieju (publiczny endpoint). Przy błędzie zwraca komunikat z API albo informację o połączeniu.
    /// </summary>
    /// <summary>
    /// Statystyki drużyn turnieju (publiczny endpoint, KAN-329). Przy błędzie zwraca komunikat.
    /// </summary>
    public async Task<StatisticsLoadResult> GetStatisticsAsync(Guid tournamentId, CancellationToken cancellationToken = default)
    {
        try
        {
            var statistics = await http.GetFromJsonAsync<List<TeamStatisticsResponse>>(
                $"api/v1/tournaments/{tournamentId}/statistics", cancellationToken);
            return statistics is null
                ? new StatisticsLoadResult(null, "Serwer zwrócił pustą odpowiedź.")
                : new StatisticsLoadResult(statistics, null);
        }
        catch (HttpRequestException)
        {
            return new StatisticsLoadResult(null, "Nie udało się pobrać statystyk z serwera API.");
        }
    }

    public async Task<ScheduleLoadResult> GetScheduleAsync(Guid tournamentId, CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await http.GetAsync($"api/v1/tournaments/{tournamentId}/schedule", cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return ScheduleLoadResult.Failure(await ApiError.ReadMessageAsync(response, cancellationToken));
            }

            var schedule = await response.Content.ReadFromJsonAsync<ScheduleResponse>(cancellationToken);
            return schedule is null
                ? ScheduleLoadResult.Failure("Serwer zwrócił pustą odpowiedź.")
                : ScheduleLoadResult.Success(schedule);
        }
        catch (HttpRequestException)
        {
            return ScheduleLoadResult.Failure("Nie udało się połączyć z serwerem API.");
        }
    }

    /// <summary>
    /// Zwraca tabelę ligową turnieju (publiczny endpoint). Przy błędzie zwraca komunikat z API albo informację o połączeniu.
    /// </summary>
    public async Task<StandingsLoadResult> GetStandingsAsync(Guid tournamentId, CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await http.GetAsync($"api/v1/tournaments/{tournamentId}/standings", cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return StandingsLoadResult.Failure(await ApiError.ReadMessageAsync(response, cancellationToken));
            }

            var standings = await response.Content.ReadFromJsonAsync<StandingsResponse>(cancellationToken);
            return standings is null
                ? StandingsLoadResult.Failure("Serwer zwrócił pustą odpowiedź.")
                : StandingsLoadResult.Success(standings);
        }
        catch (HttpRequestException)
        {
            return StandingsLoadResult.Failure("Nie udało się połączyć z serwerem API.");
        }
    }

    /// <summary>
    /// Zwraca szczegóły turnieju (w tym liczbę zgłoszonych drużyn). Przy błędzie zwraca null.
    /// Z tokenem organizatora lub admina zwraca także szkic turnieju (KAN-349).
    /// </summary>
    public async Task<TournamentDetailsResponse?> GetTournamentAsync(
        Guid tournamentId,
        string? accessToken = null,
        CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, $"api/v1/tournaments/{tournamentId}");
        if (!string.IsNullOrWhiteSpace(accessToken))
        {
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        }

        try
        {
            using var response = await http.SendAsync(message, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            return await response.Content.ReadFromJsonAsync<TournamentDetailsResponse>(cancellationToken);
        }
        catch (HttpRequestException)
        {
            return null;
        }
    }

    /// <summary>
    /// Zwraca wybraną stronę turniejów z opcjonalnym wyszukiwaniem. Przy błędzie połączenia zwraca null.
    /// </summary>
    public async Task<PagedResponse<TournamentResponse>?> GetTournamentPageAsync(
        int page,
        int pageSize,
        string? search,
        CancellationToken cancellationToken = default)
    {
        var query = $"api/v1/tournaments?page={page}&pageSize={pageSize}";
        if (!string.IsNullOrWhiteSpace(search))
        {
            query += $"&search={Uri.EscapeDataString(search)}";
        }

        try
        {
            return await http.GetFromJsonAsync<PagedResponse<TournamentResponse>>(query, cancellationToken);
        }
        catch (HttpRequestException)
        {
            return null;
        }
    }

    /// <summary>
    /// Zwraca pierwszą stronę turniejów. Przy błędzie połączenia zwraca pustą listę.
    /// </summary>
    public async Task<IReadOnlyList<TournamentResponse>> GetTournamentsAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var page = await http.GetFromJsonAsync<PagedResponse<TournamentResponse>>(
                $"api/v1/tournaments?pageSize={PageSize}",
                cancellationToken);

            return page?.Items ?? [];
        }
        catch (HttpRequestException)
        {
            return [];
        }
    }
}

/// <summary>
/// Wynik tworzenia turnieju: utworzony turniej albo komunikat o błędzie.
/// </summary>
public sealed record TournamentCreationResult(TournamentDetailsResponse? Tournament, string? ErrorMessage)
{
    public static TournamentCreationResult Success(TournamentDetailsResponse tournament) => new(tournament, null);

    public static TournamentCreationResult Failure(string message) => new(null, message);
}

/// <summary>
/// Wynik pobrania terminarza: terminarz albo komunikat dla użytkownika.
/// </summary>
public sealed record ScheduleLoadResult(ScheduleResponse? Schedule, string? ErrorMessage)
{
    public static ScheduleLoadResult Success(ScheduleResponse schedule) => new(schedule, null);

    public static ScheduleLoadResult Failure(string message) => new(null, message);
}

/// <summary>
/// Wynik pobrania tabeli ligowej: tabela albo komunikat dla użytkownika.
/// </summary>
public sealed record RoundDateResult(ScheduleRoundResponse? Round, string? ErrorMessage);

public sealed record StatisticsLoadResult(IReadOnlyList<TeamStatisticsResponse>? Statistics, string? ErrorMessage);

public sealed record StandingsLoadResult(StandingsResponse? Standings, string? ErrorMessage)
{
    public static StandingsLoadResult Success(StandingsResponse standings) => new(standings, null);

    public static StandingsLoadResult Failure(string message) => new(null, message);
}
