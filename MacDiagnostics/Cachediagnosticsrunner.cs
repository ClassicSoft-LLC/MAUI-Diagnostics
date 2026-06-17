using Renci.SshNet;

namespace MacDiagnostics;

/// <summary>
/// Checks known Mac caches that can cause stale state in iOS/Xamarin builds
/// and optionally clears them individually.
/// </summary>
public class CacheDiagnosticsRunner
{
	private readonly SshConnectionInfo _info;
	private readonly Logger _logger;

	public CacheDiagnosticsRunner(SshConnectionInfo info, Logger? logger = null)
	{
		_info = info;
		_logger = logger ?? new Logger();
	}

	public async Task RunAsync()
	{
		using SshClient client = BuildClient();

		_logger.WriteLine($"Connecting to {_info.Username}@{_info.Host} ...", ConsoleColor.Cyan);

		try { client.Connect(); }
		catch (Exception ex)
		{
			_logger.WriteLine($"ERROR: Could not connect: {ex.Message}", ConsoleColor.Red);
			return;
		}

		_logger.WriteLine("Connected.\n", ConsoleColor.Green);
		_logger.WriteLine("Checking Mac build caches...\n", ConsoleColor.White);

		var checks = BuildChecks();
		int found = 0, empty = 0;

		foreach (var check in checks)
		{
			PrintHeader(check);

			(string stdout, string stderr, int? exitCode) = Execute(client, check);
			check.Output = (stdout + stderr).Trim();

			Evaluate(check, stdout.Trim(), stderr.Trim(), exitCode);
			PrintResult(check);

			if (check.Status == CheckStatus.Warn) found++;
			else empty++;

			if (check.FixCommand is not null && check.Status == CheckStatus.Warn)
				await PromptAndFixAsync(client, check);

			await Task.Delay(50);
		}

		client.Disconnect();

		_logger.WriteLine();
		_logger.WriteLine(new string('=', 50));
		_logger.WriteLine("  CACHE SUMMARY");
		_logger.WriteLine(new string('=', 50));
		_logger.WriteLine($"  Found : {found}", ConsoleColor.Yellow);
		_logger.WriteLine($"  Empty : {empty}", ConsoleColor.Green);
		_logger.WriteLine(new string('=', 50));
		_logger.WriteLine();
	}

	// -------------------------------------------------------------------------
	// Check definitions
	// -------------------------------------------------------------------------

