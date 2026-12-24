using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using DeskLink.Core.Message;
using DeskLink.Core.Net;

namespace DeskLink.Host;

internal static class FirewallBootstrapper
{
	private static readonly string TcpRuleName = $"DeskLink Host (TCP {ProtocolConstants.NET_PORT})";
	private static readonly string UdpRuleName = $"DeskLink Host (UDP {DiscoveryProtocol.DISCOVERY_PORT})";

	public static void EnsureRules()
	{
		if (!OperatingSystem.IsWindows())
			return;

		try
		{
			if (RulesExist())
				return;

			Console.WriteLine("Windows Firewall rules are missing; requesting administrator permission...");

			if (ApplyRules())
			{
				Console.WriteLine("Windows Firewall rules installed.");
				return;
			}
		}
		catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
		{
			Console.WriteLine("[warn] Windows Firewall setup was cancelled.");
			PrintManualHint();
			return;
		}
		catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
		{
			Console.WriteLine($"[warn] Windows Firewall setup failed: {ex.Message}");
			PrintManualHint();
			return;
		}

		PrintManualHint();
	}

	private static void PrintManualHint()
	{
		Console.WriteLine("       Allow inbound TCP 5000 and UDP 5001 for DeskLink Host in Windows Firewall, or pass --skip-firewall if rules are managed manually.");
	}

	private static bool RulesExist()
	{
		string script = $$"""
			$names = @('{{TcpRuleName}}', '{{UdpRuleName}}')
			foreach ($name in $names) {
				$rule = Get-NetFirewallRule -DisplayName $name -ErrorAction SilentlyContinue | Select-Object -First 1
				if ($null -eq $rule -or $rule.Enabled.ToString() -ne 'True' -or $rule.Direction.ToString() -ne 'Inbound' -or $rule.Action.ToString() -ne 'Allow') { exit 1 }
			}
			exit 0
			""";

		return RunPowerShell(script, elevate: false) == 0;
	}

	private static bool ApplyRules()
	{
		string script = $$"""
			$ErrorActionPreference = 'Stop'
			$rules = @(
				@{ Name = '{{TcpRuleName}}'; Protocol = 'TCP'; Port = '{{ProtocolConstants.NET_PORT}}' },
				@{ Name = '{{UdpRuleName}}'; Protocol = 'UDP'; Port = '{{DiscoveryProtocol.DISCOVERY_PORT}}' }
			)
			foreach ($r in $rules) {
				Remove-NetFirewallRule -DisplayName $r.Name -ErrorAction SilentlyContinue
				New-NetFirewallRule -DisplayName $r.Name -Direction Inbound -Action Allow -Protocol $r.Protocol -LocalPort $r.Port -Profile Any -RemoteAddress LocalSubnet | Out-Null
			}
			""";

		return RunPowerShell(script, elevate: true) == 0;
	}

	private static int RunPowerShell(string script, bool elevate)
	{
		string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));

		ProcessStartInfo startInfo = new()
		{
			FileName = "powershell.exe",
			Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}",
			UseShellExecute = elevate,
			CreateNoWindow = !elevate,
			WindowStyle = ProcessWindowStyle.Hidden,
		};

		if (elevate)
			startInfo.Verb = "runas";
		else
		{
			startInfo.RedirectStandardOutput = true;
			startInfo.RedirectStandardError = true;
		}

		using Process? process = Process.Start(startInfo);
		if (process == null)
			return -1;

		if (!elevate)
		{
			_ = process.StandardOutput.ReadToEnd();
			_ = process.StandardError.ReadToEnd();
		}

		process.WaitForExit();
		return process.ExitCode;
	}
}
