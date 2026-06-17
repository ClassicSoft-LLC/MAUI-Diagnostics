using Renci.SshNet;

namespace MacDiagnostics;

/// <summary>
/// Connects to the Mac over SSH and runs all iOS SDK diagnostic checks,
/// printing results to the console.
/// </summary>
public class DiagnosticsRunner
{
	private readonly SshConnectionInfo _info;
	private readonly Logger _logger;

	public DiagnosticsRunner(SshConnectionInfo info, Logger? logger = null)
	{
		_info = info;
		_logger = logger ?? new Logger();
	}

	public async Task RunAsync()
	{
		using SshClient client = BuildClient();

		_logger.WriteLine($"Connecting to {_info.Username}@{_info.Host} ...", ConsoleColor.Cyan);

		try
		{
			client.Connect();
		}
		catch (Exception ex)
		{
			Fail($"Could not connect: {ex.Message}");
			return;
		}

		_logger.WriteLine("Connected.\n", ConsoleColor.Green);

		var checks = BuildChecks();
		int passed = 0, failed = 0, warned = 0;

		foreach (var check in checks)
		{
			PrintHeader(check);

			(string stdout, string stderr, int? exitCode) = Execute(client, check);
			string combined = (stdout + stderr).Trim();
			check.Output = combined;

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

			// Small async yield so the console doesn't feel frozen
			await Task.Delay(50);
		}

		client.Disconnect();

		// --- Summary ---
		_logger.WriteLine();
		_logger.WriteLine(new string('=', 50));
		_logger.WriteLine("  SUMMARY");
		_logger.WriteLine(new string('=', 50));
		PrintColored(ConsoleColor.Green, $"  PASS : {passed}");
		PrintColored(ConsoleColor.Yellow, $"  WARN : {warned}");
		PrintColored(ConsoleColor.Red, $"  FAIL : {failed}");
		_logger.WriteLine(new string('=', 50));

		if (failed > 0)
		{
			_logger.WriteLine();
			PrintColored(ConsoleColor.Red, "One or more checks failed. Review the FAIL items above.");
			PrintColored(ConsoleColor.Red, "The most common fixes are listed next to each failure.");
		}
		else if (warned > 0)
		{
			_logger.WriteLine();
			PrintColored(ConsoleColor.Yellow, "All critical checks passed, but some warnings were found.");
		}
		else
		{
			_logger.WriteLine();
			PrintColored(ConsoleColor.Green, "All checks passed. Your Mac build host looks healthy.");
		}
	}

	// -------------------------------------------------------------------------
	// Fix prompt
	// -------------------------------------------------------------------------

	private async Task PromptAndFixAsync(SshClient client, DiagnosticCheck check)
	{
		_logger.WriteLine();
		_logger.WriteLine($"  Fix available: {check.FixCommand}", ConsoleColor.Cyan);
		_logger.Write("  Apply fix? [y/N]: ");

		string answer = Console.ReadLine()?.Trim().ToLowerInvariant() ?? "n";
		if (answer != "y" && answer != "yes")
		{
			_logger.WriteLine("  Skipped.", ConsoleColor.DarkGray);
			return;
		}

		_logger.WriteLine("  Running fix...", ConsoleColor.Yellow);

		(string stdout, string stderr, int? exitCode) = Execute(client, new DiagnosticCheck
		{
			Name = check.Name + " [fix]",
			Command = check.FixCommand!,
			Timeout = TimeSpan.FromSeconds(60),
		});

		string output = (stdout + stderr).Trim();
		_logger.WriteLine();
		foreach (var line in output.Split('\n'))
			_logger.WriteLine($"  > {line.TrimEnd()}");

		if (exitCode is 0 || string.IsNullOrWhiteSpace(output))
		{
			_logger.WriteLine("  Fix applied successfully.");
		}
		else
		{
			_logger.WriteLine($"  Fix exited with code {exitCode?.ToString() ?? "unknown"} — review output above.", ConsoleColor.Red);
		}

		await Task.Delay(50);
	}

	// -------------------------------------------------------------------------
	// Check definitions
	// -------------------------------------------------------------------------

