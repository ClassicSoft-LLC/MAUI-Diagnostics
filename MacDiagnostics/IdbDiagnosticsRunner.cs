using Renci.SshNet;

namespace MacDiagnostics;

/// <summary>
/// Diagnoses IDB (iOS Device Bridge) agent installation issues.
/// IDB is required by the Xamarin/MAUI broker to communicate with iOS simulators and devices.
/// </summary>
public class IdbDiagnosticsRunner
{
	private readonly SshConnectionInfo _info;
	private readonly Logger _logger;

	private const string DotNetPathPrefix =
		 "export PATH=\"$PATH:/usr/local/share/dotnet:/usr/local/bin:$HOME/.dotnet:/opt/homebrew/bin:/usr/local/homebrew/bin\"; ";

	public IdbDiagnosticsRunner(SshConnectionInfo info, Logger? logger = null)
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
		_logger.WriteLine("Running IDB diagnostics...\n", ConsoleColor.White);

		var checks = BuildChecks();
		int passed = 0, failed = 0, warned = 0;

		foreach (var check in checks)
		{
			PrintHeader(check);

			(string stdout, string stderr, int? exitCode) = Execute(client, check);
			check.Output = (stdout + stderr).Trim();

			Evaluate(check, stdout.Trim(), stderr.Trim(), exitCode);
			PrintResult(check);

			if (check.Status == CheckStatus.Pass) passed++;
			else if (check.Status == CheckStatus.Fail) failed++;
			else if (check.Status == CheckStatus.Warn) warned++;

			if (check.FixCommand is not null
				 && check.Status is CheckStatus.Fail or CheckStatus.Warn)
			{
				await PromptAndFixAsync(client, check);
			}

			await Task.Delay(50);
		}

		client.Disconnect();

