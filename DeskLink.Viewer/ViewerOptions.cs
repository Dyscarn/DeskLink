namespace DeskLink.Viewer;

internal static class ViewerOptions
{
	public static string? Host { get; private set; }

	public static void Init(string[] args)
	{
		for (int i = 0; i < args.Length; i++)
		{
			if (args[i] == "--host" && i + 1 < args.Length)
			{
				Host = args[++i];
				continue;
			}
		}
	}
}