	private static List<DiagnosticCheck> BuildChecks() =>
	[
		 new()
		  {
				Name        = "macOS Version",
				Command     = "sw_vers",
				Description = "Retrieves the macOS version.",
		  },
		  new()
		  {
				Name        = "Xcode Path (xcode-select)",
				Command     = "xcode-select -p",
				Description = "Verifies Xcode developer tools path is set correctly.",
				FixCommand  = "sudo xcode-select --switch /Applications/Xcode.app/Contents/Developer",
		  },
		  new()
		  {
				Name        = "Xcode Version",
				Command     = "xcodebuild -version 2>&1",
				Description = "Checks the installed Xcode version.",
		  },
		  new()
		  {
				Name        = "Xcode License Accepted",
				Command     = "xcodebuild -license check 2>&1; echo EXIT:$?",
				Description = "Confirms the Xcode license has been accepted.",
				FixCommand  = "sudo xcodebuild -license accept",
		  },
		  new()
		  {
				Name        = "Xcode First Launch",
				Command     = "xcodebuild -runFirstLaunch 2>&1; echo EXIT:$?",
				Description = "Ensures Xcode first-launch setup has completed.",
				FixCommand  = "sudo xcodebuild -runFirstLaunch",
		  },
		  new()
		  {
				Name        = "iOS SDK Present",
				Command     = "xcodebuild -showsdks 2>&1 | grep -i iphoneos",
				Description = "Confirms at least one iPhoneOS SDK is installed.",
		  },
		  new()
		  {
				Name        = "iOS Simulators Installed",
				Command     = "xcodebuild -showsdks 2>&1 | grep -i iphonesimulator",
				Description = "Checks for iOS Simulator SDKs.",
		  },
		  new()
		  {
				Name        = ".NET SDK on Mac",
				Command     = """
                          PATH="$PATH:/usr/local/share/dotnet:/usr/local/bin:$HOME/.dotnet:$HOME/dotnet" && \
                          [ -f /etc/profile ] && source /etc/profile; \
                          [ -f ~/.zshrc ] && source ~/.zshrc 2>/dev/null; \
                          [ -f ~/.bash_profile ] && source ~/.bash_profile 2>/dev/null; \
                          dotnet --version 2>&1 || echo 'NOT_FOUND'
                          """,
				Description = "Verifies .NET SDK is installed and reachable.",
		  },
		  new()
		  {
				Name        = "Xamarin.iOS / .NET iOS Workload",
				Command     = """
                          PATH="$PATH:/usr/local/share/dotnet:/usr/local/bin:$HOME/.dotnet:$HOME/dotnet" && \
                          [ -f ~/.zshrc ] && source ~/.zshrc 2>/dev/null; \
                          [ -f ~/.bash_profile ] && source ~/.bash_profile 2>/dev/null; \
                          dotnet workload list 2>&1 | grep -E 'ios|macos|maccatalyst'
                          """,
				Description = "Checks that the iOS workload is installed.",
				FixCommand  = "dotnet workload install ios",
		  },
		  new()
		  {
				Name        = "Mono (legacy check)",
				Command     = "mono --version 2>&1 | head -1",
				Description = "Optional: checks Mono version for older Xamarin projects.",
		  },
		  new()
		  {
				Name        = "SSH Broker / mtbserver Log (last 20 lines)",
				Command     = "tail -20 ~/Library/Logs/Xamarin/mtbserver.log 2>/dev/null || echo 'Log not found'",
				Description = "Shows the end of the VS Pair-to-Mac broker log.",
		  },
		  new()
		  {
				Name        = "AppleSdkSettings Init (custom probe)",
				Command     = "ls /Applications/Xcode.app/Contents/Developer/Platforms/iPhoneOS.platform/Developer/SDKs/ 2>&1",
				Description = "Directly checks for iPhoneOS SDK folders that AppleSdkSettings reads.",
		  },
		  new()
		  {
				Name        = "Disk Space",
				Command     = "df -h / | tail -1",
				Description = "Ensures the boot volume has adequate free space.",
		  },
	 ];

	// -------------------------------------------------------------------------
	// Evaluation logic: mark each check Pass / Warn / Fail / Info
	// -------------------------------------------------------------------------

