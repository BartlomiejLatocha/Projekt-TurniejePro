using TurniejePro.Api.Auth;
using TurniejePro.Api.Errors;
using TurniejePro.Api.Exports;
using TurniejePro.Api.Payments;
using TurniejePro.Api.Realtime;
using TurniejePro.Api.Startup;
using TurniejePro.Data;
using TurniejePro.Domain.Scheduling;
using TurniejePro.Domain.Statistics;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddDataServices(builder.Configuration);
builder.Services.AddControllers();
builder.Services.AddScoped<ScheduleService>();
builder.Services.AddScoped<MatchResultService>();
builder.Services.AddScoped<TeamStatisticsService>();
builder.Services.AddScoped<TournamentExportQuery>();
builder.Services.AddSingleton(TimeProvider.System); // data w nazwie pobieranego pliku; testy mogą podstawić własny zegar

builder.Services.AddJwtAuthentication(builder.Configuration);
builder.Services.AddApiErrorHandling();
builder.Services.AddAuthRateLimiting(builder.Configuration); // limit prób logowania i rejestracji na adres IP (KAN-350)
builder.Services.AddPayPal(builder.Configuration); // tryb Fake (domyślny) albo Sandbox; produkcyjny PayPal zablokowany
builder.Services.AddRealtime(); // SignalR: powiadomienia o wynikach na żywo (docs/realtime.md)

// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi(options =>
{
    options.AddDocumentTransformer((document, context, ct) =>
    {
        document.Info.Title = "TurniejePro API";
        document.Info.Version = "v1";
        document.Info.Description = "API do organizacji turniejów sportowych.";
        return Task.CompletedTask;
    });
});

var app = builder.Build();

// Migracje i role w każdym środowisku; konto testowe organizatora tylko w Development (DevSeed w User Secrets)
await app.InitializeDatabaseAsync();

// Błędy jako ProblemDetails z polskimi tytułami; wyjątki domenowe → 400/404/409 (docs/api-contracts.md)
app.UseApiErrorHandling();  

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi().AllowAnonymous();                                  // /openapi/v1.json
    app.UseSwaggerUI(o => o.SwaggerEndpoint("/openapi/v1.json", "TurniejePro API v1"));  // /swagger
}

app.UseHttpsRedirection();

// X-Forwarded-For tylko od lokalnego serwera Blazora, potem limit prób logowania i rejestracji (429)
app.UseAuthRateLimiting();

app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();
app.MapRealtime(); // hub /hubs/tournaments, dostępny bez logowania

app.Run();

public partial class Program { }
