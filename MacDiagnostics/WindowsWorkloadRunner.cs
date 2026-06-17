namespace MacDiagnostics;

/// <summary>
/// Checks the .NET iOS workload installation on the local Windows machine.
/// Runs locally — no SSH required.
/// </summary>
public class WindowsWorkloadRunner
{
	private readonly Logger _logger;

	public WindowsWorkloadRunner(Logger? logger = null)
	{
		_logger = logger ?? new Logger();
	}

	public async Task RunAsync()
	{
		_logger.WriteLine("Checking local Windows .NET workload installation...\n", ConsoleColor.White);

		var checks = BuildChecks();
		int passed = 0, failed = 0, warned = 0;

		foreach (var check in checks)
		{
			PrintHeader(check);

			(string output, int? exitCode) = RunLocal(check.Command);
			check.Output = output.Trim();

			Evaluate(check, check.Output, exitCode);
			PrintResult(check);

			if (check.Status == CheckStatus.Pass) passed++;
			else if (check.Status == CheckStatus.Fail) failed++;
			else if (check.Status == CheckStatus.Warn) warned++;

			if (check.FixCommand is not null
				 && check.Status is CheckStatus.Fail or CheckStatus.Warn)
			{
				await PromptAndFixAsync(check);
			}

			await Task.Delay(50);
		}

		_logger.WriteLine();
		_logger.WriteLine(new string('=', 50));
		_logger.WriteLine("  WINDOWS WORKLOAD SUMMARY");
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

	private static List<DiagnosticCheck> BuildChecks() =>
	[
		 new()
		  {
				Name        = "dotnet Version",
				Command     = "dotnet --version",
				Description = "Confirms dotnet is installed and on PATH on Windows.",
		  },
		  new()
		  {
				Name        = "dotnet SDK List",
				Command     = "dotnet --list-sdks",
				Description = "Lists all installed .NET SDKs on Windows.",
		  },
		  new()
		  {
				Name        = "Workload List",
				Command     = "dotnet workload list",
				Description = "Lists all installed workloads on Windows.",
		  },
		  new()
		  {
				Name        = "iOS Workload Installed",
				Command     = "dotnet workload list",
				Description = "Checks that the ios workload is present on Windows.",
				FixCommand  = "dotnet workload install ios",
		  },
		  new()
		  {
				Name        = "MAUI Workload Installed",
				Command     = "dotnet workload list",
				Description = "Checks that the maui workload is present (required for MAUI iOS projects).",
				FixCommand  = "dotnet workload install maui",
		  },
		  new()
		  {
				Name        = "iOS Workload Packs",
				Command     = "dotnet workload list",
				Description = "Lists detailed workload pack information for the iOS workload.",
		  },
		  new()
		  {
				Name        = "Microsoft.iOS.Sdk Pack",
				Command     = $"dir \"{Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "packs")}\" /b",
				Description = "Checks for Microsoft.iOS.Sdk in the Windows dotnet packs directory.",
		  },
		  new()
		  {
				Name        = "Workload Manifests",
				Command     = $"dir \"{Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "sdk-manifests")}\" /b",
				Description = "Lists SDK manifest folders on Windows.",
		  },
		  new()
		  {
				Name        = "iOS SDK Pack Version",
				Command     = $"dir \"{Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "packs")}\" /b",
				Description = "Shows which Microsoft.iOS.Sdk versions are installed on Windows.",
		  },
		  new()
		  {
				Name        = "NuGet Sources",
				Command     = "dotnet nuget list source",
				Description = "Confirms nuget.org is enabled — required for workload pack downloads.",
		  },
		  new()
		  {
				Name        = "Xamarin.MacDev.dll on Windows",
				Command     = "INTERNAL:FindXamarinMacDev",
				Description = "Locates Xamarin.MacDev.dll in the Windows iOS SDK packs - compare version with Mac to identify mismatches.",
		  },
		  new()
		  {
				Name        = "Workload Repair",
				Command     = "INTERNAL:Skip",
				Description = "Repairs inconsistent workload state on Windows — re-installs missing or corrupt packs.",
				FixCommand  = "dotnet workload repair",
		  },
		  new()
		  {
				Name        = "Workload Update",
				Command     = "dotnet workload list",
				Description = "Checks if workload updates are available.",
				FixCommand  = "dotnet workload update",
		  },
		  new()
		  {
				Name        = "Restore iOS Workload",
				Command     = "dotnet workload list",
				Description = "Reinstalls the iOS workload from scratch.",
				FixCommand  = "dotnet workload install ios --skip-sign-check",
		  },
		  new()
		  {
				Name        = "Restore MAUI Workload",
				Command     = "dotnet workload list",
				Description = "Reinstalls the MAUI workload from scratch.",
				FixCommand  = "dotnet workload install maui --skip-sign-check",
		  },
	 ];

	// -------------------------------------------------------------------------
	// Evaluation
	// -------------------------------------------------------------------------

	private static void Evaluate(DiagnosticCheck check, string output, int? exitCode)
	{
		switch (check.Name)
		{
			case "dotnet Version":
				if (string.IsNullOrWhiteSpace(output) || output.Contains("not recognized") || output.Contains("not found"))
				{
					check.Status = CheckStatus.Fail;
					check.Recommendation = "dotnet is not on PATH. Install .NET SDK from https://dot.net";
				}
				else
					check.Status = CheckStatus.Pass;
				break;

			case "iOS Workload Installed":
				if (output.Contains("ios", StringComparison.OrdinalIgnoreCase))
					check.Status = CheckStatus.Pass;
				else
				{
					check.Status = CheckStatus.Fail;
					check.Recommendation = "iOS workload not installed on Windows. The fix command will run: dotnet workload install ios";
				}
				break;

			case "MAUI Workload Installed":
				if (output.Contains("maui", StringComparison.OrdinalIgnoreCase))
					check.Status = CheckStatus.Pass;
				else
				{
					check.Status = CheckStatus.Warn;
					check.Recommendation = "MAUI workload not installed. Required for .NET MAUI iOS projects: dotnet workload install maui";
				}
				break;

			case "Microsoft.iOS.Sdk Pack":
			case "iOS SDK Pack Version":
				if (output.Contains("Microsoft.iOS", StringComparison.OrdinalIgnoreCase))
					check.Status = CheckStatus.Pass;
				else
				{
					check.Status = CheckStatus.Fail;
					check.Recommendation = "Microsoft.iOS.Sdk pack not found in Windows packs directory. Run: dotnet workload install ios";
				}
				break;

			case "NuGet Sources":
				{
					// Find the line containing nuget.org and check if that specific entry is disabled
					var lines = output.Split('\n');
					bool nugetFound = false;
					bool nugetDisabled = false;
					for (int i = 0; i < lines.Length; i++)
					{
						if (lines[i].Contains("nuget.org", StringComparison.OrdinalIgnoreCase))
						{
							nugetFound = true;
							// The [Enabled]/[Disabled] flag is on the same line
							if (lines[i].Contains("[Disabled]", StringComparison.OrdinalIgnoreCase))
								nugetDisabled = true;
							break;
						}
					}

					if (!nugetFound)
					{
						check.Status = CheckStatus.Warn;
						check.Recommendation = "nuget.org source not found. Add it: dotnet nuget add source https://api.nuget.org/v3/index.json -n nuget.org";
					}
					else if (nugetDisabled)
					{
						check.Status = CheckStatus.Warn;
						check.Recommendation = "nuget.org is disabled. Re-enable it: dotnet nuget enable source nuget.org";
					}
					else
						check.Status = CheckStatus.Pass;
					break;
				}

			case "Xamarin.MacDev.dll on Windows":
				if (string.IsNullOrWhiteSpace(output) || output.Contains("File Not Found") || output.Contains("not found"))
				{
					check.Status = CheckStatus.Fail;
					check.Recommendation =
						 "Xamarin.MacDev.dll not found on Windows. " +
						 "Run: dotnet workload install ios";
				}
				else
				{
					check.Status = CheckStatus.Pass;
					// Show each copy found with its full path for version comparison
					check.Output = output;
				}
				break;

			case "Workload Repair":
				check.Status = CheckStatus.Warn;
				check.Recommendation = "Apply fix to run: dotnet workload repair";
				break;

			case "Workload Update":
				check.Status = CheckStatus.Warn;
				check.Recommendation = "Apply fix to update all workloads to latest: dotnet workload update";
				break;

			case "Restore iOS Workload":
				check.Status = CheckStatus.Warn;
				check.Recommendation = "Apply fix to reinstall the iOS workload: dotnet workload install ios";
				break;

			case "Restore MAUI Workload":
				check.Status = CheckStatus.Warn;
				check.Recommendation = "Apply fix to reinstall the MAUI workload: dotnet workload install maui";
				break;

			default:
				check.Status = string.IsNullOrWhiteSpace(output) || exitCode != 0
					 ? CheckStatus.Warn
					 : CheckStatus.Pass;
				break;
		}
	}

	// -------------------------------------------------------------------------
	// Fix prompt
	// -------------------------------------------------------------------------

	private async Task PromptAndFixAsync(DiagnosticCheck check)
	{
		_logger.WriteLine();
		_logger.WriteLine($"  Fix available: {check.FixCommand}", ConsoleColor.Cyan);
		_logger.Write("  Apply fix? [y/N]: ", ConsoleColor.Cyan);

		string answer = Console.ReadLine()?.Trim().ToLowerInvariant() ?? "n";
		if (answer != "y" && answer != "yes")
		{
			_logger.WriteLine("  Skipped.", ConsoleColor.DarkGray);
			return;
		}

		_logger.WriteLine("  Running fix (this may take a while)...", ConsoleColor.Yellow);
		_logger.WriteLine($"  $ {check.FixCommand}", ConsoleColor.Cyan);

		int? exitCode = await RunLocalStreamedAsync(check.FixCommand!, TimeSpan.FromMinutes(10));

		if (exitCode is 0)
			_logger.WriteLine("  Fix applied successfully.", ConsoleColor.Green);
		else
			_logger.WriteLine($"  Fix exited with code {exitCode?.ToString() ?? "unknown"} — review output above.", ConsoleColor.Red);
	}

	/// <summary>
	/// Runs a local command and streams each output line to the console and log
	/// in real time rather than waiting for the process to finish.
	/// </summary>
	private async Task<int?> RunLocalStreamedAsync(string command, TimeSpan? timeout = null)
	{
		int space = command.IndexOf(' ');
		string exe = space > 0 ? command[..space] : command;
		string args = space > 0 ? command[(space + 1)..] : string.Empty;

		try
		{
			var psi = new System.Diagnostics.ProcessStartInfo
			{
				FileName = exe,
				Arguments = args,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				UseShellExecute = false,
				CreateNoWindow = true,
			};

			using var process = new System.Diagnostics.Process { StartInfo = psi };

			process.OutputDataReceived += (_, e) =>
			{
				if (e.Data is not null)
					_logger.WriteLine($"  > {e.Data}", ConsoleColor.DarkGray);
			};

			process.ErrorDataReceived += (_, e) =>
			{
				if (e.Data is not null)
					_logger.WriteLine($"  > {e.Data}", ConsoleColor.DarkGray);
			};

			process.Start();
			process.BeginOutputReadLine();
			process.BeginErrorReadLine();

			var to = timeout ?? TimeSpan.FromMinutes(10);
			await Task.Run(() => process.WaitForExit((int)to.TotalMilliseconds));

			if (!process.HasExited)
			{
				process.Kill();
				_logger.WriteLine("  TIMEOUT — process killed.", ConsoleColor.Red);
				return null;
			}

			return process.ExitCode;
		}
		catch (Exception ex)
		{
			_logger.WriteLine($"  ERROR: {ex.Message}", ConsoleColor.Red);
			return null;
		}
	}

	// -------------------------------------------------------------------------
	// Local process execution
	// -------------------------------------------------------------------------

	private static (string output, int? exitCode) RunLocal(string command, TimeSpan? timeout = null)
	{
		// Handle internal C# commands that don't shell out
		if (command == "INTERNAL:Skip")
			return ("(Prompt only — apply fix to run this command.)", 0);

		if (command == "INTERNAL:FindXamarinMacDev")
		{
			string packsDir = Path.Combine(
				 Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
				 "dotnet", "packs");

			if (!Directory.Exists(packsDir))
				return ("Packs directory not found: " + packsDir, 1);

			var files = Directory.GetFiles(packsDir, "Xamarin.MacDev.dll", SearchOption.AllDirectories);
			return files.Length > 0
				 ? (string.Join(Environment.NewLine, files), 0)
				 : ("Xamarin.MacDev.dll not found under " + packsDir, 1);
		}

		// Split "dotnet workload list" into executable + args
		// For dir commands, run via cmd.exe
		string exe, args;

		if (command.TrimStart().StartsWith("dir ", StringComparison.OrdinalIgnoreCase)
			 || command.TrimStart().StartsWith("dir\"", StringComparison.OrdinalIgnoreCase))
		{
			exe = "cmd.exe";
			args = $"/c {command}";
		}
		else
		{
			int space = command.IndexOf(' ');
			exe = space > 0 ? command[..space] : command;
			args = space > 0 ? command[(space + 1)..] : string.Empty;
		}

		try
		{
			var psi = new System.Diagnostics.ProcessStartInfo
			{
				FileName = exe,
				Arguments = args,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				UseShellExecute = false,
				CreateNoWindow = true,
			};

			using var process = System.Diagnostics.Process.Start(psi)!;

			var to = timeout ?? TimeSpan.FromSeconds(30);
			bool finished = process.WaitForExit((int)to.TotalMilliseconds);

			string stdout = process.StandardOutput.ReadToEnd();
			string stderr = process.StandardError.ReadToEnd();

			if (!finished)
			{
				process.Kill();
				return ($"TIMEOUT after {to.TotalSeconds}s\n{stdout}{stderr}", null);
			}

			return ((stdout + stderr).Trim(), process.ExitCode);
		}
		catch (Exception ex)
		{
			return ($"ERROR: {ex.Message}", null);
		}
	}

	// -------------------------------------------------------------------------
	// Console/log helpers
	// -------------------------------------------------------------------------

	private void PrintHeader(DiagnosticCheck check)
	{
		_logger.WriteLine();
		_logger.WriteLine($"[ Windows: {check.Name} ]", ConsoleColor.White);
		_logger.WriteLine($"  {check.Description}", ConsoleColor.DarkGray);
		_logger.WriteLine($"  $ {check.Command}", ConsoleColor.Cyan);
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
}