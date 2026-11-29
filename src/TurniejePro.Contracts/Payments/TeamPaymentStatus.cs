using System.Text.Json.Serialization;

namespace TurniejePro.Contracts.Payments;

/// <summary>
/// Stan opłaty wpisowej drużyny: <c>NotRequired</c> (turniej bezpłatny), <c>Unpaid</c> (UI pokazuje przycisk
/// „Zapłać przez PayPal”), <c>Paid</c> („Opłacone”), <c>Refunded</c> („Zwrócono”).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum TeamPaymentStatus
{
    NotRequired = 1,
    Unpaid = 2,
    Paid = 3,
    Refunded = 4
}
