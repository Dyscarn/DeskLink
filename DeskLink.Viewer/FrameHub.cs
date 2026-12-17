using System.Threading.Channels;

namespace DeskLink.Viewer;

sealed class FrameHub
{
	private readonly Channel<byte[]> _channel = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(1)
	{
		FullMode = BoundedChannelFullMode.DropOldest,
		SingleReader = false,
		SingleWriter = true,
	});
	
	public ChannelWriter<byte[]> Writer => _channel.Writer;
	public ChannelReader<byte[]> Reader => _channel.Reader;
}
