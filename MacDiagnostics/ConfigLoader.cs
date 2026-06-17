namespace MacDiagnostics;

/// <summary>
/// Reads a simple key=value config file (one entry per line).
/// Lines starting with # are treated as comments and ignored.
/// </summary>
public static class ConfigLoader
{
	public static Dictionary<string, string> Load(string path)
	{
		var config = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

		foreach (var raw in File.ReadAllLines(path))
		{
			string line = raw.Trim();
			if (string.IsNullOrEmpty(line) || line.StartsWith('#')) continue;

			int eq = line.IndexOf('=');
			if (eq < 1) continue;

			string key = line[..eq].Trim();
			string value = line[(eq + 1)..].Trim();
			config[key] = value;
		}

		return config;
	}

	public static SshConnectionInfo? TryBuildConnectionInfo(Dictionary<string, string> config)
	{
		if (!config.TryGetValue("host", out string? host) || string.IsNullOrWhiteSpace(host))
			return null;
		if (!config.TryGetValue("username", out string? username) || string.IsNullOrWhiteSpace(username))
			return null;

		SshConnectionInfo info;

		if (config.TryGetValue("keyfile", out string? keyFile) && !string.IsNullOrWhiteSpace(keyFile))
		{
			keyFile = keyFile.Replace("~", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
			config.TryGetValue("keypassphrase", out string? keyPassphrase);
			info = new SshConnectionInfo(host, username, keyFile, keyPassphrase);
		}
		else if (config.TryGetValue("password", out string? password) && !string.IsNullOrWhiteSpace(password))
		{
			info = new SshConnectionInfo(host, username, password);
		}
		else
		{
			return null;
		}

		if (config.TryGetValue("sudopassword", out string? sudo) && !string.IsNullOrWhiteSpace(sudo))
			info.SudoPassword = sudo;

		return info;
	}

	public static string? TryGetLogFile(Dictionary<string, string> config)
	{
		config.TryGetValue("logfile", out string? logFile);
		return string.IsNullOrWhiteSpace(logFile) ? null : logFile;
	}
}