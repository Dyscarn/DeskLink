using System.Runtime.CompilerServices;
using System.Threading.Channels;
using DeskLink.Core.Capture;

namespace DeskLink.Viewer;

/// <summary>
/// Buffer between the host receiver and the browser WebSocket sender.
/// JPEG keeps only the latest frame. H.264 keeps frames in decode order so
/// delta frames are never sent after a gap.
/// </summary>
sealed class FrameHub
{
	private const int MaxH264Queue = 30;

	private readonly Lock _lock = new();
	private readonly Channel<byte> _signal = Channel.CreateBounded<byte>(new BoundedChannelOptions(1)
	{
		FullMode = BoundedChannelFullMode.DropWrite,
		SingleReader = true,
		SingleWriter = false,
	});

	private readonly Queue<byte[]> _h264Queue = new();
	private byte[]? _pendingJpeg;
	private bool _waitingForKeyframe;
	private bool _completed;
	private long _dropped;

	public long Dropped => Interlocked.Read(ref _dropped);
	public int Queued
	{
		get
		{
			lock (_lock)
				return _h264Queue.Count + (_pendingJpeg is not null ? 1 : 0);
		}
	}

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
				if (isKeyframe)
				{
					_waitingForKeyframe = false;
				}
				else if (_waitingForKeyframe)
				{
					Interlocked.Increment(ref _dropped);
					return;
				}

				if (_h264Queue.Count >= MaxH264Queue)
				{
					// Discard the whole backlog; continuing after dropping a delta
					// frame would corrupt the rest of the GOP.
					Interlocked.Add(ref _dropped, _h264Queue.Count);
					_h264Queue.Clear();

					if (!isKeyframe)
					{
						Interlocked.Increment(ref _dropped);
						_waitingForKeyframe = true;
						return;
					}
				}

				_h264Queue.Enqueue(packet);
			}
			else
			{
				if (_h264Queue.Count > 0)
				{
					Interlocked.Add(ref _dropped, _h264Queue.Count);
					_h264Queue.Clear();
				}

				if (_pendingJpeg is not null)
					Interlocked.Increment(ref _dropped);

				_pendingJpeg = packet;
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
				if (_pendingJpeg is not null)
				{
					frame = _pendingJpeg;
					_pendingJpeg = null;
				}
				else if (_h264Queue.Count > 0)
				{
					frame = _h264Queue.Dequeue();
				}
				else
				{
					frame = null;
				}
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
