using TurniejePro.Contracts.Payments;
using TurniejePro.Domain.Payments;
using ContractPaymentStatus = TurniejePro.Contracts.Payments.TeamPaymentStatus;

namespace TurniejePro.Api.Mapping;

public static class PaymentMappingExtensions
{
    public static TeamPaymentResponse ToResponse(this TeamPaymentState state)
    {
        ArgumentNullException.ThrowIfNull(state);

        return new TeamPaymentResponse(
            (ContractPaymentStatus)state.Status,
            state.Amount / 100m,
            state.Currency,
            state.PaidAt,
            state.RefundedAt);
    }

    public static PaymentSummaryResponse ToResponse(this TournamentPaymentSummary summary)
    {
        ArgumentNullException.ThrowIfNull(summary);

        return new PaymentSummaryResponse(
            summary.EntryFee / 100m,
            summary.PaidTeams,
            summary.UnpaidTeams,
            summary.RefundedTeams,
            summary.CollectedAmount / 100m,
            summary.RefundedAmount / 100m,
            summary.Currency);
    }
}
