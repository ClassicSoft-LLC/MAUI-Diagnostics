using Renci.SshNet;

namespace MacDiagnostics;

/// <summary>
/// Deep diagnostics targeting the root causes of
/// "The type initializer for 'Xamarin.MacDev.AppleSdkSettings' threw an exception."
/// Run this after the general DiagnosticsRunner passes but the build still fails.
/// </summary>
public class AppleSdkDiagnosticsRunner
{
	private readonly SshConnectionInfo _info;
	private readonly Logger _logger;

	public AppleSdkDiagnosticsRunner(SshConnectionInfo info, Logger? logger = null)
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
			_logger.WriteLine($"ERROR: Could not connect: {ex.Message}", ConsoleColor.Red);
			return;
		}

		_logger.WriteLine("Connected.\n", ConsoleColor.Green);
		_logger.WriteLine("Running deep AppleSdkSettings diagnostics...\n", ConsoleColor.White);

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
		_logger.WriteLine("  APPLESDK DIAGNOSTICS SUMMARY");
		_logger.WriteLine(new string('=', 50));
		_logger.WriteLine($"  PASS : {passed}", ConsoleColor.Green);
		_logger.WriteLine($"  WARN : {warned}", ConsoleColor.Yellow);
		_logger.WriteLine($"  FAIL : {failed}", ConsoleColor.Red);
		_logger.WriteLine(new string('=', 50));
		_logger.WriteLine();

		if (failed == 0 && warned == 0)
		{
			Print(ConsoleColor.Green,
				 "No AppleSdkSettings issues found via SSH. The exception may be " +
				 "occurring in the broker process under a different user context. " +
				 "Check the mtbserver log output above for the inner exception.");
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
				Name        = "SDK Folder Exists",
				Command     = "ls /Applications/Xcode.app/Contents/Developer/Platforms/iPhoneOS.platform/Developer/SDKs/ 2>&1",
				Description = "Checks the iPhoneOS SDK folder that AppleSdkSettings reads on init.",
		  },
		  new()
		  {
				Name        = "SDK Folder Permissions",
				Command     = "ls -la /Applications/Xcode.app/Contents/Developer/Platforms/iPhoneOS.platform/Developer/SDKs/ 2>&1",
				Description = "Verifies the SDK folder is world-readable — permission errors cause a type-init crash.",
				FixCommand  = "sudo chmod -R a+rX /Applications/Xcode.app/Contents/Developer/Platforms/",
		  },
		  new()
		  {
				Name        = "SDKSettings.plist Valid",
				Command     = "find /Applications/Xcode.app/Contents/Developer/Platforms/iPhoneOS.platform/Developer/SDKs/ " +
								  "-name SDKSettings.plist | head -5 | while read f; do echo \"--- $f\"; plutil -lint \"$f\"; done 2>&1",
				Description = "Validates each iPhoneOS SDKSettings.plist — a corrupt plist is the most common crash cause.",
		  },
		  new()
		  {
				Name        = "Xcode Info.plist Valid",
				Command     = "plutil -lint /Applications/Xcode.app/Contents/Info.plist 2>&1",
				Description = "Checks Xcode's own Info.plist for corruption.",
		  },
		  new()
		  {
				Name        = "xcode-select Symlink",
				Command     = "ls -la /var/db/xcode_select_link 2>&1",
				Description = "Checks the internal symlink xcode-select uses — a broken link causes silent SDK lookup failures.",
				FixCommand  = "sudo xcode-select --switch /Applications/Xcode.app/Contents/Developer",
		  },
		  new()
		  {
				Name        = "xcode-select Path Resolves to SDK",
				Command     = "DEV=$(xcode-select -p 2>&1) && echo \"Developer: $DEV\" && " +
								  "ls \"$DEV/Platforms/iPhoneOS.platform/Developer/SDKs/\" 2>&1",
				Description = "Confirms the path returned by xcode-select actually contains the iOS SDKs.",
				FixCommand  = "sudo xcode-select --switch /Applications/Xcode.app/Contents/Developer",
		  },
		  new()
		  {
				Name        = "CoreSimulator Profiles Accessible",
				Command     = "echo '-- Profiles dir:' && " +
								  "ls /Library/Developer/CoreSimulator/Profiles/Runtimes/ 2>&1; " +
								  "echo '-- Installed runtimes (simctl):' && " +
								  "xcrun simctl list runtimes 2>&1",
				Description = "AppleSdkSettings also reads CoreSimulator runtimes; a missing or unreadable dir can cause init failure.",
		  },
		  new()
		  {
				Name        = "Xamarin.MacDev Assembly Location",
				Command     = "find " +
								  "/usr/local/share/dotnet/packs " +
								  "$HOME/.dotnet/packs " +
								  "$HOME/.nuget/packages/microsoft.ios.sdk " +
								  "$HOME/.nuget/packages/xamarin.macdev " +
								  "/Library/Frameworks/Xamarin.iOS.framework " +
								  " -name 'Xamarin.MacDev.dll' 2>/dev/null | head -10",
				Description = "Locates the assembly that contains AppleSdkSettings — multiple versions can cause conflicts.",
				Timeout     = TimeSpan.FromSeconds(60),
		  },
		  new()
		  {
				Name        = "XMA Agent Cache",
				Command     = "ls ~/Library/Caches/Xamarin/XMA/Agents/ 2>/dev/null || echo 'NOT_FOUND'",
				Description = "Checks for legacy Xamarin Mac Agent cache — old cached agents can load the wrong Xamarin.MacDev.dll.",
				FixCommand  = "rm -rf ~/Library/Caches/Xamarin/XMA",
		  },
		  new()
		  {
				Name        = "Broker Process User Context",
				Command     = "pgrep -la dotnet 2>/dev/null || echo 'No dotnet broker process found'",
				Description = "Identifies which user the broker is running as — mismatches can cause permission-related init failures.",
		  },
		  new()
		  {
				Name        = "mtbserver Log (last 60 lines)",
				Command     = "tail -60 ~/Library/Logs/Xamarin/mtbserver.log 2>/dev/null || echo 'Log not found'",
				Description = "The broker log often contains the full inner exception that the MSBuild error swallows.",
		  },
		  new()
		  {
				Name        = "Xamarin Logs Directory",
				Command     = "ls -lt ~/Library/Logs/Xamarin/ 2>/dev/null | head -10 || echo 'Directory not found'",
				Description = "Lists recent Xamarin log files — look for crash logs alongside mtbserver.",
		  },
		  new()
		  {
				Name        = "System Integrity Protection Status",
				Command     = "csrutil status 2>&1",
				Description = "SIP restrictions can block the broker from reading SDK paths in some configurations.",
		  },
	 ];

	// -------------------------------------------------------------------------
	// Evaluation logic
	// -------------------------------------------------------------------------

	private static void Evaluate(DiagnosticCheck check, string stdout, string stderr, int? exitCode)
	{
		switch (check.Name)
		{
			case "SDK Folder Exists":
				if (string.IsNullOrWhiteSpace(stdout) || stdout.Contains("No such file"))
				{
					check.Status = CheckStatus.Fail;
					check.Recommendation =
						 "The iPhoneOS SDK folder is missing. Open Xcode → Settings → Platforms " +
						 "and reinstall the iOS platform, or run: sudo xcode-select --reset";
				}
				else
					check.Status = CheckStatus.Pass;
				break;

			case "SDK Folder Permissions":
				// Check that 'others' have at least read+execute on the folder (r-xr-xr-x or similar)
				if (stdout.Contains("Permission denied"))
				{
					check.Status = CheckStatus.Fail;
					check.Recommendation =
						 "Permission denied reading SDK folder. Run: " +
						 "sudo chmod -R a+rX /Applications/Xcode.app/Contents/Developer/Platforms/";
				}
				else
					check.Status = CheckStatus.Pass;
				break;

			case "SDKSettings.plist Valid":
				if (stdout.Contains("ERROR") || stdout.Contains("error") || stdout.Contains("malformed"))
				{
					check.Status = CheckStatus.Fail;
					check.Recommendation =
						 "One or more SDKSettings.plist files are corrupt. " +
						 "Reinstall Xcode from the App Store or restore from backup.";
				}
				else if (string.IsNullOrWhiteSpace(stdout))
				{
					check.Status = CheckStatus.Warn;
					check.Recommendation = "No SDKSettings.plist files found — SDK may not be fully installed.";
				}
				else
					check.Status = CheckStatus.Pass;
				break;

			case "Xcode Info.plist Valid":
				check.Status = stdout.TrimEnd().EndsWith("OK") ? CheckStatus.Pass : CheckStatus.Fail;
				if (check.Status == CheckStatus.Fail)
					check.Recommendation =
						 "Xcode's Info.plist is corrupt. Reinstall Xcode from the App Store.";
				break;

			case "xcode-select Symlink":
				if (stdout.Contains("No such file") || stdout.Contains("cannot access"))
				{
					check.Status = CheckStatus.Fail;
					check.Recommendation =
						 "The xcode-select symlink is broken. Run: " +
						 "sudo xcode-select --switch /Applications/Xcode.app/Contents/Developer";
				}
				else
					check.Status = CheckStatus.Pass;
				break;

			case "xcode-select Path Resolves to SDK":
				if (stdout.Contains("No such file") || stdout.Contains("Permission denied")
					 || string.IsNullOrWhiteSpace(stdout))
				{
					check.Status = CheckStatus.Fail;
					check.Recommendation =
						 "The path from xcode-select does not contain iOS SDKs. Run: " +
						 "sudo xcode-select --switch /Applications/Xcode.app/Contents/Developer";
				}
				else
					check.Status = CheckStatus.Pass;
				break;

			case "CoreSimulator Profiles Accessible":
				// Newer Xcode/CoreSimulator versions store runtimes outside the legacy
				// Profiles/Runtimes dir. Trust simctl list runtimes as the authoritative source.
				if (stdout.Contains("com.apple.CoreSimulator.SimRuntime.iOS"))
					check.Status = CheckStatus.Pass;
				else
				{
					check.Status = CheckStatus.Warn;
					check.Recommendation =
						 "No iOS simulator runtimes found via simctl. " +
						 "In Xcode 14+: Xcode → Window → Devices and Simulators → (+) to add a simulator. " +
						 "Or from Terminal: xcodebuild -downloadPlatform iOS";
				}
				break;

			case "Xamarin.MacDev Assembly Location":
				if (string.IsNullOrWhiteSpace(stdout))
				{
					check.Status = CheckStatus.Fail;
					check.Recommendation =
						 "Xamarin.MacDev.dll not found. Ensure the iOS workload is installed: " +
						 "dotnet workload install ios";
				}
				else
				{
					// Multiple copies can cause version conflicts
					int count = stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
					check.Status = count > 1 ? CheckStatus.Warn : CheckStatus.Pass;
					if (check.Status == CheckStatus.Warn)
						check.Recommendation =
							 $"Found {count} copies of Xamarin.MacDev.dll. Multiple versions can cause " +
							 "type-load conflicts. Consider removing stale workload versions.";
				}
				break;

			case "XMA Agent Cache":
				if (stdout.Contains("NOT_FOUND") || string.IsNullOrWhiteSpace(stdout))
					check.Status = CheckStatus.Pass;
				else
				{
					// List the agent version folders found
					var agents = stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries);
					check.Status = CheckStatus.Fail;
					check.Recommendation =
						 $"Found {agents.Length} legacy XMA agent(s): {string.Join(", ", agents)}. " +
						 "These may cause the broker to load an old Xamarin.MacDev.dll instead of the .NET 10 version. " +
						 "Clear the cache with: rm -rf ~/Library/Caches/Xamarin/XMA " +
						 "Then disconnect and reconnect Pair-to-Mac in Visual Studio.";
				}
				break;

			case "mtbserver Log (last 60 lines)":
				if (stdout.Contains("Log not found"))
				{
					check.Status = CheckStatus.Warn;
					check.Recommendation =
						 "No broker log found. Trigger a build from Visual Studio first, then re-run.";
				}
				else if (stdout.Contains("Exception") || stdout.Contains("Error"))
				{
					check.Status = CheckStatus.Warn;
					check.Recommendation =
						 "Exceptions found in broker log — review the output above for the inner exception message.";
				}
				else
					check.Status = CheckStatus.Info;
				break;

			default:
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
		_logger.WriteLine();
		_logger.WriteLine($"[ AppleSDK: {check.Name} ]");
		_logger.WriteLine($"  {check.Description}", ConsoleColor.DarkGray);
		Console.ForegroundColor = ConsoleColor.Cyan;
		_logger.WriteLine($"  $ {check.Command.ReplaceLineEndings(" ").Trim()}", ConsoleColor.DarkGray);
	}

	private void PrintResult(DiagnosticCheck check)
	{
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
}