	private static List<DiagnosticCheck> BuildChecks() =>
	[
		 new()
		  {
				Name        = "XMA Agent Cache",
				Command     = "du -sh ~/Library/Caches/Xamarin/XMA 2>/dev/null || echo 'NOT_FOUND'",
				Description = "Legacy Xamarin Mac Agent cache — can load the wrong Xamarin.MacDev.dll.",
				FixCommand  = "rm -rf ~/Library/Caches/Xamarin/XMA",
		  },
		  new()
		  {
				Name        = "Xamarin Build Server Cache (mtbs)",
				Command     = "du -sh ~/Library/Caches/Xamarin/mtbs 2>/dev/null || echo 'NOT_FOUND'",
				Description = "Xamarin build server cache — stale entries can cause build inconsistencies.",
				FixCommand  = "rm -rf ~/Library/Caches/Xamarin/mtbs",
		  },
		  new()
		  {
				Name        = "Xamarin.iOS Cache",
				Command     = "du -sh ~/Library/Caches/com.xamarin.ios 2>/dev/null || echo 'NOT_FOUND'",
				Description = "Xamarin.iOS specific cache.",
				FixCommand  = "rm -rf ~/Library/Caches/com.xamarin.ios",
		  },
		  new()
		  {
				Name        = "Full Xamarin Cache Directory",
				Command     = "du -sh ~/Library/Caches/Xamarin 2>/dev/null || echo 'NOT_FOUND'",
				Description = "Top-level Xamarin cache — shows total size of all Xamarin caches combined.",
				FixCommand  = "rm -rf ~/Library/Caches/Xamarin",
		  },
		  new()
		  {
				Name        = "NuGet Package Cache",
				Command     = "du -sh ~/.nuget/packages 2>/dev/null || echo 'NOT_FOUND'",
				Description = "Global NuGet package cache — corrupt packages here cause restore failures.",
				FixCommand  = "dotnet nuget locals global-packages --clear",
		  },
		  new()
		  {
				Name        = "NuGet HTTP Cache",
				Command     = "du -sh ~/.nuget/packages/../http-cache 2>/dev/null || du -sh ~/.local/share/NuGet/Cache 2>/dev/null || echo 'NOT_FOUND'",
				Description = "NuGet HTTP cache — stale responses can block package downloads.",
				FixCommand  = "dotnet nuget locals http-cache --clear",
		  },
		  new()
		  {
				Name        = "dotnet Tool Resolver Cache",
				Command     = "du -sh ~/.dotnet/toolResolverCache 2>/dev/null || echo 'NOT_FOUND'",
				Description = "dotnet tool resolver cache — can cause wrong tool versions to be resolved.",
				FixCommand  = "rm -rf ~/.dotnet/toolResolverCache",
		  },
		  new()
		  {
				Name        = "dotnet Shims",
				Command     = "du -sh ~/.dotnet/shims 2>/dev/null || echo 'NOT_FOUND'",
				Description = "dotnet shims directory — stale shims can point to removed tools.",
				FixCommand  = "rm -rf ~/.dotnet/shims",
		  },
		  new()
		  {
				Name        = "MSBuild Cache",
				Command     = "du -sh ~/Library/Caches/Microsoft/MSBuild 2>/dev/null || echo 'NOT_FOUND'",
				Description = "MSBuild cache — stale project evaluation cache can cause unexpected build errors.",
				FixCommand  = "rm -rf ~/Library/Caches/Microsoft/MSBuild",
		  },
		  new()
		  {
				Name        = "Visual Studio Cache",
				Command     = "du -sh ~/Library/Caches/VisualStudio 2>/dev/null || echo 'NOT_FOUND'",
				Description = "Visual Studio for Mac cache — may be present on machines with VS Mac installed.",
				FixCommand  = "rm -rf ~/Library/Caches/VisualStudio",
		  },
		  new()
		  {
				Name        = "Visual Studio Application Support",
				Command     = "du -sh \"~/Library/Application Support/VisualStudio\" 2>/dev/null || echo 'NOT_FOUND'",
				Description = "Visual Studio for Mac application support data — extensions and IDE state.",
				FixCommand  = "rm -rf \"~/Library/Application Support/VisualStudio\"",
		  },
		  new()
		  {
				Name        = "Temp Build Artifacts",
				Command     = "du -sh /var/folders/*/*/T/Xamarin* 2>/dev/null || echo 'NOT_FOUND'",
				Description = "Temporary Xamarin build artifacts in the system temp directory.",
				FixCommand  = "rm -rf /var/folders/*/*/T/Xamarin*",
		  },
	 ];

	// -------------------------------------------------------------------------
	// Evaluation logic
	// -------------------------------------------------------------------------

	private static void Evaluate(DiagnosticCheck check, string stdout, string stderr, int? exitCode)
	{
		if (stdout.Contains("NOT_FOUND") || string.IsNullOrWhiteSpace(stdout))
		{
			check.Status = CheckStatus.Pass;
			check.Output = "Not present.";
			return;
		}

		// du -sh output starts with the size e.g. "1.2G  /path"
		// Any non-zero size is worth flagging so the user can decide to clear it
		check.Status = CheckStatus.Warn;
		// Parse size for a human-friendly recommendation
		var size = stdout.Split('\t', ' ')[0].Trim();
		check.Recommendation = $"Cache is {size}. Clear it using the fix command if you suspect stale data.";
	}

	// -------------------------------------------------------------------------
	// Fix prompt
	// -------------------------------------------------------------------------

