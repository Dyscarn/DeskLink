using DeskLink.Core.Message;

namespace DeskLink.Core;

public sealed record CoreOptions
{
	public static bool Verbose { get; private set; }
	public static int Port { get; private set; } = ProtocolConstants.NET_PORT;
	public static LogLevel MinimumLogLevel { get; private set; } = LogLevel.Info;
	public static string? LogFile { get; private set; }

	public static void Init(string[] args)
	{
		bool verbose = Environment.GetEnvironmentVariable("DESKLINK_VERBOSE") is "1" or "true";
		verbose |= args.Contains("--verbose");
		Verbose = verbose;

		LogLevel level = LogLevel.Info;
		string? logFile = null;

		for (int i = 0; i < args.Length; i++)
		{
			if (args[i] == "--log-level" && i + 1 < args.Length &&
				Enum.TryParse(args[++i], ignoreCase: true, out LogLevel parsed))
			{
				level = parsed;
				continue;
			}

			if (args[i] == "--log-file" && i + 1 < args.Length)
			{
				logFile = args[++i];
				continue;
			}
		}

		MinimumLogLevel = verbose ? LogLevel.Verbose : level;
		LogFile = logFile;

		Log.Minimum = MinimumLogLevel;
		Log.FilePath = logFile;
	}
}