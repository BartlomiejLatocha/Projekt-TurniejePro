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
        EnsureCanPay(team, tournament);

        var amount = ToMinorUnits(tournament.EntryFee);
        var payment = team.CreatePayment(amount, tournament.EntryFeeCurrency);

        var order = await _payPal.CreateOrderAsync(
            new PayPalOrderRequest(payment.Id, team.Id, amount, payment.Currency, Describe(tournament, team)),
            cancellationToken);

        payment.SetPayPalOrderId(order.OrderId);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return new PaymentOrder(payment.Id, order.OrderId, amount, payment.Currency);
    }

    /// <summary>
    /// Potwierdza płatność po zatwierdzeniu jej przez płacącego w okienku PayPal (KAN-306): pobiera pieniądze
    /// (<c>capture</c>) i sprawdza w odpowiedzi PayPala status <c>COMPLETED</c>, kwotę, walutę i drużynę.
    /// Ponowne wywołanie dla potwierdzonej płatności zwraca jej stan bez kontaktu z PayPalem.
    /// </summary>
    /// <exception cref="ConflictException">Zamówienie nie należy do drużyny albo drużyna opłaciła już inne zamówienie (409).</exception>
    /// <exception cref="BusinessRuleException">Reguły jak przy zamówieniu, nieudana próba albo PayPal nie potwierdził płatności (400).</exception>
    /// <exception cref="PaymentProviderException">PayPal odmówił albo nie odpowiada (502).</exception>
    public async Task<TeamPaymentState> CaptureAsync(Team team, Tournament tournament, string orderId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(team);
        ArgumentNullException.ThrowIfNull(tournament);
        ArgumentException.ThrowIfNullOrWhiteSpace(orderId);

        var payment = team.Payments.FirstOrDefault(p => string.Equals(p.PayPalOrderId, orderId.Trim(), StringComparison.Ordinal))
            ?? throw new ConflictException("To zamówienie PayPal nie należy do tej drużyny.");

        switch (payment.Status)
        {
            case PaymentStatus.Completed:
            case PaymentStatus.Refunded:
                return TeamPaymentState.For(team, tournament);
            case PaymentStatus.Failed:
                throw new BusinessRuleException("Ta próba płatności się nie powiodła. Kliknij „Zapłać przez PayPal” jeszcze raz.");
        }

        // Drużyna opłaciła już inne zamówienie (np. w drugiej karcie): tego nie pobieramy, więc płacący nic nie traci
        EnsureCanPay(team, tournament);

        var capture = await _payPal.CaptureOrderAsync(payment.PayPalOrderId!, payment.Id, cancellationToken);

        if (!capture.IsCompleted
            || capture.CaptureId is null
            || capture.Amount != payment.Amount
            || !string.Equals(capture.Currency, payment.Currency, StringComparison.OrdinalIgnoreCase)
            || capture.TeamId != team.Id)
        {
            payment.MarkAsFailed();
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            throw new BusinessRuleException(
                $"PayPal nie potwierdził płatności (status: {capture.Status}). Spróbuj zapłacić ponownie albo skontaktuj się z organizatorem.");
        }

        payment.MarkAsCompleted(capture.CaptureId);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return TeamPaymentState.For(team, tournament);
    }

    /// <summary>
    /// Zwraca w PayPalu wszystkie potwierdzone płatności drużyny i oznacza je jako zwrócone (KAN-308). Wywołujący
    /// zapisuje zmiany razem z odrzuceniem zgłoszenia. Zwykle płatność jest jedna; kilka zdarza się tylko przy dwóch
    /// równoczesnych pobraniach, a wtedy zwracamy wszystkie. Każdy zwrot ma klucz idempotencji równy <c>Id</c>
    /// płatności, więc ponowienie po błędzie nie zwróci pieniędzy drugi raz.
    /// </summary>
    /// <returns>Liczba zwróconych płatności (0, gdy drużyna nic nie zapłaciła).</returns>
    /// <exception cref="PaymentProviderException">PayPal odmówił albo nie odpowiada (502); nic nie zostaje zmienione.</exception>
    public async Task<int> RefundAsync(Team team, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(team);

        var paid = team.Payments.Where(p => p.Status == PaymentStatus.Completed).ToList();
        var refunds = new List<(Payment Payment, PayPalRefund Refund)>();
        foreach (var payment in paid)
        {
            var refund = await _payPal.RefundCaptureAsync(payment.PayPalCaptureId!, payment.Amount, payment.Currency, payment.Id, cancellationToken);
            if (refund.Status is "FAILED" or "CANCELLED")
            {
                throw new PaymentProviderException($"PayPal nie wykonał zwrotu (status: {refund.Status}). Spróbuj odrzucić zgłoszenie ponownie później.");
            }

            refunds.Add((payment, refund));
        }

        // Stan zmieniamy dopiero, gdy PayPal przyjął wszystkie zwroty (COMPLETED albo PENDING: zwrot w drodze)
        foreach (var (payment, refund) in refunds)
        {
            payment.MarkAsRefunded(refund.RefundId);
        }

        return refunds.Count;
    }

    private static void EnsureCanPay(Team team, Tournament tournament)
    {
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
