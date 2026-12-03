using TurniejePro.Contracts.Realtime;

namespace TurniejePro.Api.Realtime;

/// <summary>Rejestracja SignalR i powiadomień na żywo (KAN-324).</summary>
public static class RealtimeServiceCollectionExtensions
{
    public static IServiceCollection AddRealtime(this IServiceCollection services)
    {
        services.AddSignalR();
        services.AddSingleton<IMatchResultNotifier, SignalRMatchResultNotifier>();
        return services;
    }

    public static IEndpointRouteBuilder MapRealtime(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapHub<TournamentHub>(TournamentHubContract.Path);
        return endpoints;
    }
}
