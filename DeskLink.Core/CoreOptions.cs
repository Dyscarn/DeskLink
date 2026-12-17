namespace DeskLink.Core;

public sealed record CoreOptions
{
    public static bool Verbose { get; private set; }
    public static int Port { get; private set; } = ProtocolConstants.NET_PORT;

    public static void init(string[] args)
    {
        bool verbose = Environment.GetEnvironmentVariable("DESKLINK_VERBOSE") is "1" or "true";

        Verbose = args.Contains("--verbose") || verbose;
    }
}