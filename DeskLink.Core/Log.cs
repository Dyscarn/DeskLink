namespace DeskLink.Core;

public enum LogLevel
{
	Verbose = 0,
	Info = 1,
	Warn = 2,
	Error = 3,
}

public static class Log
{
	private static readonly object _lock = new();

	public static LogLevel Minimum { get; set; } = LogLevel.Info;
	public static string? FilePath { get; set; }

	public static void Verbose(string tag, string message) => Write(LogLevel.Verbose, tag, message);
	public static void Info(string tag, string message) => Write(LogLevel.Info, tag, message);
	public static void Warn(string tag, string message) => Write(LogLevel.Warn, tag, message);
	public static void Error(string tag, string message) => Write(LogLevel.Error, tag, message);

	private static void Write(LogLevel level, string tag, string message)
	{
		if (level < Minimum)
			return;

		string line = $"{DateTime.Now:HH:mm:ss.fff} {Label(level)} [{tag}] {message}";

		lock (_lock)
		{
			bool color = !Console.IsOutputRedirected;
			ConsoleColor previous = Console.ForegroundColor;

			if (color)
			{
				Console.ForegroundColor = level switch
				{
					LogLevel.Warn => ConsoleColor.Yellow,
					LogLevel.Error => ConsoleColor.Red,
					LogLevel.Verbose => ConsoleColor.DarkGray,
					_ => previous,
				};
			}

			Console.WriteLine(line);

			if (color)
				Console.ForegroundColor = previous;

			if (FilePath != null)
			{
				try
				{
					File.AppendAllText(FilePath, line + Environment.NewLine);
				}
				catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
				{
					// logging must never take the app down
				}
			}
		}
	}

	private static string Label(LogLevel level) => level switch
	{
		LogLevel.Verbose => "TRACE",
		LogLevel.Info => "INFO ",
		LogLevel.Warn => "WARN ",
		LogLevel.Error => "ERROR",
		_ => "INFO ",
	};
}