	private async Task PromptAndFixAsync(SshClient client, DiagnosticCheck check)
	{
		_logger.WriteLine();
		_logger.WriteLine($"  Fix available: {check.FixCommand}", ConsoleColor.Cyan);
		_logger.Write("  Clear this cache? [y/N]: ", ConsoleColor.Cyan);

		string answer = Console.ReadLine()?.Trim().ToLowerInvariant() ?? "n";
		if (answer != "y" && answer != "yes")
		{
			_logger.WriteLine("  Skipped.", ConsoleColor.DarkGray);
			return;
		}

		_logger.WriteLine("  Clearing...", ConsoleColor.Yellow);

		(string stdout, string stderr, int? exitCode) = Execute(client, new DiagnosticCheck
		{
			Name = check.Name + " [clear]",
			Command = check.FixCommand!,
			Timeout = TimeSpan.FromSeconds(60),
		});

		string output = (stdout + stderr).Trim();
		if (!string.IsNullOrWhiteSpace(output))
		{
			foreach (var line in output.Split('\n'))
				_logger.WriteLine($"  > {line.TrimEnd()}", ConsoleColor.DarkGray);
		}

		if (exitCode is 0 || string.IsNullOrWhiteSpace(output))
			_logger.WriteLine("  Cleared successfully.", ConsoleColor.Green);
		else
			_logger.WriteLine($"  Exited with code {exitCode?.ToString() ?? "unknown"} — review output above.", ConsoleColor.Red);

		await Task.Delay(50);
	}

	// -------------------------------------------------------------------------
	// SSH execution
	// -------------------------------------------------------------------------

	private (string stdout, string stderr, int? exitCode) Execute(SshClient client, DiagnosticCheck check)
	{
		string command = check.Command.ReplaceLineEndings("\n").Replace("\r", "");
		command = InjectSudoPassword(command);
		using var cmd = client.CreateCommand(command);
		cmd.CommandTimeout = check.Timeout;
		cmd.Execute();
		return (cmd.Result, cmd.Error, cmd.ExitStatus);
	}

	private string InjectSudoPassword(string command)
	{
		if (string.IsNullOrWhiteSpace(_info.SudoPassword)) return command;
		if (!command.Contains("sudo")) return command;
		return command.Replace("sudo ", $"echo '{_info.SudoPassword}' | sudo -S ");
	}

	private string MaskSudoPassword(string command)
	{
		if (string.IsNullOrWhiteSpace(_info.SudoPassword)) return command;
		return command.Replace(_info.SudoPassword, "****");
	}

	// -------------------------------------------------------------------------
	// Console/log helpers
	// -------------------------------------------------------------------------

	private void PrintHeader(DiagnosticCheck check)
	{
		_logger.WriteLine();
		_logger.WriteLine($"[ Cache: {check.Name} ]", ConsoleColor.White);
		_logger.WriteLine($"  {check.Description}", ConsoleColor.DarkGray);
		_logger.WriteLine($"  $ {MaskSudoPassword(check.Command.ReplaceLineEndings(" ").Trim())}", ConsoleColor.Cyan);
	}

	private void PrintResult(DiagnosticCheck check)
	{
		foreach (var line in check.Output.Split('\n'))
			_logger.WriteLine($"  > {line.TrimEnd()}", ConsoleColor.DarkGray);

		(ConsoleColor color, string label) = check.Status switch
		{
			CheckStatus.Pass => (ConsoleColor.Green, "  PASS"),
			CheckStatus.Fail => (ConsoleColor.Red, "  FAIL"),
			CheckStatus.Warn => (ConsoleColor.Yellow, "  WARN"),
			_ => (ConsoleColor.Cyan, "  INFO"),
		};

		_logger.WriteLine(label, color);

		if (check.Recommendation is not null)
			_logger.WriteLine($"  → {check.Recommendation}", ConsoleColor.Yellow);
	}

	private SshClient BuildClient()
	{
		if (_info.UseKeyAuth)
		{
			var keyFile = string.IsNullOrWhiteSpace(_info.KeyPassphrase)
				 ? new PrivateKeyFile(_info.KeyFilePath!)
				 : new PrivateKeyFile(_info.KeyFilePath!, _info.KeyPassphrase);
			return new SshClient(_info.Host, _info.Username, keyFile);
		}
		return new SshClient(_info.Host, _info.Username, _info.Password!);
	}
}