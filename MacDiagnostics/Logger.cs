namespace MacDiagnostics;

/// <summary>
/// Writes output to the console and optionally to a log file simultaneously.
/// All runners use this instead of Console directly so output is captured.
/// </summary>
public class Logger : IDisposable
{
	private readonly StreamWriter? _writer;
	public bool HasLogFile => _writer is not null;
	public string? LogFilePath { get; }

	public Logger(string? logFilePath = null)
	{
		if (!string.IsNullOrWhiteSpace(logFilePath))
		{
			LogFilePath = logFilePath;
			// Append so multiple runs in the same session accumulate
			_writer = new StreamWriter(logFilePath, append: false) { AutoFlush = true };
			_writer.WriteLine();
			_writer.WriteLine($"# Mac iOS SDK Diagnostics — {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
			_writer.WriteLine(new string('-', 50));
		}
	}

	public void WriteLine(string message = "", ConsoleColor color = ConsoleColor.Gray)
	{
		Console.ForegroundColor = color;
		Console.WriteLine(message);
		Console.ResetColor();
		_writer?.WriteLine(message);
	}

	public void Write(string message, ConsoleColor color = ConsoleColor.Gray)
	{
		Console.ForegroundColor = color;
		Console.Write(message);
		Console.ResetColor();
		// Prompts are console-only — not written to the log file
	}

	public void Dispose()
	{
		_writer?.Flush();
		_writer?.Dispose();
	}
}