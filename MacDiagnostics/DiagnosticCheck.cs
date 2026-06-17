namespace MacDiagnostics;

public enum CheckStatus { Pass, Fail, Warn, Info }

/// <summary>Represents a single diagnostic check and its result.</summary>
public class DiagnosticCheck
{
	public string Name { get; init; } = string.Empty;
	public string Command { get; init; } = string.Empty;
	public string Description { get; init; } = string.Empty;

	// Populated after execution
	public CheckStatus Status { get; set; } = CheckStatus.Info;
	public string Output { get; set; } = string.Empty;
	public string? Recommendation { get; set; }
	/// <summary>Optional SSH command to remediate the failure. Prompted at runtime.</summary>
	public string? FixCommand { get; init; }
	public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(30);
}