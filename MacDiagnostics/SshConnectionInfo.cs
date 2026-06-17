namespace MacDiagnostics;

/// <summary>Holds SSH connection parameters.</summary>
public class SshConnectionInfo
{
	public string Host { get; }
	public string Username { get; }

	// Password auth
	public string? Password { get; }

	// Key auth
	public string? KeyFilePath { get; }
	public string? KeyPassphrase { get; }

	// Sudo password (optional — used for fix commands that require sudo)
	public string? SudoPassword { get; set; }

	public bool UseKeyAuth => KeyFilePath is not null;

	public SshConnectionInfo(string host, string username, string password)
	{
		Host = host;
		Username = username;
		Password = password;
	}

	public SshConnectionInfo(string host, string username, string keyFilePath, string? keyPassphrase)
	{
		Host = host;
		Username = username;
		KeyFilePath = keyFilePath;
		KeyPassphrase = keyPassphrase;
	}
}