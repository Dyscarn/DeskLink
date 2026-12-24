namespace DeskLink.Core.Capture;

/// <summary>
/// One encoded frame produced by an <see cref="IFrameEncoder"/>.
/// </summary>
/// <param name="Data">Encoded frame bytes. For H.264 these are Annex B NAL units.</param>
/// <param name="Codec">Codec used to encode the frame.</param>
/// <param name="Keyframe">Whether this frame is a keyframe (JPEG always is; H.264 means it contains an IDR).</param>
public sealed record EncodedFrame(byte[] Data, FrameCodec Codec, bool Keyframe);
