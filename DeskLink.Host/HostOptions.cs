namespace DeskLink.Host;

public sealed record HostOptions
{
    public static bool CaptureTest { get; private set; }
    public static bool EncodeTest { get; private set; }

    public static void init(string[] args)
    {
        CaptureTest = args.Contains("--capture-test");
        EncodeTest = args.Contains("--encode-test");
    }
}