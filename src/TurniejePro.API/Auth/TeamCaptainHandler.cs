using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using TurniejePro.Domain;

namespace TurniejePro.Api.Auth;

/// <summary>
/// Przepuszcza tylko kapitana drużyny. Drużyna bez kapitana (<c>CaptainId == null</c>) nie przepuszcza nikogo.
/// </summary>
public sealed class TeamCaptainHandler : AuthorizationHandler<TeamCaptainRequirement, Team>
{
    protected override Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        TeamCaptainRequirement requirement,
        Team resource)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(resource);

        var subject = context.User.FindFirst(JwtRegisteredClaimNames.Sub)?.Value
            ?? context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;

        if (resource.CaptainId is { } captainId && Guid.TryParse(subject, out var userId) && userId == captainId)
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}
