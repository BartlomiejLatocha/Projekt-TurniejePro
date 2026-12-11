using TurniejePro.Contracts.Auth;

namespace TurniejePro.Blazor.Services;

/// <summary>
/// Dane zalogowanego użytkownika. Żyje w obwodzie (circuit) Blazor Server, a po odświeżeniu strony jest odtwarzana
/// z pamięci przeglądarki (<see cref="SessionPersistence"/>).
/// <para>
/// Access token jest odświeżany refresh tokenem (KAN-355) pod koniec swojego czasu życia, tak żeby sesja nie kończyła się
/// po godzinie pracy. Sesja wygasa dopiero wtedy, gdy odświeżenie się nie uda albo API odrzuci refresh token.
/// </para>
/// </summary>
public sealed class AuthSession(AuthApiClient auth) : IDisposable
{
    // Odświeżamy co najwyżej 5 minut przed końcem; przy krótkim tokenie (np. w testach) bierzemy 1/5 czasu życia.
    private static readonly TimeSpan MaxRefreshLead = TimeSpan.FromMinutes(5);

    private AuthResponse? session;
    private Timer? refreshTimer;
    private Timer? expiryTimer;
    private bool refreshing;

    /// <summary>Bieżąca sesja albo null, gdy nikt nie jest zalogowany lub token wygasł.</summary>
    public AuthResponse? Current => session is { } active && active.ExpiresAt > DateTimeOffset.UtcNow ? active : null;

    public bool IsLoggedIn => Current is not null;

    /// <summary>Prawda, gdy ostatnia sesja wygasła (także po odświeżeniu strony). Login pokazuje wtedy komunikat.</summary>
    public bool WasExpired { get; private set; }

    /// <summary>
    /// Zgłaszane po zalogowaniu, odświeżeniu, wylogowaniu i wygaśnięciu, żeby komponenty mogły się odświeżyć.
    /// Komponenty obsługują je przez InvokeAsync, bo zdarzenia przychodzą z wątku timera.
    /// </summary>
    public event Action? Changed;

    public void Start(AuthResponse response)
    {
        WasExpired = false;
        SetSession(response);
    }

    /// <summary>
    /// Odtwarza sesję zapisaną w przeglądarce po odświeżeniu strony. Gdy access token już wygasł, próbuje go odświeżyć
    /// refresh tokenem. Zwraca false, gdy sesji nie da się przywrócić.
    /// </summary>
    public async Task<bool> RestoreAsync(AuthResponse saved, CancellationToken cancellationToken = default)
    {
        if (saved.ExpiresAt > DateTimeOffset.UtcNow)
        {
            SetSession(saved);
            return true;
        }

        session = saved;
        if (await RefreshAsync(cancellationToken))
        {
            return true;
        }

        Expire();
        return false;
    }

    /// <summary>
    /// Odświeża access token refresh tokenem (rotacja po stronie API). Zwraca false, gdy odświeżenie się nie udało.
    /// Odrzucony refresh token (401) kończy sesję od razu; błąd sieci zostawia sesję do jej wygaśnięcia.
    /// </summary>
    public async Task<bool> RefreshAsync(CancellationToken cancellationToken = default)
    {
        if (refreshing || session?.RefreshToken is not { } refreshToken)
        {
            return false;
        }

        refreshing = true;
        try
        {
            var outcome = await auth.RefreshAsync(refreshToken, cancellationToken);
            if (outcome.Response is { } fresh)
            {
                SetSession(fresh);
                return true;
            }

            if (outcome.Rejected)
            {
                Expire();
            }

            return false;
        }
        finally
        {
            refreshing = false;
        }
    }

    /// <summary>
    /// Wylogowanie: czyści sesję lokalnie od razu, a potem unieważnia refresh token w API (KAN-355).
    /// </summary>
    public async Task LogoutAsync(CancellationToken cancellationToken = default)
    {
        var refreshToken = session?.RefreshToken;
        Clear();

        if (refreshToken is not null)
        {
            await auth.LogoutAsync(refreshToken, cancellationToken);
        }
    }

    public void Clear()
    {
        DisposeTimers();
        session = null;
        Changed?.Invoke();
    }

    public bool IsInRole(string role) => Current?.Roles.Contains(role) ?? false;

    public bool IsInAnyRole(IEnumerable<string> roles) => roles.Any(IsInRole);

    /// <summary>
    /// Czy zalogowany użytkownik może zarządzać zasobem należącym do <paramref name="ownerId"/>
    /// (np. organizator turnieju). Administrator może zarządzać każdym zasobem.
    /// </summary>
    public bool IsOwner(Guid? ownerId) =>
        Current is not null
        && (IsInRole(RoleNames.Admin) || (ownerId is { } id && id == Current.UserId));

    public void Dispose() => DisposeTimers();

    private void SetSession(AuthResponse response)
    {
        session = response;
        ScheduleTimers(response.ExpiresAt);
        Changed?.Invoke();
    }

    private void ScheduleTimers(DateTimeOffset expiresAt)
    {
        DisposeTimers();

        var remaining = expiresAt - DateTimeOffset.UtcNow;
        if (remaining < TimeSpan.Zero)
        {
            remaining = TimeSpan.Zero;
        }

        if (session?.RefreshToken is not null)
        {
            var lead = TimeSpan.FromTicks(Math.Min(remaining.Ticks / 5, MaxRefreshLead.Ticks));
            refreshTimer = new Timer(_ => RefreshInBackground(), null, remaining - lead, Timeout.InfiniteTimeSpan);
        }

        expiryTimer = new Timer(_ => Expire(), null, remaining, Timeout.InfiniteTimeSpan);
    }

    private async void RefreshInBackground()
    {
        try
        {
            await RefreshAsync();
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            // Błąd sieci: sesja zostaje, a jeśli odświeżenie się nie uda, wygaśnie we własnym terminie.
        }
    }

    private void Expire()
    {
        if (session is null)
        {
            return;
        }

        DisposeTimers();
        session = null;
        WasExpired = true;
        Changed?.Invoke();
    }

    private void DisposeTimers()
    {
        refreshTimer?.Dispose();
        refreshTimer = null;
        expiryTimer?.Dispose();
        expiryTimer = null;
    }
}
