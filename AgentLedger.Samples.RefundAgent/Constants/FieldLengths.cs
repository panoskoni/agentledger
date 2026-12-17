namespace AgentLedger.Samples.RefundAgent.Constants;

/// <summary>
/// The longest texts the endpoints accept.
/// </summary>
/// <remarks>
/// Every text ends up in the journal, the request store or a prompt of the model, so a caller must
/// not be able to fill them with as much as a request body can carry.
/// </remarks>
internal static class FieldLengths
{
    /// <summary>
    /// The text of a refund request; a customer explains a refund in a few sentences.
    /// </summary>
    public const int RefundText = 2000;

    /// <summary>
    /// A comment, a reason or a charge id that an approver sends.
    /// </summary>
    public const int ApproverNote = 500;
}
