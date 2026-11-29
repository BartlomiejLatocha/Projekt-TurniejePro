using System.ComponentModel.DataAnnotations;

namespace TurniejePro.Contracts.Payments;

/// <summary>
/// Potwierdzenie płatności po zatwierdzeniu w okienku PayPal (<c>POST /api/v1/teams/{id}/payment/capture</c>,
/// wywoływane z <c>onApprove</c> JS SDK).
/// </summary>
/// <param name="OrderId">Identyfikator zamówienia z <c>POST …/payment/order</c>.</param>
public sealed record CapturePaymentRequest([Required, StringLength(100)] string OrderId);
