using System.Runtime.CompilerServices;
using System.Threading.Channels;
using DeskLink.Core.Capture;

namespace DeskLink.Viewer;

/// <summary>
/// Latest-frame hub between the host receiver and browser WebSocket sender.
/// JPEG frames can be replaced freely. H.264 must stay in decode order, so once
/// a delta frame is dropped all following deltas are skipped until the next keyframe.
/// </summary>
sealed class FrameHub
{
	private readonly Lock _lock = new();
	private readonly Channel<byte> _signal = Channel.CreateBounded<byte>(new BoundedChannelOptions(1)
	{
		FullMode = BoundedChannelFullMode.DropWrite,
		SingleReader = true,
		SingleWriter = false,
	});

	private byte[]? _pending;
	private bool _waitingForKeyframe;
	private bool _completed;
	private long _dropped;

	public long Dropped => Interlocked.Read(ref _dropped);

	public void Publish(byte[] packet)
	{
		bool isH264 = packet.Length > 1 && packet[1] == (byte)FrameCodec.H264;
		bool isKeyframe = packet.Length > 0 && (packet[0] & 2) != 0;

		lock (_lock)
		{
			if (_completed)
				return;

			if (isH264)
			{
				if (_waitingForKeyframe)
				{
					if (!isKeyframe)
					{
						Interlocked.Increment(ref _dropped);
						return;
					}

					_waitingForKeyframe = false;
				}

				if (_pending is not null)
				{
					Interlocked.Increment(ref _dropped);
					_pending = null;

					if (!isKeyframe)
					{
						_waitingForKeyframe = true;
						return;
					}
				}

				_pending = packet;
			}
			else
			{
				if (_pending is not null)
					Interlocked.Increment(ref _dropped);

				_pending = packet;
				_waitingForKeyframe = false;
			}
		}

		_signal.Writer.TryWrite(0);
	}

	public void Complete()
	{
		lock (_lock)
			_completed = true;

		_signal.Writer.TryComplete();
	}

	public async IAsyncEnumerable<byte[]> ReadAllAsync([EnumeratorCancellation] CancellationToken ct)
	{
		while (!ct.IsCancellationRequested)
		{
			byte[]? frame;
			lock (_lock)
			{
				frame = _pending;
				_pending = null;
			}

			if (frame is not null)
			{
				while (_signal.Reader.TryRead(out _)) { }
				yield return frame;
				continue;
			}

			bool hasSignal;
			try
			{
				hasSignal = await _signal.Reader.WaitToReadAsync(ct);
			}
			catch (OperationCanceledException)
			{
				yield break;
			}

			if (!hasSignal)
				yield break;

			while (_signal.Reader.TryRead(out _)) { }
		}
	}
}
