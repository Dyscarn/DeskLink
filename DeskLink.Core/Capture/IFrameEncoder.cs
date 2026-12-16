namespace DeskLink.Core.Capture;

public interface IFrameEncoder
{
    byte[] Encode(CapturedFrame frame);
}
