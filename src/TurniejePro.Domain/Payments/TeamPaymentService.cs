using TurniejePro.Domain.Enums;
using TurniejePro.Domain.Exceptions;
using TurniejePro.Domain.Repositories;

namespace TurniejePro.Domain.Payments;

/// <summary>
/// Opłata wpisowa drużyny przez PayPal (docs/payments.md). Kwotę zawsze bierze z turnieju zapisanego w bazie,
/// nigdy z przeglądarki. Uprawnienia (tylko kapitan drużyny) sprawdza kontroler przed wywołaniem serwisu.
/// </summary>
public class TeamPaymentService
{
    /// <summary>Najdłuższy opis jednostki zakupu, jaki przyjmuje PayPal.</summary>
    public const int MaxDescriptionLength = 127;

    private readonly IUnitOfWork _unitOfWork;
    private readonly IPayPalClient _payPal;

    public TeamPaymentService(IUnitOfWork unitOfWork, IPayPalClient payPal)
    {
        _unitOfWork = unitOfWork;
        _payPal = payPal;
    }

    /// <summary>
    /// Tworzy nową próbę płatności i zamówienie w PayPalu (KAN-299). Najpierw tworzy zamówienie, a dopiero potem
    /// zapisuje płatność, więc gdy PayPal odmówi, w bazie nie zostaje płatność bez zamówienia. Identyfikator płatności
    /// idzie do PayPala jako klucz idempotencji i <c>invoice_id</c>.
    /// </summary>
    /// <exception cref="BusinessRuleException">Turniej bezpłatny, rozpoczęty albo zgłoszenie odrzucone (400).</exception>
    /// <exception cref="ConflictException">Zgłoszenie już opłacone (409).</exception>
    /// <exception cref="PaymentProviderException">PayPal odmówił albo nie odpowiada (502).</exception>
    public async Task<PaymentOrder> CreateOrderAsync(Team team, Tournament tournament, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(team);
        ArgumentNullException.ThrowIfNull(tournament);
        if (team.TournamentId != tournament.Id)
        {
            throw new ArgumentException("Drużyna nie należy do podanego turnieju.", nameof(tournament));
        }

        if (!tournament.HasEntryFee)
        {
            throw new BusinessRuleException("Turniej jest bezpłatny, zgłoszenie nie wymaga opłaty.");
        }

        if (tournament.IsStarted)
        {
            throw new BusinessRuleException("Turniej już się rozpoczął, opłaty wpisowe nie są przyjmowane.");
        }

        if (team.Status == TeamRegistrationStatus.Rejected)
        {
            throw new BusinessRuleException("Zgłoszenie zostało odrzucone, nie można go opłacić.");
        }

        if (team.IsPaid)
        {
            throw new ConflictException("Zgłoszenie jest już opłacone.");
        }

        var amount = ToMinorUnits(tournament.EntryFee);
        var payment = team.CreatePayment(amount, tournament.EntryFeeCurrency);

        var order = await _payPal.CreateOrderAsync(
            new PayPalOrderRequest(payment.Id, team.Id, amount, payment.Currency, Describe(tournament, team)),
            cancellationToken);

        payment.SetPayPalOrderId(order.OrderId);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return new PaymentOrder(payment.Id, order.OrderId, amount, payment.Currency);
    }

    /// <summary>Kwota w złotych (najwyżej 2 miejsca po przecinku) na grosze.</summary>
    public static int ToMinorUnits(decimal amount) => decimal.ToInt32(decimal.Round(amount * 100m, 0, MidpointRounding.AwayFromZero));

    /// <summary>Opis widoczny dla płacącego w okienku PayPal, przycięty do limitu PayPala.</summary>
    public static string Describe(Tournament tournament, Team team)
    {
        ArgumentNullException.ThrowIfNull(tournament);
        ArgumentNullException.ThrowIfNull(team);

        var text = $"Wpisowe: {tournament.Name} – {team.Name}";
        return text.Length <= MaxDescriptionLength ? text : string.Concat(text.AsSpan(0, MaxDescriptionLength - 1), "…");
    }
}

/// <summary>Utworzone zamówienie PayPal dla płatności drużyny. Kwota w groszach.</summary>
public sealed record PaymentOrder(Guid PaymentId, string OrderId, int Amount, string Currency);
