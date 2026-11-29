using TurniejePro.Contracts.Teams;
using TurniejePro.Domain;
using TurniejePro.Domain.Payments;
using ContractPaymentStatus = TurniejePro.Contracts.Payments.TeamPaymentStatus;

namespace TurniejePro.Api.Mapping;

public static class TeamMappingExtensions
{
    /// <summary>
    /// <paramref name="tournament"/> jest potrzebny do stanu opłaty wpisowej (turniej bezpłatny czy nieopłacone).
    /// </summary>
    public static TeamResponse ToResponse(this Team team, Tournament tournament)
    {
        ArgumentNullException.ThrowIfNull(team);

        var players = team.Players?
            .Select(p => p.ToResponse())
            .ToList() ?? new List<PlayerResponse>();

        return new TeamResponse(
            team.Id,
            team.TournamentId,
            team.Name,
            team.CaptainId,
            team.ContactEmail,
            (Contracts.Teams.TeamRegistrationStatus)team.Status,
            team.RegisteredAt,
            players,
            team.HasLogo,
            (ContractPaymentStatus)TeamPaymentState.For(team, tournament).Status);
    }

    public static PlayerResponse ToResponse(this Player player)
    {
        return new PlayerResponse(
            player.Id,
            player.FullName,
            player.JerseyNumber);
    }
}
