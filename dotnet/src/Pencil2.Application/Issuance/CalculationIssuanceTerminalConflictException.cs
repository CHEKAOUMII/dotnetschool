using Pencil2.Domain.Common;
using Pencil2.Domain.Issuance;

namespace Pencil2.Application.Issuance;

public sealed class CalculationIssuanceTerminalConflictException
    : BusinessRuleException
{
    public const string ErrorCode = "CALCULATION_ISSUANCE_TERMINAL_CONFLICT";

    public CalculationIssuanceTerminalConflictException(
        CalculationIssuanceRecord storedOutcome,
        string requestedStatus)
        : base(
            $"Calculation issuance {storedOutcome.Id} already has terminal outcome "
            + $"'{storedOutcome.Status}' and cannot be changed to '{requestedStatus}'. "
            + "Reload the stored issuance outcome before retrying.",
            ErrorCode)
    {
        StoredOutcome = storedOutcome;
    }

    public CalculationIssuanceRecord StoredOutcome { get; }
}
