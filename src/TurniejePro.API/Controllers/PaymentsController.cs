using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using TurniejePro.Api.Payments;
using TurniejePro.Contracts.Payments;

namespace TurniejePro.Api.Controllers;

/// <summary>
/// Ogólne informacje o płatnościach (KAN-288). Płatności drużyn są pod <c>/api/v1/teams/{id}/payment</c>
/// (docs/payments.md).
/// </summary>
[ApiController]
[Route("api/v1/payments")]
public class PaymentsController : ControllerBase
{
    private readonly PayPalOptions _options;

    public PaymentsController(IOptions<PayPalOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Value;
    }

    /// <summary>
    /// Tryb płatności i publiczny identyfikator aplikacji PayPal dla przycisku w przeglądarce. Sekret nigdy nie jest
    /// zwracany. W trybie Fake <c>clientId</c> jest pusty, a UI pokazuje przycisk symulujący płatność.
    /// </summary>
    [HttpGet("config")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(PaymentConfigResponse), StatusCodes.Status200OK)]
    public ActionResult<PaymentConfigResponse> GetConfig() =>
        Ok(new PaymentConfigResponse(
            _options.Mode.ToString(),
            _options.Mode == PayPalMode.Sandbox ? _options.ClientId : null,
            _options.Currency));
}
