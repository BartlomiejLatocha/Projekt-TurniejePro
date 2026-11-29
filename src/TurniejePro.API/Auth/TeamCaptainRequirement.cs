using Microsoft.AspNetCore.Authorization;

namespace TurniejePro.Api.Auth;

/// <summary>
/// Wymaganie: użytkownik jest kapitanem drużyny (<c>Team.CaptainId</c> równe claimowi <c>sub</c>). Bez wyjątku dla
/// administratora: wpisowe płaci tylko kapitan. Sprawdza je <see cref="TeamCaptainHandler"/>.
/// </summary>
public sealed class TeamCaptainRequirement : IAuthorizationRequirement
{
}
