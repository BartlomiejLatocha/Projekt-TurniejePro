namespace TurniejePro.Contracts.Tournaments;

public sealed record TournamentDetailsResponse(
    Guid Id,
    string Name,
    string Discipline,
    TournamentFormat Format,
    DateTimeOffset StartsAt,
    int MaxTeams,
    bool IsStarted,
    Guid? OrganizerId,
    int TeamsCount,
    ScoringRulesRequest ScoringRules,
    TournamentStatus Status = TournamentStatus.Draft,
    int MinPlayersPerTeam = 1,
    int MaxPlayersPerTeam = 30,
    decimal EntryFee = 0m,
    string EntryFeeCurrency = "PLN",
    string? Description = null);