	private static void Evaluate(DiagnosticCheck check, string stdout, string stderr, int? exitCode)
	{
		switch (check.Name)
		{
			case "Xcode Path (xcode-select)":
				if (stdout.Contains("/Applications/Xcode.app"))
					check.Status = CheckStatus.Pass;
				else
				{
					check.Status = CheckStatus.Fail;
					check.Recommendation =
						 "Run: sudo xcode-select --switch /Applications/Xcode.app/Contents/Developer";
				}
				break;

			case "Xcode Version":
				if (stdout.StartsWith("Xcode"))
					check.Status = CheckStatus.Pass;
				else
				{
					check.Status = CheckStatus.Fail;
					check.Recommendation = "Install or reinstall Xcode from the Mac App Store.";
				}
				break;

			case "Xcode License Accepted":
				if (stdout.Contains("accepted") || stdout.Contains("EXIT:0"))
					check.Status = CheckStatus.Pass;
				else
				{
					check.Status = CheckStatus.Fail;
					check.Recommendation = "Run on Mac: sudo xcodebuild -license accept";
				}
				break;

			case "Xcode First Launch":
				check.Status = stdout.Contains("EXIT:0") ? CheckStatus.Pass : CheckStatus.Warn;
				if (check.Status == CheckStatus.Warn)
					check.Recommendation = "Run on Mac: sudo xcodebuild -runFirstLaunch";
				break;

			case "iOS SDK Present":
				if (!string.IsNullOrWhiteSpace(stdout))
					check.Status = CheckStatus.Pass;
				else
				{
					check.Status = CheckStatus.Fail;
					check.Recommendation =
						 "Open Xcode → Settings → Platforms and install the iOS platform.";
				}
				break;

			case "iOS Simulators Installed":
				check.Status = string.IsNullOrWhiteSpace(stdout) ? CheckStatus.Warn : CheckStatus.Pass;
				if (check.Status == CheckStatus.Warn)
					check.Recommendation =
						 "Open Xcode → Settings → Platforms and download an iOS Simulator runtime.";
				break;

			case ".NET SDK on Mac":
				if (!stdout.Contains("NOT_FOUND") && !stdout.Contains("command not found")
					 && !string.IsNullOrWhiteSpace(stdout))
					check.Status = CheckStatus.Pass;
				else
				{
					check.Status = CheckStatus.Fail;
					check.Recommendation =
						 "dotnet may not be on the SSH PATH. Add to ~/.zshrc: " +
						 "export PATH=\"$PATH:/usr/local/share/dotnet\"";
				}
				break;

			case "Xamarin.iOS / .NET iOS Workload":
				if (!string.IsNullOrWhiteSpace(stdout))
					check.Status = CheckStatus.Pass;
				else
				{
					check.Status = CheckStatus.Warn;
					check.Recommendation = "Run on Mac: dotnet workload install ios";
				}
				break;

			case "AppleSdkSettings Init (custom probe)":
				if (!string.IsNullOrWhiteSpace(stdout) && !stdout.Contains("No such file"))
					check.Status = CheckStatus.Pass;
				else
				{
					check.Status = CheckStatus.Fail;
					check.Recommendation =
						 "iPhoneOS SDK folders are missing. Re-install Xcode or run: " +
						 "sudo xcode-select --switch /Applications/Xcode.app/Contents/Developer";
				}
				break;

			case "Disk Space":
				{
					// Try to parse the Use% column
					var parts = stdout.Split(' ', StringSplitOptions.RemoveEmptyEntries);
					var usePct = parts.FirstOrDefault(p => p.EndsWith('%'));
					if (usePct != null && int.TryParse(usePct.TrimEnd('%'), out int pct))
					{
						check.Status = pct >= 90 ? CheckStatus.Warn : CheckStatus.Pass;
						if (check.Status == CheckStatus.Warn)
							check.Recommendation = $"Disk is {pct}% full. Free space before building.";
					}
					else
						check.Status = CheckStatus.Info;
					break;
				}

			default:
				// Generic: non-zero exit = warn; empty output = info
				if (exitCode is not null and not 0)
					check.Status = CheckStatus.Warn;
				else if (string.IsNullOrWhiteSpace(stdout))
					check.Status = CheckStatus.Info;
				else
					check.Status = CheckStatus.Pass;
				break;
		}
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

	/// <summary>
	/// If the command contains sudo and we have a sudo password, replace
	/// sudo with "echo password | sudo -S" so it doesn't need a TTY.
	/// </summary>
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
	// Console output helpers
	// -------------------------------------------------------------------------

	private void PrintHeader(DiagnosticCheck check)
	{
		_logger.WriteLine();
		_logger.WriteLine($"[ {check.Name} ]");
		_logger.WriteLine($"  {check.Description}", ConsoleColor.DarkGray);
		Console.ForegroundColor = ConsoleColor.Cyan;
		_logger.WriteLine($"  $ {check.Command.ReplaceLineEndings(" ").Trim()}", ConsoleColor.DarkGray);
	}

	private void PrintResult(DiagnosticCheck check)
	{
		// Truncate long output to keep console readable
		string output = check.Output;

		_logger.WriteLine();
		foreach (var line in output.Split('\n'))
			_logger.WriteLine($"  > {line.TrimEnd()}");

		(ConsoleColor color, string label) = check.Status switch
		{
			CheckStatus.Pass => (ConsoleColor.Green, "  PASS"),
			CheckStatus.Fail => (ConsoleColor.Red, "  FAIL"),
			CheckStatus.Warn => (ConsoleColor.Yellow, "  WARN"),
			_ => (ConsoleColor.Cyan, "  INFO"),
		};

		_logger.WriteLine(label);

		if (check.Recommendation is not null)
		{
			_logger.WriteLine($"  → {check.Recommendation}", ConsoleColor.Yellow);
		}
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

	private void Print(ConsoleColor color, string message)
	{
		_logger.WriteLine(message);
	}

	private void PrintColored(ConsoleColor color, string message) => Print(color, message);

	private void Fail(string message)
	{
		_logger.WriteLine($"ERROR: {message}", ConsoleColor.Red);
	}
}