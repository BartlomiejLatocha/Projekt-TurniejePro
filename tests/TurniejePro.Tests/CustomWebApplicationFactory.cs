using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using TurniejePro.Data;
using TurniejePro.Tests.Controllers;

namespace TurniejePro.Tests;

public class CustomWebApplicationFactory : WebApplicationFactory<Program>
{
    private SqliteConnection? _connection;
    private string? _databaseFile;

    /// <summary>
    /// Baza w pliku tymczasowym zamiast wspólnego połączenia w pamięci. Włączają ją testy, które wysyłają
    /// równoległe żądania: <see cref="SqliteConnection"/> nie jest bezpieczne wątkowo, więc dwa żądania na jednym
    /// połączeniu potrafią się wywrócić (np. <c>List.RemoveAt</c> w <c>SqliteConnection.RemoveCommand</c>).
    /// Z plikiem każdy <see cref="TurniejeProDbContext"/> ma własne połączenie, tak jak w produkcji.
    /// </summary>
    protected virtual bool UseFileDatabase => false;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("Jwt:Key", "TestSecretKey_MustBeAtLeast32CharactersLong_ForJwtValidation!");
        builder.UseSetting("Jwt:Issuer", "TurniejeProTest");
        builder.UseSetting("Jwt:Audience", "TurniejeProTest");
        builder.UseSetting("Jwt:ExpiresMinutes", "60");

        // Testy nigdy nie łączą się z PayPalem, nawet gdy ktoś ma w User Secrets PayPal:Mode=Sandbox
        builder.UseSetting("PayPal:Mode", "Fake");

        // Domyślne testy startują z pustą bazą bez danych demo (osobne testy weryfikują seed demo)
        builder.UseSetting("DevSeed:SeedDemoData", "false");

        // Wszystkie żądania z TestServer mają ten sam (pusty) adres, więc zwykłe testy nie mogą trafiać w limit prób
        // logowania. Sam limit sprawdza AuthRateLimitingIntegrationTests z niskim progiem.
        builder.UseSetting("RateLimiting:Auth:PermitLimit", "100000");

        builder.ConfigureServices(services =>
        {
            services.AddControllers()
                .AddApplicationPart(typeof(TestAuthorizationController).Assembly);

            var dbContextDescriptor = services.SingleOrDefault(
                d => d.ServiceType == typeof(DbContextOptions<TurniejeProDbContext>));

            if (dbContextDescriptor != null)
            {
                services.Remove(dbContextDescriptor);
            }

            if (UseFileDatabase)
            {
                _databaseFile = Path.Combine(Path.GetTempPath(), $"turniejepro-test-{Guid.NewGuid():N}.db");

                // Bez puli połączeń, żeby po teście dało się usunąć plik
                var connectionString = new SqliteConnectionStringBuilder
                {
                    DataSource = _databaseFile,
                    Pooling = false
                }.ToString();

                services.AddDbContext<TurniejeProDbContext>(options => options.UseSqlite(connectionString));
                return;
            }

            _connection = new SqliteConnection("DataSource=:memory:");
            _connection.Open();

            services.AddDbContext<TurniejeProDbContext>(options =>
            {
                options.UseSqlite(_connection);
            });
        });
    }

    protected override IHost CreateHost(IHostBuilder builder)
    {
        var host = base.CreateHost(builder);

        using (var scope = host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TurniejeProDbContext>();

            db.Database.EnsureCreated();

            if (!db.Tournaments.Any(t => t.Id == Guid.Empty))
            {
                // Bezpośrednie wstawienie SQL omija nadpisywanie Guid.Empty przez EF Core (Status = 1: RegistrationOpen)
                db.Database.ExecuteSqlRaw(@"
                    INSERT INTO Tournaments (Id, Name, Discipline, Format, StartsAt, MaxTeams, Status)
                    VALUES ('00000000-0000-0000-0000-000000000000', 'Turniej Testowy', 'E-Sport', 0, '2026-01-01 00:00:00', 16, 1);
                ");
            }
        }

        return host;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            _connection?.Dispose();

            if (_databaseFile is not null)
            {
                foreach (var file in new[] { _databaseFile, _databaseFile + "-wal", _databaseFile + "-shm", _databaseFile + "-journal" })
                {
                    File.Delete(file);
                }
            }
        }
    }
}
