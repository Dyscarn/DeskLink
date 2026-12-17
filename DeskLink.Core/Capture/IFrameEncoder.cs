namespace DeskLink.Core.Capture;

/// <summary>
/// Converts a captured frame into encoded bytes that can be sent over the network.
/// </summary>
public interface IFrameEncoder : IDisposable
{
    int Encode(CapturedFrame frame, Span<byte> destination);
}
