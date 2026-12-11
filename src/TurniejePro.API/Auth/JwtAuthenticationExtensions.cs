using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Microsoft.AspNetCore.Authorization;

namespace TurniejePro.Api.Auth;

public static class JwtAuthenticationExtensions
{
    public static IServiceCollection AddJwtAuthentication(this IServiceCollection services, IConfiguration configuration)
    {
        // 1. Walidacja opcji konfiguracyjnych
        services.AddOptions<JwtOptions>()
            .Bind(configuration.GetSection("Jwt"))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        // 2. Rejestracja serwisu tokenów
        services.AddScoped<ITokenService, JwtTokenService>();
        services.AddScoped<IRefreshTokenService, RefreshTokenService>();

        // 3. Konfiguracja uwierzytelniania z wyłączonym mapowaniem claimów wejściowych
        services.AddAuthentication(options =>
        {
            options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
            options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
        })
        .AddJwtBearer(options =>
        {
            options.MapInboundClaims = false; // Kluczowe dla [Authorize(Roles = "...")] z użyciem claimu "role"
        });

        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IOptions<JwtOptions>>((bearer, opts) =>
            {
                var jwt = opts.Value;
                bearer.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidIssuer = jwt.Issuer,
                    ValidAudience = jwt.Audience,
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.Key)),
                    ValidateIssuer = true,
                    ValidateAudience = true,
                    ValidateLifetime = true,
                    ValidateIssuerSigningKey = true,
                    RoleClaimType = "role",
                    NameClaimType = "name"
                };
            });

        services.AddAuthorizationBuilder()
            .SetFallbackPolicy(new AuthorizationPolicyBuilder()
                .RequireAuthenticatedUser()
                .Build())
            .AddPolicy(Policies.CreateTournament, p => p.RequireAuthenticatedUser())
            .AddPolicy(Policies.RegisterTeam, p => p.RequireAuthenticatedUser())
            .AddPolicy(Policies.ManageTournament, p => p
                .RequireAuthenticatedUser()
                .AddRequirements(new TournamentOrganizerRequirement()))
            .AddPolicy(Policies.EnterResults, p => p
                .RequireAuthenticatedUser()
                .AddRequirements(new TournamentOrganizerRequirement()))
            .AddPolicy(Policies.PayEntryFee, p => p
                .RequireAuthenticatedUser()
                .AddRequirements(new TeamCaptainRequirement()))
            .AddPolicy(Policies.WithdrawTeam, p => p
                .RequireAuthenticatedUser()
                .AddRequirements(new TeamCaptainRequirement()));

        services.AddSingleton<IAuthorizationHandler, TournamentOrganizerHandler>();
        services.AddSingleton<IAuthorizationHandler, TeamCaptainHandler>();

        return services;
    }
}
