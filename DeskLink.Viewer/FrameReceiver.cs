using System.Buffers.Binary;
using System.Net.Security;
using DeskLink.Core;
using DeskLink.Core.Capture;
using DeskLink.Core.Clipboard;
using DeskLink.Core.Message;

namespace DeskLink.Viewer;

internal static class FrameReceiver
{
	public static async Task<string?> ReceiveAsync(
		SslStream stream,
		FrameHub hub,
		HostConnection connection,
		CancellationToken ct)
	{
		int frameCount = 0;
		long bytesSinceReport = 0;
		long lastDropped = 0;
		long lastReport = Environment.TickCount64;

		while (!ct.IsCancellationRequested)
		{
			Message message = await MessageReader.ReadAsync(stream, ct);

			if (message.Header.Type == MessageType.Disconnect)
				return "Host ended the session.";

			if (message.Header.Type == MessageType.ClipboardText)
			{
				if (ClipboardCodec.TryDeserializeText(
					message.Payload,
					out uint requestId,
					out ClipboardTextResult result))
					connection.CompleteClipboardRequest(requestId, result);
				else
					Util.WriteLineVerbose("[warn] Ignoring malformed ClipboardText message.");

				continue;
			}
				
			if (message.Header.Type != MessageType.ScreenFrame)
			{
				Util.WriteLineVerbose($"Ignoring unexpected message {message.Header.Type}.");
				continue;
			}

			byte[] payload = message.Payload;
			const int prefix = ProtocolConstants.FRAME_PREFIX_SIZE;

			if (payload.Length < prefix)
				throw new InvalidDataException("Malformed frame: payload shorter than prefix.");

			FrameCodec codec = (FrameCodec)payload[0];
			if (codec is not (FrameCodec.Jpeg or FrameCodec.H264))
				throw new InvalidDataException($"Unsupported frame coded {(byte)codec}.");

			bool hostCursorVisible = (payload[1] & 1) != 0;
			bool keyframe = (payload[1] & 2) != 0;
			int monitor = BinaryPrimitives.ReadUInt16BigEndian(payload.AsSpan(2, 2));
			int width = checked((int)BinaryPrimitives.ReadUInt32BigEndian(payload.AsSpan(4, 4)));
			int height = checked((int)BinaryPrimitives.ReadUInt32BigEndian(payload.AsSpan(8, 4)));
			int frameLength = checked((int)BinaryPrimitives.ReadUInt32BigEndian(payload.AsSpan(12, 4)));

			if (width <= 0 || height <= 0 || frameLength != payload.Length - prefix)
				throw new InvalidDataException("Malformed frame header.");

			// send pure JPEG bytes to the browser
			byte[] packet = new byte[2 + frameLength];
			packet[0] = (byte)((hostCursorVisible ? 1 : 0) | (keyframe ? 2 : 0));
			packet[1] = (byte)codec;
			payload.AsSpan(prefix, frameLength).CopyTo(packet.AsSpan(2));
			hub.Publish(packet);

			frameCount++;
			bytesSinceReport += frameLength;

			long now = Environment.TickCount64;
			if (now - lastReport >= 1000)
			{
				long droppedNow = hub.Dropped;
				long droppedThisSecond = droppedNow - lastDropped;
				lastDropped = droppedNow;
				Log.Info("stream", $"{frameCount} fps | monitor {monitor} | {width}x{height} | {codec} {frameLength / 1024} KB/frame | {bytesSinceReport / 1024} KB/s | {droppedThisSecond} dropped/s | queue {hub.Queued}");
				frameCount = 0;
				bytesSinceReport = 0;
				lastReport = now;
			}
		}

		return null;
	}
}
