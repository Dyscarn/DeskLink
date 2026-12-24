namespace DeskLink.Core.Capture;

/// <summary>
/// Codec used to compress a captured frame before it is sent over the network.
/// </summary>
public enum FrameCodec : byte { Jpeg = 1, H264 = 2 }
