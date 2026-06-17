using Renci.SshNet;

namespace MacDiagnostics;

/// <summary>
/// Checks the .NET workload configuration on the Mac and optionally installs
/// the iOS workload if it is missing.
/// </summary>
public class DotNetWorkloadRunner
{
	private readonly SshConnectionInfo _info;

	// Common dotnet locations to try when PATH isn't set in non-interactive SSH
	private const string DotNetPathPrefix =
		 "export PATH=\"$PATH:/usr/local/share/dotnet:/usr/local/bin:$HOME/.dotnet\"; ";

	// Sudo-safe dotnet invocation — passes PATH through to sudo so dotnet is found
	private const string SudoDotNet =
		 "sudo env PATH=\"$PATH:/usr/local/share/dotnet:/usr/local/bin\" dotnet";

	private readonly Logger _logger;

	public DotNetWorkloadRunner(SshConnectionInfo info, Logger? logger = null)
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
		_logger.WriteLine("Running .NET workload diagnostics...\n", ConsoleColor.White);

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
		_logger.WriteLine("  .NET WORKLOAD SUMMARY");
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
				Name        = ".NET Version",
				Command     = DotNetPathPrefix + "dotnet --version 2>&1",
				Description = "Confirms dotnet is reachable and reports its version.",
		  },
		  new()
		  {
				Name        = ".NET SDK List",
				Command     = DotNetPathPrefix + "dotnet --list-sdks 2>&1",
				Description = "Lists all installed .NET SDKs.",
		  },
		  new()
		  {
				Name        = "Workload List",
				Command     = DotNetPathPrefix + "dotnet workload list 2>&1",
				Description = "Lists installed workloads — ios must be present for Xamarin/MAUI iOS builds.",
		  },
		  new()
		  {
				Name        = "iOS Workload Installed",
				Command     = DotNetPathPrefix + "dotnet workload list 2>&1 | grep -i '^ios'",
				Description = "Specifically checks for the ios workload entry.",
				FixCommand  = DotNetPathPrefix + SudoDotNet + " workload install ios 2>&1",
		  },
		  new()
		  {
				Name        = "Workload Manifests",
				Command     = "ls /usr/local/share/dotnet/sdk-manifests/ 2>/dev/null || " +
								  "ls $HOME/.dotnet/sdk-manifests/ 2>/dev/null || echo 'NOT_FOUND'",
				Description = "Lists workload manifest folders — missing manifests mean workloads can't resolve.",
		  },
		  new()
		  {
				Name        = "iOS Manifest Present",
				Command     = "find /usr/local/share/dotnet/sdk-manifests $HOME/.dotnet/sdk-manifests " +
								  " -iname '*ios*' 2>/dev/null | head -5",
				Description = "Checks for an iOS-specific workload manifest.",
				FixCommand  = DotNetPathPrefix + SudoDotNet + " workload install ios 2>&1",
		  },
		  new()
		  {
				Name        = "iOS Packs Installed",
				Command     = "ls /usr/local/share/dotnet/packs/ 2>/dev/null | grep -i ios || echo 'NOT_FOUND'",
				Description = "Checks that iOS workload packs were actually downloaded to the packs directory.",
				FixCommand  = DotNetPathPrefix + SudoDotNet + " workload install ios 2>&1",
		  },
		  new()
		  {
				Name        = "Xamarin.MacDev.dll Present",
				Command     = "find /usr/local/share/dotnet/packs $HOME/.dotnet/packs " +
								  " -name 'Xamarin.MacDev.dll' 2>/dev/null | head -5",
				Description = "Confirms the assembly containing AppleSdkSettings is on disk after workload install.",
				FixCommand  = DotNetPathPrefix + SudoDotNet + " workload install ios 2>&1",
				Timeout     = TimeSpan.FromSeconds(60),
		  },
		  new()
		  {
				Name        = "Workload Repair",
				Command     = DotNetPathPrefix + SudoDotNet + " workload repair --verbosity normal 2>&1",
				Description = "Runs dotnet workload repair to fix any inconsistent workload state.",
				Timeout     = TimeSpan.FromSeconds(120),
		  },
		  new()
		  {
				Name        = "NuGet Config",
				Command     = DotNetPathPrefix + "dotnet nuget list source 2>&1",
				Description = "Lists NuGet sources — nuget.org must be enabled for workload packs to download.",
		  },
	 ];

	// -------------------------------------------------------------------------
	// Evaluation logic
	// -------------------------------------------------------------------------

	private static void Evaluate(DiagnosticCheck check, string stdout, string stderr, int? exitCode)
	{
		switch (check.Name)
		{
			case ".NET Version":
				if (stdout.Contains("command not found") || string.IsNullOrWhiteSpace(stdout))
				{
					check.Status = CheckStatus.Fail;
					check.Recommendation =
						 ".NET not found in PATH over SSH. Install from https://dot.net or add to PATH: " +
						 "echo 'export PATH=$PATH:/usr/local/share/dotnet' >> ~/.zshrc";
				}
				else
					check.Status = CheckStatus.Pass;
				break;

			case "iOS Workload Installed":
				if (string.IsNullOrWhiteSpace(stdout) || stdout.Contains("command not found"))
				{
					check.Status = CheckStatus.Fail;
					check.Recommendation =
						 "iOS workload is not installed. The fix command will run: dotnet workload install ios";
				}
				else
					check.Status = CheckStatus.Pass;
				break;

			case "Workload Manifests":
				if (stdout.Contains("NOT_FOUND") || string.IsNullOrWhiteSpace(stdout))
				{
					check.Status = CheckStatus.Fail;
					check.Recommendation =
						 "No workload manifest directory found. Try: dotnet workload update";
				}
				else
					check.Status = CheckStatus.Pass;
				break;

			case "iOS Manifest Present":
				if (string.IsNullOrWhiteSpace(stdout))
				{
					check.Status = CheckStatus.Fail;
					check.Recommendation =
						 "No iOS manifest found. The fix command will run: dotnet workload install ios";
				}
				else
					check.Status = CheckStatus.Pass;
				break;

			case "iOS Packs Installed":
				if (stdout.Contains("NOT_FOUND") || string.IsNullOrWhiteSpace(stdout))
				{
					check.Status = CheckStatus.Fail;
					check.Recommendation =
						 "iOS packs are missing from the packs directory. " +
						 "The fix command will run: dotnet workload install ios";
				}
				else
					check.Status = CheckStatus.Pass;
				break;

			case "Xamarin.MacDev.dll Present":
				if (string.IsNullOrWhiteSpace(stdout))
				{
					check.Status = CheckStatus.Fail;
					check.Recommendation =
						 "Xamarin.MacDev.dll not found — AppleSdkSettings will throw on init. " +
						 "The fix command will run: dotnet workload install ios";
				}
				else
				{
					int count = stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
					check.Status = CheckStatus.Pass;
					if (count > 1)
					{
						check.Status = CheckStatus.Warn;
						check.Recommendation =
							 $"Found {count} copies — multiple versions can conflict. " +
							 "Run: dotnet workload repair";
					}
				}
				break;

			case "Workload Repair":
				check.Status = (exitCode is 0) ? CheckStatus.Pass : CheckStatus.Warn;
				if (check.Status == CheckStatus.Warn)
					check.Recommendation = "Repair reported issues — review output above.";
				break;

			case "NuGet Config":
				if (stdout.Contains("nuget.org") && !stdout.Contains("[Disabled]"))
					check.Status = CheckStatus.Pass;
				else
				{
					check.Status = CheckStatus.Warn;
					check.Recommendation =
						 "nuget.org source may be missing or disabled. Re-enable with: " +
						 "dotnet nuget enable source nuget.org";
				}
				break;

			default:
				check.Status = string.IsNullOrWhiteSpace(stdout) ? CheckStatus.Info : CheckStatus.Pass;
				break;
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

		_logger.WriteLine("  Running fix (this may take a while for workload installs)...", ConsoleColor.Yellow);

		var fixCheck = new DiagnosticCheck
		{
			Name = check.Name + " [fix]",
			Command = check.FixCommand!,
			Timeout = TimeSpan.FromMinutes(10), // workload installs can be slow
		};

		(string stdout, string stderr, int? exitCode) = Execute(client, fixCheck);
		string output = (stdout + stderr).Trim();

		foreach (var line in output.Split('\n'))
			_logger.WriteLine($"  > {line.TrimEnd()}");

		if (exitCode is 0)
		{
			_logger.WriteLine("  Fix applied successfully.");
		}
		else
		{
			_logger.WriteLine($"  Fix exited with code {exitCode?.ToString() ?? "unknown"} — review output above.", ConsoleColor.Red);
		}

		await Task.Delay(50);
	}

	/// <summary>
	/// Pipes the sudo password into any sudo invocation in the command so it
	/// doesn't hang waiting for an interactive prompt over SSH.
	/// </summary>
	private string WrapWithSudo(string command)
	{
		if (string.IsNullOrWhiteSpace(_info.SudoPassword)) return command;
		if (!command.Contains("sudo")) return command;
		// Replace 'sudo' with 'echo password | sudo -S' so the password is piped in
		return command.Replace("sudo ", $"echo '{_info.SudoPassword}' | sudo -S ");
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
	// Console helpers
	// -------------------------------------------------------------------------

	private void PrintHeader(DiagnosticCheck check)
	{
		_logger.WriteLine();
		_logger.WriteLine($"[ Workload: {check.Name} ]");
		_logger.WriteLine($"  {check.Description}", ConsoleColor.DarkGray);
		Console.ForegroundColor = ConsoleColor.Cyan;
		_logger.WriteLine($"  $ {check.Command.ReplaceLineEndings(" ").Trim()}", ConsoleColor.DarkGray);
	}

	private void PrintResult(DiagnosticCheck check)
	{
		string output = check.Output;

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
}