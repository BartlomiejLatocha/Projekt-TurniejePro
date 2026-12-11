using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TurniejePro.Data.Identity;
using TurniejePro.Data.Repositories;
using TurniejePro.Domain.Repositories;

namespace TurniejePro.Data;

/// <summary>
/// Metody rozszerzające do rejestracji usług warstwy danych i Identity w kontenerze DI.
/// </summary>
public static class DependencyInjection
{
    public static IServiceCollection AddDataServices(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddHttpContextAccessor();

        var connectionString = configuration.GetConnectionString("DefaultConnection")
            ?? "Data Source=turniejepro.db";

        services.AddDbContext<TurniejeProDbContext>(options =>
            options.UseSqlite(connectionString));

        services.AddIdentityCore<ApplicationUser>(options =>
        {
            // Polityka KAN-352: min. 8 znaków, wielka i mała litera, cyfra (znaki specjalne nie są wymagane)
            options.Password.RequiredLength = 8;
            options.Password.RequireUppercase = true;
            options.Password.RequireLowercase = true;
            options.Password.RequireDigit = true;
            options.Password.RequireNonAlphanumeric = false;
            options.User.RequireUniqueEmail = true;
        })
        .AddErrorDescriber<PolishIdentityErrorDescriber>()
        .AddRoles<IdentityRole<Guid>>()
        .AddEntityFrameworkStores<TurniejeProDbContext>()
        .AddSignInManager();

        services.AddScoped(typeof(IRepository<>), typeof(Repository<>));
        services.AddScoped<ITournamentRepository, TournamentRepository>();
        services.AddScoped<ITeamRepository, TeamRepository>();
        services.AddScoped<IMatchRepository, MatchRepository>();
        services.AddScoped<IUnitOfWork, UnitOfWork>();

        return services;
    }
}