		_logger.WriteLine();
		_logger.WriteLine(new string('=', 50));
		_logger.WriteLine("  IDB DIAGNOSTICS SUMMARY");
		_logger.WriteLine(new string('=', 50));
		_logger.WriteLine($"  PASS : {passed}", ConsoleColor.Green);
		_logger.WriteLine($"  WARN : {warned}", ConsoleColor.Yellow);
		_logger.WriteLine($"  FAIL : {failed}", ConsoleColor.Red);
		_logger.WriteLine(new string('=', 50));
		_logger.WriteLine();
	}

	// -------------------------------------------------------------------------
	// Check definitions
	// -------------------------------------------------------------------------

	private List<DiagnosticCheck> BuildChecks() =>
	[


		 new()
		  {
				Name        = "IDB Agent Cache",
				Command     = "ls -la ~/Library/Caches/Xamarin/XMA/Agents/IDB/ 2>/dev/null || echo 'NOT_FOUND'",
				Description = "Lists cached IDB agent versions — corrupt or mismatched versions cause install failures.",
				FixCommand  = "rm -rf ~/Library/Caches/Xamarin/XMA/Agents/IDB",
		  },
		  new()
		  {
				Name        = "IDB Agent Cache Size",
				Command     = "du -sh ~/Library/Caches/Xamarin/XMA/Agents/IDB/ 2>/dev/null || echo 'NOT_FOUND'",
				Description = "Shows total size of the IDB agent cache.",
		  },
		  new()
		  {
				Name        = "Full XMA Agent Cache",
				Command     = "ls ~/Library/Caches/Xamarin/XMA/Agents/ 2>/dev/null || echo 'NOT_FOUND'",
				Description = "Lists all agent types in the XMA cache.",
				FixCommand  = "rm -rf ~/Library/Caches/Xamarin/XMA",
		  },
		  new()
		  {
				Name        = "Broker Log — IDB Errors",
				Command     = "grep -i 'IDB\\|idb' ~/Library/Logs/Xamarin/mtbserver.log 2>/dev/null | tail -30 || echo 'NOT_FOUND'",
				Description = "Filters the broker log for IDB-related entries — contains the real install error.",
		  },
		  new()
		  {
				Name        = "Broker Log — Install Errors",
				Command     = "grep -iE 'error|fail|exception|unable' ~/Library/Logs/Xamarin/mtbserver.log 2>/dev/null | tail -30 || echo 'NOT_FOUND'",
				Description = "Filters the broker log for any errors or exceptions.",
		  },
		  new()
		  {
				Name        = "Simulator Running",
				Command     = "xcrun simctl list devices booted 2>&1",
				Description = "Lists any currently booted simulators — IDB needs a booted simulator to connect.",
		  },
	 ];

	// -------------------------------------------------------------------------
	// Evaluation
	// -------------------------------------------------------------------------

	private static void Evaluate(DiagnosticCheck check, string stdout, string stderr, int? exitCode)
	{
		switch (check.Name)
		{
			case "idb Python Companion (pip)":
				if (stdout.Contains("NOT_FOUND") || stdout.Contains("not found") || stdout.Contains("No module"))
				{
					check.Status = CheckStatus.Warn;
					check.Recommendation = "fb-idb Python package not installed. Some VS versions require it: pip3 install fb-idb";
				}
				else
					check.Status = CheckStatus.Pass;
				break;

			case "IDB Agent Cache":
				if (stdout.Contains("NOT_FOUND"))
					check.Status = CheckStatus.Pass;
				else
				{
					check.Status = CheckStatus.Warn;
					check.Recommendation =
						 "Cached IDB agent found. If the broker is failing to install IDB, " +
						 "clear this cache and let VS re-download a fresh copy.";
				}
				break;

			case "Full XMA Agent Cache":
				if (stdout.Contains("NOT_FOUND"))
					check.Status = CheckStatus.Pass;
				else
				{
					check.Status = CheckStatus.Warn;
					check.Recommendation =
						 "XMA agent cache exists. Clear it to force VS to re-download all agents fresh.";
				}
				break;

			case "Broker Log — IDB Errors":
			case "Broker Log — Install Errors":
				if (stdout.Contains("NOT_FOUND") || string.IsNullOrWhiteSpace(stdout))
				{
					check.Status = CheckStatus.Info;
					check.Output = "No matching log entries found.";
				}
				else
					check.Status = CheckStatus.Info;
				break;

			default:
				if (stdout.Contains("NOT_FOUND") || string.IsNullOrWhiteSpace(stdout))
					check.Status = CheckStatus.Info;
				else
					check.Status = CheckStatus.Pass;
				break;
		}
	}

	// -------------------------------------------------------------------------
	// Fix prompt
	// -------------------------------------------------------------------------

	private async Task PromptAndFixAsync(SshClient client, DiagnosticCheck check)
	{
		_logger.WriteLine();
		_logger.WriteLine($"  Fix available: {MaskSudoPassword(check.FixCommand!)}", ConsoleColor.Cyan);
		_logger.Write("  Apply fix? [y/N]: ", ConsoleColor.Cyan);

		string answer = Console.ReadLine()?.Trim().ToLowerInvariant() ?? "n";
		if (answer != "y" && answer != "yes")
		{
			_logger.WriteLine("  Skipped.", ConsoleColor.DarkGray);
			return;
		}

		_logger.WriteLine("  Running fix...", ConsoleColor.Yellow);

		var fixCheck = new DiagnosticCheck
		{
			Name = check.Name + " [fix]",
			Command = check.FixCommand!,
			Timeout = TimeSpan.FromMinutes(5),
		};

		(string stdout, string stderr, int? exitCode) = Execute(client, fixCheck);
		string output = (stdout + stderr).Trim();

		foreach (var line in output.Split('\n'))
			_logger.WriteLine($"  > {line.TrimEnd()}", ConsoleColor.DarkGray);

		if (exitCode is 0 || string.IsNullOrWhiteSpace(output))
			_logger.WriteLine("  Fix applied successfully.", ConsoleColor.Green);
		else
			_logger.WriteLine($"  Fix exited with code {exitCode?.ToString() ?? "unknown"} — review output above.", ConsoleColor.Red);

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
		_logger.WriteLine($"[ IDB: {check.Name} ]", ConsoleColor.White);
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