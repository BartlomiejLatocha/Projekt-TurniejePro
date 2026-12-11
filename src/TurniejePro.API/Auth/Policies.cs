namespace TurniejePro.Api.Auth;

public static class Policies
{
    public const string CreateTournament = "CreateTournament";
    public const string RegisterTeam = "RegisterTeam";

    /// <summary>
    /// Polityka zasobowa: tylko organizator danego turnieju albo administrator. Sprawdzana w kontrolerze przez
    /// <c>IAuthorizationService.AuthorizeAsync(User, tournament, Policies.ManageTournament)</c> po wczytaniu turnieju.
    /// </summary>
    public const string ManageTournament = "ManageTournament";

    /// <summary>
    /// Polityka zasobowa dla wyników meczów: tylko organizator turnieju albo administrator (kapitan nie).
    /// Dziś ma to samo wymaganie co <see cref="ManageTournament"/>, ale jest osobna, żeby zmiana zasad wpisywania
    /// wyników (np. zgłaszanie wyniku przez kapitana) dotyczyła jednego miejsca. Sprawdzana w kontrolerze przez
    /// <c>IAuthorizationService.AuthorizeAsync(User, tournament, Policies.EnterResults)</c>, nie przez atrybut.
    /// </summary>
    public const string EnterResults = "EnterResults";

    /// <summary>
    /// Polityka zasobowa dla opłaty wpisowej: tylko kapitan drużyny (organizator i administrator nie płacą za cudzą
    /// drużynę). Sprawdzana w kontrolerze przez <c>IAuthorizationService.AuthorizeAsync(User, team, Policies.PayEntryFee)</c>.
    /// </summary>
    public const string PayEntryFee = "PayEntryFee";

    /// <summary>
    /// Polityka zasobowa dla wycofania zgłoszenia (KAN-367): tylko kapitan drużyny. Organizator wycofuje
    /// zgłoszenie przez odrzucenie, a nie w imieniu kapitana.
    /// </summary>
    public const string WithdrawTeam = "WithdrawTeam";
}
