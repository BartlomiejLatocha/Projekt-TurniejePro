using System.Net;
using System.Net.Http.Json;
using TurniejePro.Api.Auth;
using TurniejePro.Contracts.Auth;
using Xunit;

namespace TurniejePro.Tests;

public class AuthIntegrationTests : IClassFixture<CustomWebApplicationFactory>
{
    private readonly HttpClient _client;

    public AuthIntegrationTests(CustomWebApplicationFactory factory)
    {
        _client = factory.CreateClient();
    }

    [Fact]
    public async Task Register_WithValidData_Returns201Created()
    {
        // Arrange
        var request = new RegisterRequest($"user_{Guid.NewGuid()}@test.com", "StrongPassword123!");

        // Act
        var response = await _client.PostAsJsonAsync("/api/v1/auth/register", request);

        // Assert
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var authResponse = await response.Content.ReadFromJsonAsync<AuthResponse>();
        Assert.NotNull(authResponse);
        Assert.NotEmpty(authResponse.AccessToken);
    }

    [Fact]
    public async Task Register_AssignsDefaultUserRoleOnly()
    {
        // Arrange
        var request = new RegisterRequest($"role_{Guid.NewGuid()}@test.com", "StrongPassword123!");

        // Act
        var response = await _client.PostAsJsonAsync("/api/v1/auth/register", request);

        // Assert
        var authResponse = await response.Content.ReadFromJsonAsync<AuthResponse>();
        Assert.NotNull(authResponse);
        Assert.Equal(new[] { Roles.User }, authResponse.Roles);
    }

    [Fact]
    public async Task Register_DuplicateEmail_Returns409Conflict()
    {
        // Arrange
        var email = $"duplicate_{Guid.NewGuid()}@test.com";
        var request = new RegisterRequest(email, "StrongPassword123!");
        await _client.PostAsJsonAsync("/api/v1/auth/register", request);

        // Act
        var duplicateResponse = await _client.PostAsJsonAsync("/api/v1/auth/register", request);

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, duplicateResponse.StatusCode);
    }

    [Fact]
    public async Task Register_WeakPassword_Returns400BadRequest()
    {
        // Arrange
        var request = new RegisterRequest($"weak_{Guid.NewGuid()}@test.com", "123");

        // Act
        var response = await _client.PostAsJsonAsync("/api/v1/auth/register", request);

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // KAN-352: słabe hasło daje 400 z listą wymagań po polsku (kod błędu zostaje po angielsku)
    [Theory]
    [InlineData("abcdefg1", "PasswordRequiresUpper", "wielką literę")]
    [InlineData("ABCDEFG1", "PasswordRequiresLower", "małą literę")]
    [InlineData("Abcdefgh", "PasswordRequiresDigit", "cyfrę")]
    public async Task Register_PasswordMissingRule_Returns400WithPolishRequirement(string password, string code, string polishFragment)
    {
        var request = new RegisterRequest($"rule_{Guid.NewGuid()}@test.com", password);

        var response = await _client.PostAsJsonAsync("/api/v1/auth/register", request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains(code, body);
        Assert.Contains(polishFragment, body);
    }

    [Fact]
    public async Task Register_PasswordShorterThan8_Returns400WithPolishLength()
    {
        var request = new RegisterRequest($"short_{Guid.NewGuid()}@test.com", "Abc1234");

        var response = await _client.PostAsJsonAsync("/api/v1/auth/register", request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("Hasło musi mieć od 8 do 100 znaków", body);
    }

    [Fact]
    public async Task Register_PasswordWithoutSpecialCharacter_Returns201()
    {
        // Znaki specjalne nie są wymagane, więc hasło z wielką literą, małą i cyfrą przechodzi
        var request = new RegisterRequest($"plain_{Guid.NewGuid()}@test.com", "Abcdefg1");

        var response = await _client.PostAsJsonAsync("/api/v1/auth/register", request);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task Login_ValidCredentials_Returns200OKWithToken()
    {
        // Arrange
        var email = $"login_{Guid.NewGuid()}@test.com";
        var password = "StrongPassword123!";
        var registerRequest = new RegisterRequest(email, password);
        await _client.PostAsJsonAsync("/api/v1/auth/register", registerRequest);

        var loginRequest = new LoginRequest(email, password);

        // Act
        var response = await _client.PostAsJsonAsync("/api/v1/auth/login", loginRequest);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var authResponse = await response.Content.ReadFromJsonAsync<AuthResponse>();
        Assert.NotNull(authResponse);
        Assert.NotEmpty(authResponse.AccessToken);
        Assert.Equal(email, authResponse.Email);
    }

    [Fact]
    public async Task Login_InvalidPassword_Returns401Unauthorized()
    {
        // Arrange
        var email = $"wrongpass_{Guid.NewGuid()}@test.com";
        var registerRequest = new RegisterRequest(email, "StrongPassword123!");
        await _client.PostAsJsonAsync("/api/v1/auth/register", registerRequest);

        var loginRequest = new LoginRequest(email, "WrongPassword123!");

        // Act
        var response = await _client.PostAsJsonAsync("/api/v1/auth/login", loginRequest);

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}
