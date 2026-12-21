namespace DeskLink.Host;

public sealed record HostOptions
{
	public static bool CaptureTest { get; private set; }
	public static bool EncodeTest { get; private set; }
	public static string? BindAddress { get; private set; }
	public static int TargetFps { get; private set; } = 60;
	public static int MonitorIndex { get; private set; }
	public static int UiPort { get; private set; } = 5081;
	public static string? Pin { get; private set; }

	public static void init(string[] args)
	{
		CaptureTest = args.Contains("--capture-test");
		EncodeTest = args.Contains("--encode-test");
		
		for(int i = 0; i < args.Length; i++)
		{
			if(args[i] == "--bind" && i + 1 < args.Length)
			{
				BindAddress = args[++i];
				continue;
			}
			
			if(args[i] == "--fps" && i + 1 < args.Length && int.TryParse(args[++i], out int fps))
			{
				TargetFps = Math.Clamp(fps, 5, 60);
				continue;
			}
			
			if(args[i] == "--monitor" && i + 1 < args.Length && int.TryParse(args[++i], out int monitor))
			{
				MonitorIndex = Math.Max(0, monitor);
				continue;
			}
			
			if(args[i] == "--ui-port" && i + 1 < args.Length && int.TryParse(args[++i], out int uiPort))
			{
				UiPort = Math.Clamp(uiPort, 1024, 65535);
				continue;
			}
			
			if(args[i] == "--pin" && i + 1 < args.Length && args[i + 1].Length == 8 && args[i + 1].All(char.IsDigit))
			{
				Pin = args[++i];
				continue;
			}
		}
	}
}