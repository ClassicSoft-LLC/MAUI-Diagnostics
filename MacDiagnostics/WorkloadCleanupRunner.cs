using Renci.SshNet;

namespace MacDiagnostics;

/// <summary>
/// Detects and removes .NET SDK versions, workload packs, and manifests on the Mac.
/// Lets the user choose any version to remove, not just old ones.
/// </summary>
public class WorkloadCleanupRunner
{
	private readonly SshConnectionInfo _info;
	private readonly Logger _logger;

	private const string DotNetPathPrefix =
		 "export PATH=\"$PATH:/usr/local/share/dotnet:/usr/local/bin:$HOME/.dotnet\"; ";

	public WorkloadCleanupRunner(SshConnectionInfo info, Logger? logger = null)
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
		_logger.WriteLine("Scanning for .NET SDK and workload versions...\n", ConsoleColor.White);

		await HandleSdkCleanupAsync(client);
		await HandleWorkloadPackCleanupAsync(client);
		await HandleManifestCleanupAsync(client);
		await OfferWorkloadRepairAsync(client);

		client.Disconnect();

		_logger.WriteLine();
		_logger.WriteLine(new string('=', 50));
		_logger.WriteLine("  WORKLOAD CLEANUP COMPLETE");
		_logger.WriteLine(new string('=', 50));
		_logger.WriteLine();
	}

	// -------------------------------------------------------------------------
	// Step 1: SDK cleanup
	// -------------------------------------------------------------------------

	private async Task HandleSdkCleanupAsync(SshClient client)
	{
		_logger.WriteLine(new string('-', 50));
		_logger.WriteLine("  Installed .NET SDKs", ConsoleColor.White);
		_logger.WriteLine(new string('-', 50));

		string sdkList = RunCommand(client, DotNetPathPrefix + "dotnet --list-sdks 2>&1", logCommand: true);

		var sdks = sdkList
			 .Split('\n', StringSplitOptions.RemoveEmptyEntries)
			 .Where(l => l.TrimStart().Length > 0 && char.IsDigit(l.TrimStart()[0]))
			 .Select(l => l.Trim())
			 .ToList();

		if (sdks.Count == 0)
		{
			_logger.WriteLine("  No SDKs found.", ConsoleColor.Yellow);
			return;
		}

		_logger.WriteLine($"  Found {sdks.Count} SDK version(s):\n", ConsoleColor.DarkGray);
		for (int i = 0; i < sdks.Count; i++)
			_logger.WriteLine($"    [{i + 1}] {sdks[i]}", i % 2 == 0 ? ConsoleColor.DarkGray : ConsoleColor.Gray);

		_logger.WriteLine();
		_logger.WriteLine("  Options:", ConsoleColor.Cyan);
		_logger.WriteLine("    Enter numbers to remove (e.g. 1,2 or 1-3)", ConsoleColor.Cyan);
		_logger.WriteLine("    K<number> to keep that version and remove all others (e.g. K2)", ConsoleColor.Cyan);
		_logger.WriteLine("    Enter to skip", ConsoleColor.Cyan);
		_logger.Write("  Choice: ", ConsoleColor.Cyan);

		string input = Console.ReadLine()?.Trim() ?? string.Empty;
		if (string.IsNullOrWhiteSpace(input))
		{
			_logger.WriteLine("  Skipped.", ConsoleColor.DarkGray);
			await Task.Delay(50);
			return;
		}

		List<string> toRemove;
		if (input.StartsWith("K", StringComparison.OrdinalIgnoreCase)
			 && int.TryParse(input[1..], out int keepIdx)
			 && keepIdx >= 1 && keepIdx <= sdks.Count)
		{
			string kept = sdks[keepIdx - 1];
			toRemove = sdks.Where(s => s != kept).ToList();
			_logger.WriteLine($"  Keeping: {kept}", ConsoleColor.Green);
			_logger.WriteLine($"  Removing {toRemove.Count} other SDK(s).", ConsoleColor.Yellow);
		}
		else
		{
			toRemove = ParseSelections(input, sdks.Count)
				 .Select(i => sdks[i - 1])
				 .ToList();
		}

		foreach (var sdk in toRemove)
		{
			string version = sdk.Split(' ')[0];
			_logger.WriteLine($"  Removing SDK {version}...", ConsoleColor.Yellow);

			string cmd = InjectSudoPassword(
				 $"sudo rm -rf /usr/local/share/dotnet/sdk/{version} " +
				 $"$HOME/.dotnet/sdk/{version}");
			_logger.WriteLine($"  $ {MaskSudoPassword(cmd)}", ConsoleColor.Cyan);
			string result = RunCommand(client, cmd, TimeSpan.FromSeconds(60));
			_logger.WriteLine(string.IsNullOrWhiteSpace(result) ? "  Done." : $"  {result}",
				 string.IsNullOrWhiteSpace(result) ? ConsoleColor.Green : ConsoleColor.DarkGray);
		}

		await Task.Delay(50);
	}

	// -------------------------------------------------------------------------
	// Step 2: Workload pack cleanup
	// -------------------------------------------------------------------------

	private async Task HandleWorkloadPackCleanupAsync(SshClient client)
	{
		_logger.WriteLine();
		_logger.WriteLine(new string('-', 50));
		_logger.WriteLine("  Installed Workload Pack Versions", ConsoleColor.White);
		_logger.WriteLine(new string('-', 50));

		// Get all versioned subdirectories under packs
		string rawPacks = RunCommand(client,
			 "find /usr/local/share/dotnet/packs $HOME/.dotnet/packs " +
			 "-mindepth 2 -maxdepth 2 -type d 2>/dev/null | sort", logCommand: true);

		var packs = rawPacks
			 .Split('\n', StringSplitOptions.RemoveEmptyEntries)
			 .Select(l => l.Trim())
			 .Where(l => l.StartsWith('/'))
			 .ToList();

		if (packs.Count == 0)
		{
			_logger.WriteLine("  No workload pack version folders found.", ConsoleColor.Yellow);
			return;
		}

		// Show with sizes
		_logger.WriteLine($"  Found {packs.Count} pack version folder(s):\n", ConsoleColor.DarkGray);
		for (int i = 0; i < packs.Count; i++)
		{
			string size = RunCommand(client, $"du -sh \"{packs[i]}\" 2>/dev/null | cut -f1").Trim();
			_logger.WriteLine($"    [{i + 1}] {packs[i]}  ({size})", i % 2 == 0 ? ConsoleColor.DarkGray : ConsoleColor.Gray);
		}

		_logger.WriteLine();
		_logger.WriteLine("  Options:", ConsoleColor.Cyan);
		_logger.WriteLine("    Enter numbers to remove (e.g. 1,2 or 1-3)", ConsoleColor.Cyan);
		_logger.WriteLine("    K<number> to keep that entry and remove all others (e.g. K2)", ConsoleColor.Cyan);
		_logger.WriteLine("    Enter to skip", ConsoleColor.Cyan);
		_logger.Write("  Choice: ", ConsoleColor.Cyan);

		string input = Console.ReadLine()?.Trim() ?? string.Empty;
		if (string.IsNullOrWhiteSpace(input))
		{
			_logger.WriteLine("  Skipped.", ConsoleColor.DarkGray);
			await Task.Delay(50);
			return;
		}

		List<string> toRemove;
		if (input.StartsWith("K", StringComparison.OrdinalIgnoreCase)
			 && int.TryParse(input[1..], out int keepIdx)
			 && keepIdx >= 1 && keepIdx <= packs.Count)
		{
			string kept = packs[keepIdx - 1];
			toRemove = packs.Where(p => p != kept).ToList();
			_logger.WriteLine($"  Keeping: {kept}", ConsoleColor.Green);
			_logger.WriteLine($"  Removing {toRemove.Count} other pack(s).", ConsoleColor.Yellow);
		}
		else
		{
			toRemove = ParseSelections(input, packs.Count)
				 .Select(i => packs[i - 1])
				 .ToList();
		}

		foreach (var packPath in toRemove)
		{
			_logger.WriteLine($"  Removing {packPath} ...", ConsoleColor.Yellow);
			string removePackCmd = InjectSudoPassword($"sudo rm -rf \"{packPath}\"");
			_logger.WriteLine($"  $ {MaskSudoPassword(removePackCmd)}", ConsoleColor.Cyan);
			string result = RunCommand(client, removePackCmd, TimeSpan.FromSeconds(60));
			_logger.WriteLine(string.IsNullOrWhiteSpace(result) ? "  Done." : $"  {result}",
				 string.IsNullOrWhiteSpace(result) ? ConsoleColor.Green : ConsoleColor.DarkGray);
		}

		await Task.Delay(50);
	}

	// -------------------------------------------------------------------------
	// Step 3: Manifest cleanup
	// -------------------------------------------------------------------------

	private async Task HandleManifestCleanupAsync(SshClient client)
	{
		_logger.WriteLine();
		_logger.WriteLine(new string('-', 50));
		_logger.WriteLine("  SDK Manifests", ConsoleColor.White);
		_logger.WriteLine(new string('-', 50));

		string rawManifests = RunCommand(client,
			 "find /usr/local/share/dotnet/sdk-manifests $HOME/.dotnet/sdk-manifests " +
			 "-mindepth 1 -maxdepth 1 -type d 2>/dev/null | sort", logCommand: true);

		var manifests = rawManifests
			 .Split('\n', StringSplitOptions.RemoveEmptyEntries)
			 .Select(l => l.Trim())
			 .Where(l => l.StartsWith('/'))
			 .ToList();

		if (manifests.Count == 0)
		{
			_logger.WriteLine("  No manifest directories found.", ConsoleColor.Yellow);
			return;
		}

		_logger.WriteLine($"  Found {manifests.Count} manifest folder(s):\n", ConsoleColor.DarkGray);
		for (int i = 0; i < manifests.Count; i++)
		{
			string size = RunCommand(client, $"du -sh \"{manifests[i]}\" 2>/dev/null | cut -f1").Trim();
			_logger.WriteLine($"    [{i + 1}] {manifests[i]}  ({size})", i % 2 == 0 ? ConsoleColor.DarkGray : ConsoleColor.Gray);
		}

		_logger.WriteLine();
		_logger.WriteLine("  Options:", ConsoleColor.Cyan);
		_logger.WriteLine("    Enter numbers to remove (e.g. 1,2 or 1-3)", ConsoleColor.Cyan);
		_logger.WriteLine("    K<number> to keep that entry and remove all others (e.g. K2)", ConsoleColor.Cyan);
		_logger.WriteLine("    Enter to skip", ConsoleColor.Cyan);
		_logger.Write("  Choice: ", ConsoleColor.Cyan);

		string input = Console.ReadLine()?.Trim() ?? string.Empty;
		if (string.IsNullOrWhiteSpace(input))
		{
			_logger.WriteLine("  Skipped.", ConsoleColor.DarkGray);
			await Task.Delay(50);
			return;
		}

		List<string> toRemove;
		if (input.StartsWith("K", StringComparison.OrdinalIgnoreCase)
			 && int.TryParse(input[1..], out int keepIdx)
			 && keepIdx >= 1 && keepIdx <= manifests.Count)
		{
			string kept = manifests[keepIdx - 1];
			toRemove = manifests.Where(m => m != kept).ToList();
			_logger.WriteLine($"  Keeping: {kept}", ConsoleColor.Green);
			_logger.WriteLine($"  Removing {toRemove.Count} other manifest(s).", ConsoleColor.Yellow);
		}
		else
		{
			toRemove = ParseSelections(input, manifests.Count)
				 .Select(i => manifests[i - 1])
				 .ToList();
		}

		foreach (var manifestPath in toRemove)
		{
			_logger.WriteLine($"  Removing {manifestPath} ...", ConsoleColor.Yellow);
			string removeManifestCmd = InjectSudoPassword($"sudo rm -rf \"{manifestPath}\"");
			_logger.WriteLine($"  $ {MaskSudoPassword(removeManifestCmd)}", ConsoleColor.Cyan);
			string result = RunCommand(client, removeManifestCmd, TimeSpan.FromSeconds(60));
			_logger.WriteLine(string.IsNullOrWhiteSpace(result) ? "  Done." : $"  {result}",
				 string.IsNullOrWhiteSpace(result) ? ConsoleColor.Green : ConsoleColor.DarkGray);
		}

		await Task.Delay(50);
	}

	// -------------------------------------------------------------------------
	// Step 4: Workload repair
	// -------------------------------------------------------------------------

	private async Task OfferWorkloadRepairAsync(SshClient client)
	{
		_logger.WriteLine();
		_logger.WriteLine(new string('-', 50));
		_logger.WriteLine("  Workload Repair", ConsoleColor.White);
		_logger.WriteLine(new string('-', 50));
		_logger.WriteLine("  Recommended after cleanup to reconcile workload state.", ConsoleColor.DarkGray);
		_logger.Write("  Run dotnet workload repair now? [y/N]: ", ConsoleColor.Cyan);

		string answer = Console.ReadLine()?.Trim().ToLowerInvariant() ?? "n";
		if (answer != "y" && answer != "yes")
		{
			_logger.WriteLine("  Skipped.", ConsoleColor.DarkGray);
			return;
		}

		_logger.WriteLine("  Running (this may take a while)...", ConsoleColor.Yellow);

		string repairCmd = DotNetPathPrefix +
			 InjectSudoPassword("sudo env PATH=\"$PATH:/usr/local/share/dotnet:/usr/local/bin\" dotnet workload repair --verbosity normal 2>&1");
		_logger.WriteLine($"  $ {MaskSudoPassword(repairCmd)}", ConsoleColor.Cyan);
		string result = RunCommand(client, repairCmd, TimeSpan.FromMinutes(10));
		_logger.WriteLine(result, ConsoleColor.DarkGray);
		_logger.WriteLine("  Repair complete.", ConsoleColor.Green);

		await Task.Delay(50);
	}

	// -------------------------------------------------------------------------
	// Helpers
	// -------------------------------------------------------------------------

	/// <summary>
	/// Parses a comma-separated list of integers e.g. "1,3,5" or "1-3,5".
	/// Returns valid 1-based indices within range.
	/// </summary>
	private static IEnumerable<int> ParseSelections(string input, int max)
	{
		var result = new SortedSet<int>();
		foreach (var token in input.Split(',', StringSplitOptions.RemoveEmptyEntries))
		{
			string t = token.Trim();
			// Support ranges like "1-3"
			if (t.Contains('-'))
			{
				var parts = t.Split('-');
				if (parts.Length == 2
					 && int.TryParse(parts[0], out int from)
					 && int.TryParse(parts[1], out int to))
				{
					for (int i = from; i <= to; i++)
						if (i >= 1 && i <= max) result.Add(i);
				}
			}
			else if (int.TryParse(t, out int n) && n >= 1 && n <= max)
			{
				result.Add(n);
			}
		}
		return result;
	}

	private string RunCommand(SshClient client, string command, TimeSpan? timeout = null, bool logCommand = false)
	{
		string clean = command.ReplaceLineEndings("\n").Replace("\r", "");
		if (logCommand)
			_logger.WriteLine($"  $ {MaskSudoPassword(clean)}", ConsoleColor.Cyan);
		using var cmd = client.CreateCommand(clean);
		cmd.CommandTimeout = timeout ?? TimeSpan.FromSeconds(30);
		cmd.Execute();
		return (cmd.Result + cmd.Error).Trim();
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