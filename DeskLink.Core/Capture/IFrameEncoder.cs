using SkiaSharp;

namespace DeskLink.Core.Capture;

/// <summary>
/// Converts a captured frame into encoded bytes that can be sent over the network.
/// </summary>
public interface IFrameEncoder : IDisposable
{
	FrameCodec Codec { get; }

	/// <summary>
		/// Encodes one captured frame. Encoders may emit zero, one, or several output frames.
		/// </summary>
		/// <param name="frame">The frame to encode.</param>
		/// <param name="forceKeyframe">Ask the encoder to start the next output with a keyframe.</param>
		/// <param name="output">List that receives the encoded frames.</param>
	void Encode(CapturedFrame frame, bool forceKeyframe, List<EncodedFrame> output);
}
