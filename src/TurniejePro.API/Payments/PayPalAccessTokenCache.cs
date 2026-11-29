namespace TurniejePro.Api.Payments;

/// <summary>
/// Token OAuth 2.0 PayPala trzymany w pamięci aż do wygaśnięcia (z zapasem minuty). Singleton, bo klient HTTP jest
/// tworzony na nowo dla każdego żądania. Pobieranie tokenu jest szeregowane, żeby równoległe żądania nie prosiły
/// PayPala o kilka tokenów naraz.
/// </summary>
public sealed class PayPalAccessTokenCache : IDisposable
{
    private static readonly TimeSpan SafetyMargin = TimeSpan.FromMinutes(1);

    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly TimeProvider _timeProvider;
    private string? _token;
    private DateTimeOffset _expiresAt;

    public PayPalAccessTokenCache(TimeProvider timeProvider)
    {
        _timeProvider = timeProvider;
    }

    /// <summary>
    /// Zwraca ważny token; gdy go nie ma albo wygasa, pobiera nowy przez <paramref name="fetch"/>
    /// (token i czas ważności w sekundach).
    /// </summary>
    public async Task<string> GetAsync(Func<CancellationToken, Task<(string Token, int ExpiresInSeconds)>> fetch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(fetch);

        if (TryGetValid() is { } cached)
        {
            return cached;
        }

        await _lock.WaitAsync(cancellationToken);
        try
        {
            if (TryGetValid() is { } refreshed)
            {
                return refreshed;
            }

            var (token, expiresIn) = await fetch(cancellationToken);
            _token = token;
            _expiresAt = _timeProvider.GetUtcNow().AddSeconds(expiresIn) - SafetyMargin;
            return token;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Unieważnia token, np. gdy PayPal odrzucił go jako nieważny.</summary>
    public void Invalidate() => _token = null;

    public void Dispose() => _lock.Dispose();

    private string? TryGetValid() =>
        _token is not null && _timeProvider.GetUtcNow() < _expiresAt ? _token : null;
}
