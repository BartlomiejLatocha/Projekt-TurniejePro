using TurniejePro.Contracts.Matches;

namespace TurniejePro.Contracts.Realtime;

/// <summary>
/// Kontrakt hubu SignalR z powiadomieniami o turnieju (KAN-324): adres, metody wywoływane przez klienta
/// i zdarzenia wysyłane przez serwer. Opis w docs/realtime.md.
/// </summary>
public static class TournamentHubContract
{
    /// <summary>Adres hubu względem adresu API, np. https://localhost:7081/hubs/tournaments.</summary>
    public const string Path = "/hubs/tournaments";

    /// <summary>Klient → serwer: zacznij dostawać powiadomienia o turnieju (argument: id turnieju).</summary>
    public const string JoinTournament = "JoinTournament";

    /// <summary>Klient → serwer: przestań dostawać powiadomienia o turnieju (argument: id turnieju).</summary>
    public const string LeaveTournament = "LeaveTournament";

    /// <summary>Serwer → klient: zapisano wynik meczu (argument: <see cref="MatchResultUpdatedNotification"/>).</summary>
    public const string MatchResultUpdated = "MatchResultUpdated";
}

/// <summary>
/// Powiadomienie o zapisanym wyniku meczu. Wysyłane po zapisie w bazie, tylko do klientów zapisanych na ten turniej.
/// Zapis wyniku może zmienić też tabelę i kolejną rundę pucharu, więc klient po jego otrzymaniu
/// pobiera ponownie tabelę lub terminarz z API.
/// </summary>
/// <param name="TournamentId">Turniej, w którym zapisano wynik.</param>
/// <param name="Match">Mecz po zapisie, w tym samym kształcie co odpowiedź PUT .../matches/{matchId}/result.</param>
/// <param name="UpdatedAt">Chwila wysłania powiadomienia (UTC), np. do pomiaru czasu propagacji.</param>
public sealed record MatchResultUpdatedNotification(Guid TournamentId, MatchResponse Match, DateTimeOffset UpdatedAt);
