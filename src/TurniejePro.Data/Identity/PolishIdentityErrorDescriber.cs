using Microsoft.AspNetCore.Identity;

namespace TurniejePro.Data.Identity;

/// <summary>
/// Polskie komunikaty błędów Identity (KAN-351, KAN-352), żeby użytkownik widział wymagania hasła i inne błędy konta po polsku.
/// Kody błędów zostają angielskie, bo front i testy na nich polegają.
/// </summary>
public sealed class PolishIdentityErrorDescriber : IdentityErrorDescriber
{
    public override IdentityError PasswordTooShort(int length) =>
        Error(nameof(PasswordTooShort), $"Hasło musi mieć co najmniej {length} znaków.");

    public override IdentityError PasswordRequiresUpper() =>
        Error(nameof(PasswordRequiresUpper), "Hasło musi zawierać co najmniej jedną wielką literę (A–Z).");

    public override IdentityError PasswordRequiresLower() =>
        Error(nameof(PasswordRequiresLower), "Hasło musi zawierać co najmniej jedną małą literę (a–z).");

    public override IdentityError PasswordRequiresDigit() =>
        Error(nameof(PasswordRequiresDigit), "Hasło musi zawierać co najmniej jedną cyfrę.");

    public override IdentityError PasswordRequiresNonAlphanumeric() =>
        Error(nameof(PasswordRequiresNonAlphanumeric), "Hasło musi zawierać co najmniej jeden znak specjalny.");

    public override IdentityError PasswordRequiresUniqueChars(int uniqueChars) =>
        Error(nameof(PasswordRequiresUniqueChars), $"Hasło musi zawierać co najmniej {uniqueChars} różnych znaków.");

    public override IdentityError DuplicateEmail(string email) =>
        Error(nameof(DuplicateEmail), "Ten adres e-mail jest już zajęty.");

    public override IdentityError DuplicateUserName(string userName) =>
        Error(nameof(DuplicateUserName), "Ta nazwa użytkownika jest już zajęta.");

    public override IdentityError DefaultError() =>
        Error(nameof(DefaultError), "Wystąpił nieznany błąd.");

    public override IdentityError ConcurrencyFailure() =>
        Error(nameof(ConcurrencyFailure), "Dane konta zostały w międzyczasie zmienione. Spróbuj ponownie.");

    public override IdentityError PasswordMismatch() =>
        Error(nameof(PasswordMismatch), "Nieprawidłowe hasło.");

    public override IdentityError InvalidToken() =>
        Error(nameof(InvalidToken), "Nieprawidłowy token.");

    public override IdentityError RecoveryCodeRedemptionFailed() =>
        Error(nameof(RecoveryCodeRedemptionFailed), "Nie udało się użyć kodu odzyskiwania.");

    public override IdentityError LoginAlreadyAssociated() =>
        Error(nameof(LoginAlreadyAssociated), "To konto zewnętrzne jest już powiązane z innym użytkownikiem.");

    public override IdentityError InvalidUserName(string? userName) =>
        Error(nameof(InvalidUserName), "Nazwa użytkownika może zawierać tylko litery bez polskich znaków, cyfry i znaki - . _ @ +.");

    public override IdentityError InvalidEmail(string? email) =>
        Error(nameof(InvalidEmail), "Nieprawidłowy adres e-mail.");

    public override IdentityError InvalidRoleName(string? role) =>
        Error(nameof(InvalidRoleName), "Nieprawidłowa nazwa roli.");

    public override IdentityError DuplicateRoleName(string role) =>
        Error(nameof(DuplicateRoleName), "Taka rola już istnieje.");

    public override IdentityError UserAlreadyHasPassword() =>
        Error(nameof(UserAlreadyHasPassword), "Użytkownik ma już ustawione hasło.");

    public override IdentityError UserLockoutNotEnabled() =>
        Error(nameof(UserLockoutNotEnabled), "Blokada nie jest włączona dla tego użytkownika.");

    public override IdentityError UserAlreadyInRole(string role) =>
        Error(nameof(UserAlreadyInRole), "Użytkownik ma już tę rolę.");

    public override IdentityError UserNotInRole(string role) =>
        Error(nameof(UserNotInRole), "Użytkownik nie ma tej roli.");

    private static IdentityError Error(string code, string description) => new() { Code = code, Description = description };
}
