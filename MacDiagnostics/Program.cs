using MacDiagnostics;

Console.WriteLine("===========================================");
Console.WriteLine("  Mac iOS SDK Diagnostics Tool");
Console.WriteLine("===========================================");
Console.WriteLine();

// --- Try loading secrets.txt ---
SshConnectionInfo? connectionInfo = null;
string? logFilePath = null;
const string secretsFile = "secrets.txt";

if (File.Exists(secretsFile))
{
	Console.ForegroundColor = ConsoleColor.Cyan;
	Console.WriteLine($"Found {secretsFile} — loading connection details...");
	Console.ResetColor();

	var config = ConfigLoader.Load(secretsFile);
	connectionInfo = ConfigLoader.TryBuildConnectionInfo(config);
	logFilePath = ConfigLoader.TryGetLogFile(config);

	if (connectionInfo is not null)
	{
		Console.ForegroundColor = ConsoleColor.Green;
		Console.WriteLine($"  Host     : {connectionInfo.Host}");
		Console.WriteLine($"  Username : {connectionInfo.Username}");
		Console.WriteLine($"  Auth     : {(connectionInfo.UseKeyAuth ? "SSH key" : "Password")}");
		Console.WriteLine($"  Sudo     : {(connectionInfo.SudoPassword is not null ? "Provided" : "Not set")}");
		Console.WriteLine($"  Log file : {(logFilePath is not null ? logFilePath : "None")}");
		Console.ResetColor();
	}
	else
	{
		Console.ForegroundColor = ConsoleColor.Yellow;
		Console.WriteLine("  secrets.txt is missing required keys (host, username, password or keyfile). Falling back to prompts.");
		Console.ResetColor();
	}

	Console.WriteLine();
}

// --- Prompt for any missing details ---
if (connectionInfo is null)
{
	string host = Prompt("Mac hostname or IP address");
	string username = Prompt("Username");

	Console.Write("Auth method - (1) Password  (2) SSH key [1]: ");
	string authChoice = Console.ReadLine()?.Trim() ?? "1";

	if (authChoice == "2")
	{
		string keyPath = Prompt("Path to private key file (e.g. ~/.ssh/id_rsa)");
		keyPath = keyPath.Replace("~", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

		Console.Write("Key passphrase (leave blank if none): ");
		string? passphrase = ReadPassword();
		connectionInfo = new SshConnectionInfo(host, username, keyPath, passphrase);
	}
	else
	{
		Console.Write("Password: ");
		string password = ReadPassword();
		connectionInfo = new SshConnectionInfo(host, username, password);
	}

	Console.WriteLine();
	Console.Write("Sudo password for fix commands (leave blank to skip sudo fixes): ");
	string sudoPassword = ReadPassword();
	if (!string.IsNullOrWhiteSpace(sudoPassword))
		connectionInfo.SudoPassword = sudoPassword;
}

// --- Logger (opened once for the whole session, new timestamped file each run) ---
if (logFilePath is not null)
{
	string dir = Path.GetDirectoryName(logFilePath) ?? ".";
	string baseName = Path.GetFileNameWithoutExtension(logFilePath);
	string ext = Path.GetExtension(logFilePath);
	string stamp = DateTime.Now.ToString("yyyy_MM_dd_hh_mm_ss");
	logFilePath = Path.Combine(dir, $"{baseName}_{stamp}{ext}");
}
using var logger = new Logger(logFilePath);

if (logger.HasLogFile)
{
	Console.ForegroundColor = ConsoleColor.DarkGray;
	Console.WriteLine($"  Logging to: {logger.LogFilePath}");
	Console.ResetColor();
}

// --- Main loop ---
while (true)
{
	Console.WriteLine();
	Console.WriteLine(new string('=', 50));
	Console.WriteLine("  Select a diagnostic to run:");
	Console.WriteLine(new string('=', 50));
	Console.WriteLine("  (1) General checks");
	Console.WriteLine("  (2) Deep AppleSdkSettings checks");
	Console.WriteLine("  (3) .NET workload checks (Mac)");
	Console.WriteLine("  (4) Cache diagnostics");
	Console.WriteLine("  (5) Workload cleanup (remove old versions)");
	Console.WriteLine("  (6) IDB diagnostics");
	Console.WriteLine("  (7) Windows workload checks");
	Console.WriteLine("  (8) Run all");
	Console.WriteLine("  (X) Exit");
	Console.WriteLine(new string('=', 50));
	Console.Write("Choice: ");

	string choice = Console.ReadLine()?.Trim().ToUpperInvariant() ?? string.Empty;
	Console.WriteLine();

	if (choice == "X") break;

	try
	{
		switch (choice)
		{
			case "1":
				await new DiagnosticsRunner(connectionInfo, logger).RunAsync();
				break;

			case "2":
				await new AppleSdkDiagnosticsRunner(connectionInfo, logger).RunAsync();
				break;

			case "3":
				await new DotNetWorkloadRunner(connectionInfo, logger).RunAsync();
				break;

			case "4":
				await new CacheDiagnosticsRunner(connectionInfo, logger).RunAsync();
				break;

			case "5":
				await new WorkloadCleanupRunner(connectionInfo, logger).RunAsync();
				break;

			case "6":
				await new IdbDiagnosticsRunner(connectionInfo, logger).RunAsync();
				break;

			case "7":
				await new WindowsWorkloadRunner(logger).RunAsync();
				break;

			case "8":
				await new DiagnosticsRunner(connectionInfo, logger).RunAsync();
				PrintSectionHeader("Deep AppleSdkSettings Diagnostics", logger);
				await new AppleSdkDiagnosticsRunner(connectionInfo, logger).RunAsync();
				PrintSectionHeader(".NET Workload Diagnostics (Mac)", logger);
				await new DotNetWorkloadRunner(connectionInfo, logger).RunAsync();
				PrintSectionHeader("Cache Diagnostics", logger);
				await new CacheDiagnosticsRunner(connectionInfo, logger).RunAsync();
				PrintSectionHeader("IDB Diagnostics", logger);
				await new IdbDiagnosticsRunner(connectionInfo, logger).RunAsync();
				PrintSectionHeader("Windows Workload Checks", logger);
				await new WindowsWorkloadRunner(logger).RunAsync();
				break;

			default:
				Console.ForegroundColor = ConsoleColor.Yellow;
				Console.WriteLine("  Invalid choice — please enter 1, 2, 3, 4, 5, 6, 7, 8, or X.");
				Console.ResetColor();
				break;
		}
	}
	catch (Exception ex)
	{
		Console.ForegroundColor = ConsoleColor.Red;
		Console.WriteLine($"Error: {ex.Message}");
		Console.ResetColor();
	}
}

Console.WriteLine();
Console.WriteLine("Goodbye.");

// --- Helpers ---
static void PrintSectionHeader(string title, Logger logger)
{
	logger.WriteLine();
	logger.WriteLine(new string('-', 50));
	logger.WriteLine($"  {title}");
	logger.WriteLine(new string('-', 50));
	logger.WriteLine();
}

static string Prompt(string label)
{
	Console.Write($"{label}: ");
	return Console.ReadLine()?.Trim() ?? string.Empty;
}

static string ReadPassword()
{
	var sb = new System.Text.StringBuilder();
	while (true)
	{
		var key = Console.ReadKey(intercept: true);
		if (key.Key == ConsoleKey.Enter) break;
		if (key.Key == ConsoleKey.Backspace)
		{
			if (sb.Length > 0) sb.Remove(sb.Length - 1, 1);
		}
		else
		{
			sb.Append(key.KeyChar);
		}
	}
	Console.WriteLine();
	return sb.ToString();
}