using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using TurniejePro.Contracts.Auth;
using TurniejePro.Data.Identity;

namespace TurniejePro.Tests;

/// <summary>
/// Polityka haseł (KAN-351): min. 8 znaków, wielka i mała litera, cyfra; błędy po polsku z angielskim kodem.
/// Przypadki pojedynczych wymagań są w <see cref="AuthIntegrationTests"/>.
/// </summary>
public class PasswordPolicyTests(CustomWebApplicationFactory factory) : IClassFixture<CustomWebApplicationFactory>
{
    private const string RegisterUrl = "/api/v1/auth/register";
    private readonly HttpClient _client = factory.CreateClient();

    [Fact]
    public async Task Register_PasswordBreakingSeveralRules_ListsEveryMissingRequirement()
    {
        var response = await _client.PostAsJsonAsync(RegisterUrl, new RegisterRequest(NewEmail(), "abcdefgh"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var errors = await ReadErrorsAsync(response);
        Assert.Equal(["PasswordRequiresDigit", "PasswordRequiresUpper"], errors.Keys.Order());
        Assert.Equal("Hasło musi zawierać co najmniej jedną cyfrę.", errors["PasswordRequiresDigit"].Single());
        Assert.Equal("Hasło musi zawierać co najmniej jedną wielką literę (A–Z).", errors["PasswordRequiresUpper"].Single());
    }

    [Theory]
    [InlineData("haslo123")]    // stara polityka: 6 znaków, mała litera i cyfra
    [InlineData("HASLO123")]
    [InlineData("Haslo12")]
    [InlineData("HasloBezCyfr")]
    public async Task Register_PasswordValidUnderOldPolicy_IsNowRejected(string password)
    {
        var response = await _client.PostAsJsonAsync(RegisterUrl, new RegisterRequest(NewEmail(), password));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Theory]
    [InlineData("Haslo123")]
    [InlineData("ABCDEFGh1")]
    [InlineData("Zażółć123")]   // polskie litery są dozwolone, wystarczy jedna wielka A–Z
    public async Task Register_PasswordMeetingAllRules_Returns201(string password)
    {
        var response = await _client.PostAsJsonAsync(RegisterUrl, new RegisterRequest(NewEmail(), password));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task Register_PolishCapitalLetter_DoesNotCountAsUppercase()
    {
        // Identity uznaje za wielkie tylko A–Z, dlatego komunikat i formularz podają zakres liter
        var response = await _client.PostAsJsonAsync(RegisterUrl, new RegisterRequest(NewEmail(), "Żółwiki12"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var errors = await ReadErrorsAsync(response);
        Assert.Equal("Hasło musi zawierać co najmniej jedną wielką literę (A–Z).", errors["PasswordRequiresUpper"].Single());
    }

    [Fact]
    public async Task Register_RejectedPassword_DoesNotCreateAccount()
    {
        var email = NewEmail();
        await _client.PostAsJsonAsync(RegisterUrl, new RegisterRequest(email, "abcdefgh"));

        var retry = await _client.PostAsJsonAsync(RegisterUrl, new RegisterRequest(email, "Haslo123"));

        Assert.Equal(HttpStatusCode.Created, retry.StatusCode);
    }

    [Fact]
    public async Task ExistingAccount_WithOldWeakPassword_CanStillLogIn()
    {
        // Polityka działa przy zakładaniu konta; konta sprzed zmiany logują się dalej starym hasłem
        var email = NewEmail();
        using (var scope = factory.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = new ApplicationUser { UserName = email, Email = email };
            user.PasswordHash = users.PasswordHasher.HashPassword(user, "stare1");
            Assert.True((await users.CreateAsync(user)).Succeeded);
        }

        var response = await _client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(email, "stare1"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Register_EmailWithPolishLetters_GetsPolishMessage()
    {
        var response = await _client.PostAsJsonAsync(RegisterUrl, new RegisterRequest($"łukasz_{Guid.NewGuid():N}@test.pl", "Haslo123"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var errors = await ReadErrorsAsync(response);
        Assert.StartsWith("Nazwa użytkownika może zawierać tylko", errors["InvalidUserName"].Single(), StringComparison.Ordinal);
    }

    [Fact]
    public void Describer_OverridesEveryIdentityMessage_WithPolishText_AndKeepsEnglishCodes()
    {
        var polish = new PolishIdentityErrorDescriber();
        var english = new IdentityErrorDescriber();
        var methods = typeof(IdentityErrorDescriber)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Where(m => m.IsVirtual && m.ReturnType == typeof(IdentityError))
            .ToList();

        Assert.NotEmpty(methods);
        Assert.All(methods, method =>
        {
            var arguments = method.GetParameters().Select(p => p.ParameterType == typeof(int) ? (object)8 : "wartosc").ToArray();
            var translated = (IdentityError)method.Invoke(polish, arguments)!;
            var original = (IdentityError)method.Invoke(english, arguments)!;

            Assert.Equal(original.Code, translated.Code);
            Assert.NotEqual(original.Description, translated.Description);
        });
    }

    [Fact]
    public void PasswordOptions_MatchPolicy()
    {
        using var scope = factory.Services.CreateScope();
        var password = scope.ServiceProvider.GetRequiredService<Microsoft.Extensions.Options.IOptions<IdentityOptions>>().Value.Password;

        Assert.Equal(
            (8, true, true, true, false),
            (password.RequiredLength, password.RequireUppercase, password.RequireLowercase, password.RequireDigit, password.RequireNonAlphanumeric));
    }

    private static string NewEmail() => $"haslo_{Guid.NewGuid():N}@test.pl";

    private static async Task<Dictionary<string, string[]>> ReadErrorsAsync(HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("errors").Deserialize<Dictionary<string, string[]>>()!;
    }
}
