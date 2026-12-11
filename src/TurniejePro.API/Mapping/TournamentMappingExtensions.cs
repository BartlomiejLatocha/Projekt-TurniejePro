using TurniejePro.Contracts.Tournaments;
using TurniejePro.Domain;

namespace TurniejePro.Api.Mapping;

public static class TournamentMappingExtensions
{
    public static TournamentResponse ToResponse(this Tournament tournament)
    {
        return new TournamentResponse(
            tournament.Id,
            tournament.Name,
            tournament.Discipline,
            (Contracts.Tournaments.TournamentFormat)tournament.Format,
            tournament.StartsAt,
            tournament.MaxTeams,
            tournament.OrganizerId,
            tournament.MinPlayersPerTeam,
            tournament.MaxPlayersPerTeam,
            tournament.EntryFee,
            tournament.EntryFeeCurrency);
    }

    public static TournamentDetailsResponse ToDetailsResponse(this Tournament tournament)
    {
        return new TournamentDetailsResponse(
            tournament.Id,
            tournament.Name,
            tournament.Discipline,
            (Contracts.Tournaments.TournamentFormat)tournament.Format,
            tournament.StartsAt,
            tournament.MaxTeams,
            tournament.IsStarted,
            tournament.OrganizerId,
            // Licznik zgodny z limitem: odrzucone i wycofane zgłoszenia nie zajmują miejsca (KAN-367)
            tournament.ActiveTeamsCount,
            new ScoringRulesRequest(
                tournament.ScoringRules.PointsForWin,
                tournament.ScoringRules.PointsForDraw,
                tournament.ScoringRules.PointsForLoss,
                tournament.ScoringRules.AllowDraws),
            (Contracts.Tournaments.TournamentStatus)tournament.Status,
            tournament.MinPlayersPerTeam,
            tournament.MaxPlayersPerTeam,
            tournament.EntryFee,
            tournament.EntryFeeCurrency,
            tournament.Description);
    }
}
