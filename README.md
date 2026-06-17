# MAUI-Diagnostics

This is a Vibe Coded Console App made by Claude to diagnose and fix issues in a .NET MAUI build environment. 

USE THIS AT YOUR OWN RISK.

Use `.gitignore` to prevent secrets from being committed

# Mac iOS SDK Diagnostics Tool — Feature List

## Connection
- SSH connection to Mac using password or private key authentication
- Sudo password support for elevated commands
- `secrets.txt` file for storing connection details securely
- Timestamped log files for each session

---

## Menu Options

### (1) General Checks (Mac)
- macOS version
- Xcode path and version
- Xcode license accepted
- Xcode first launch completed
- iOS SDK present
- iOS Simulators installed
- .NET SDK on Mac
- Xamarin.iOS / .NET iOS workload
- Mono version
- mtbserver broker log
- AppleSdkSettings SDK folder probe
- Disk space

### (2) Deep AppleSdkSettings Checks
- SDK folder exists and permissions
- SDKSettings.plist validity
- Xcode Info.plist validity
- xcode-select symlink and path consistency
- CoreSimulator profiles accessible
- Xamarin.MacDev.dll location
- Broker process user context
- mtbserver log (last 60 lines)
- Xamarin logs directory
- System Integrity Protection status
- XMA agent cache detection

### (3) .NET Workload Checks (Mac)
- dotnet version and SDK list
- Workload list
- iOS workload installed
- Workload manifests present
- iOS manifest present
- iOS packs installed
- Xamarin.MacDev.dll present
- Workload repair
- NuGet config

### (4) Cache Diagnostics
- XMA agent cache
- Xamarin build server cache (mtbs)
- Xamarin.iOS cache
- Full Xamarin cache directory
- NuGet package cache
- NuGet HTTP cache
- dotnet tool resolver cache
- dotnet shims
- MSBuild cache
- Visual Studio cache
- Visual Studio application support
- Temp build artifacts
- Individual cache clearing with size shown before clearing

### (5) Workload Cleanup (Remove Old Versions)
- Lists all installed .NET SDK versions with sizes
- Lists all workload pack version folders with sizes
- Lists all SDK manifest folders with sizes
- Numbered selection to remove specific versions
- `K<number>` to keep a specific version and remove all others
- Range selection (e.g. `1-3`)
- Alternating row colors for readability
- Offers dotnet workload repair after cleanup

### (6) IDB Diagnostics

Not sure if this part does much... I didn't really need it.

- idb-companion installed
- idb-companion version
- fb-idb Python package
- IDB agent cache detection and clearing
- Full XMA agent cache
- Broker log filtered for IDB errors
- Broker log filtered for all errors
- Simulator booted status
- IDB port 10882 check

### (7) Windows Workload Checks (local, no SSH)
- dotnet version and SDK list
- Workload list
- iOS workload installed
- MAUI workload installed
- Microsoft.iOS.Sdk pack present
- Workload manifests
- iOS SDK pack version
- NuGet sources (nuget.org enabled)
- Xamarin.MacDev.dll location on Windows
- Workload repair (prompted)
- Workload update (prompted)
- iOS workload reinstall (prompted)
- MAUI workload reinstall (prompted)

### (8) Run All
- Runs all of the above in sequence

---

## General Features
- Color-coded output (PASS / WARN / FAIL / INFO)
- Every command shown before it runs
- Sudo passwords masked in output
- Fix prompts for actionable failures across all runners
- Full output captured — no truncation
- Real-time streaming output for Windows fix commands
- Log file written alongside console output
- Main menu loops until you choose X to exit
- Errors in one runner don't crash the app


# secrets.txt Format

Place this file in the same directory as the executable.
Lines starting with `#` are ignored. Keys are case-insensitive.

---

## Required

```
host         = 192.168.1.100
username     = johndoe
```

---

## Authentication (use one or the other, not both)

### Password Auth
```
password     = yourpassword
```

### SSH Key Auth
```
keyfile       = ~/.ssh/id_rsa
keypassphrase = yourpassphrase
```

---

## Optional

```
# Sudo password for fix commands that require elevated privileges
sudopassword = yoursudopassword

# Log file base name — a timestamp is appended automatically
# e.g. diagnostics_2026_06_08_02_45_30.log
logfile      = diagnostics.log
```

---

## Full Example

```
host         = 192.168.1.100
username     = brienking
password     = yourpassword
sudopassword = yoursudopassword
logfile      = diagnostics.log
```