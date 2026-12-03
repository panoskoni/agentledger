namespace AgentLedger.Hosting.Models;

/// <summary>
/// A workflow type registered with <c>AddAgentLedgerWorkflow&lt;TWorkflow&gt;()</c>.
/// </summary>
/// <param name="WorkflowType">The class that implements the workflow.</param>
internal sealed record WorkflowRegistration(Type WorkflowType);
