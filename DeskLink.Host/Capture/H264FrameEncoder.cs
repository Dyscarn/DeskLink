using System.Buffers.Binary;
using System.Runtime.InteropServices;
using DeskLink.Core;
using DeskLink.Core.Capture;
using SharpGen.Runtime;
using Vortice.MediaFoundation;

namespace DeskLink.Host.Capture;

/// <summary>
/// Encodes captured frames as H.264 Annex B using a Media Foundation encoder MFT.
/// Currently prefers synchronous (software) MFTs because async hardware MFTs need an
/// event-driven pipeline that is not implemented here.
/// </summary>
public sealed partial class H264FrameEncoder : IFrameEncoder
{
	private const uint MFT_ENUM_FLAG_SYNCMFT = 0x00000001;
	private const uint MFT_ENUM_FLAG_SORTANDFILTER = 0x00000040;
	private const int MF_E_BUFFERTOOSMALL = unchecked((int)0xC00D36B1);

	private static readonly Guid ICodecApiIid = new("901db4c7-31ce-41a2-85dc-8fa0bf41b8da");

	private const string MicrosoftH264EncoderClsid = "6CA50344-051A-4DED-9779-A43305165E35";

	[LibraryImport("ole32.dll")]
	private static partial int CoInitializeEx(IntPtr pvReserved, uint dwCoInit);

	[LibraryImport("ole32.dll")]
	private static partial void CoUninitialize();

	[LibraryImport("ole32.dll")]
	private static partial int CoCreateInstance(
		ref Guid rclsid,
		IntPtr pUnkOuter,
		uint dwClsContext,
		ref Guid riid,
		out IntPtr ppv);

	private readonly int _fps;
	private readonly int _bitrateKbps;
	private bool _disposed;
	private bool _mfStarted;

	private IMFTransform? _transform;
	private CodecApi? _codecApi;
	private int _width;
	private int _height;
	private bool _providesSamples;
	private int _outputBufferSize;
	private long _timestamp;
	private int _framesSinceKeyframe;
	private bool _needsKeyframe = true;
	private byte[] _sequenceHeader = [];
	private byte[]? _bgra;
	private byte[]? _nv12;
	private long _lastInputTime;
	private long _lastLagLogTicks;

	public FrameCodec Codec => FrameCodec.H264;

	public H264FrameEncoder(double fps, int bitrateKbps)
	{
		_fps = Math.Max(1, (int)Math.Round(fps));
		_bitrateKbps = bitrateKbps;
		MediaFactory.MFStartup(false).CheckError();
		_mfStarted = true;
	}

	public void Encode(CapturedFrame frame, bool forceKeyframe, List<EncodedFrame> output)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);

		if ((frame.Width & 1) != 0 || (frame.Height & 1) != 0)
			throw new NotSupportedException("H.264 encoding requires even frame dimensions.");

		if (_transform is null || _width != frame.Width || _height != frame.Height)
			Configure(frame.Width, frame.Height);

		int rowBytes = frame.Width * 4;
		int bgraSize = rowBytes * frame.Height;
		if (_bgra is null || _bgra.Length != bgraSize)
			_bgra = new byte[bgraSize];

		if (frame.Stride == rowBytes)
			Buffer.BlockCopy(frame.BgraPixels, 0, _bgra, 0, bgraSize);
		else
			for (int y = 0; y < frame.Height; y++)
				Buffer.BlockCopy(frame.BgraPixels, y * frame.Stride, _bgra, y * rowBytes, rowBytes);

		if (frame.Cursor is { Visible: true } cursor)
			CursorCompositor.Draw(_bgra, frame.Width, frame.Height, rowBytes, cursor);

		int nv12Size = frame.Width * frame.Height * 3 / 2;
		if (_nv12 is null || _nv12.Length != nv12Size)
			_nv12 = new byte[nv12Size];

		ConvertBgraToNv12(_bgra, _nv12, frame.Width, frame.Height);

		bool sendKeyframe = forceKeyframe || _needsKeyframe || _framesSinceKeyframe >= _fps;
		if (sendKeyframe)
		{
			_codecApi?.SetUInt32(CodecApi.AVEncVideoForceKeyFrame, 1);
			_needsKeyframe = false;
			_framesSinceKeyframe = 0;
		}

		_framesSinceKeyframe++;
		SubmitSample();
		DrainOutput(output);

		if (_sequenceHeader.Length == 0)
			RefreshSequenceHeader();
	}

	private static IMFTransform? TryCreateMicrosoftH264Encoder()
	{
		Guid clsid = new(MicrosoftH264EncoderClsid);
		Guid iid = typeof(IMFTransform).GUID;
		const uint CLSCTX_INPROC_SERVER = 1;

		int initHr = CoInitializeEx(IntPtr.Zero, 0); // COINIT_MULTITHREADED
		bool shouldUninit = initHr >= 0;

		try
		{
			int hr = CoCreateInstance(ref clsid, IntPtr.Zero, CLSCTX_INPROC_SERVER, ref iid, out IntPtr ptr);
			if (hr < 0 || ptr == IntPtr.Zero)
				return null;

			return new IMFTransform(ptr);
		}
		finally
		{
			if (shouldUninit)
				CoUninitialize();
		}
	}

	private void Configure(int width, int height)
	{
		ReleaseTransform();

		uint bitrateKbps = _bitrateKbps > 0
			? (uint)_bitrateKbps
			: (uint)Math.Clamp((long)width * height * _fps / 12000, 2_000, 30_000);
		uint bitrateBps = bitrateKbps * 1000;

		// Prefer the inbox Microsoft software encoder first. It is synchronous and
		// exposes ICodecAPI, so we can actually enable low-latency encoding.
		IMFTransform? software = TryCreateMicrosoftH264Encoder();
		if (software is not null)
		{
			if (TryConfigureTransform(software, "Microsoft H.264 Video Encoder MFT", width, height, bitrateBps, bitrateKbps))
				return;

			software.Dispose();
		}

		RegisterTypeInfo inputInfo = new()
		{
			GuidMajorType = MediaTypeGuids.Video,
			GuidSubtype = VideoFormatGuids.NV12,
		};
		RegisterTypeInfo outputInfo = new()
		{
			GuidMajorType = MediaTypeGuids.Video,
			GuidSubtype = VideoFormatGuids.H264,
		};

		IMFActivateCollection activates = MediaFactory.MFTEnumEx(
			TransformCategoryGuids.VideoEncoder,
			MFT_ENUM_FLAG_SYNCMFT | MFT_ENUM_FLAG_SORTANDFILTER,
			inputInfo,
			outputInfo
		);

		try
		{
			foreach (IMFActivate activate in activates)
			{
				string name = "unknown";
				IMFTransform? transform = null;

				try
				{
					name = activate.FriendlyName;
					try
					{
						Guid clsid = activate.GetGUID(TransformAttributeKeys.MftTransformClsidAttribute);
						name = string.IsNullOrEmpty(name) ? clsid.ToString() : $"{name} ({clsid})";
					}
					catch
					{
						if (string.IsNullOrEmpty(name))
							name = "(unknown MFT)";
					}

					transform = activate.ActivateObject<IMFTransform>();
					if (TryConfigureTransform(transform, name, width, height, bitrateBps, bitrateKbps))
						return;

					transform.Dispose();
				}
				catch (Exception ex)
				{
					transform?.Dispose();
					Util.WriteLineVerbose($"[encode] Skipping MFT '{name}': {ex.Message}");
				}
				finally
				{
					activate.Dispose();
				}
			}
		}
		finally
		{
			activates.Dispose();
		}

		throw new InvalidOperationException("No usable Media Foundation H.264 encoder was found.");
	}

	private bool TryConfigureTransform(
		IMFTransform transform,
		string name,
		int width,
		int height,
		uint bitrateBps,
		uint bitrateKbps)
	{
		CodecApi? codecApi = null;

		try
		{
			IntPtr codecPtr = transform.QueryInterfaceOrNull(ICodecApiIid);
			if (codecPtr != IntPtr.Zero)
				codecApi = new CodecApi(codecPtr);

			// Must be set before SetOutputType: the Microsoft encoder configures
			// its threading mode (slice vs multi-frame) during type negotiation.
			codecApi?.SetUInt32(CodecApi.AVEncCommonRateControlMode, CodecApi.RateControlCbr);
			codecApi?.SetUInt32(CodecApi.AVEncCommonMeanBitRate, bitrateBps);
			codecApi?.SetBool(CodecApi.AVLowLatencyMode, true);
			codecApi?.SetUInt32(CodecApi.AVEncMPVDefaultBPictureCount, 0);
			codecApi?.SetUInt32(CodecApi.AVEncMPVGOPSize, (uint)_fps);
			codecApi?.SetUInt32(CodecApi.AVEncVideoMaxNumRefFrame, 1);

			using IMFMediaType outputType = CreateOutputType(width, height, bitrateBps);
			using IMFMediaType inputType = CreateInputType(width, height);

			transform.SetOutputType(0, outputType, 0);
			transform.SetInputType(0, inputType, 0);

			if (codecApi is not null)
				Log.Info("encode", $"ICodecAPI low-latency: supported={codecApi.IsSupported(CodecApi.AVLowLatencyMode)}, modifiable={codecApi.IsModifiable(CodecApi.AVLowLatencyMode)}, value={codecApi.GetBool(CodecApi.AVLowLatencyMode)}");

			OutputStreamInfo info = transform.GetOutputStreamInfo(0);

			transform.ProcessMessage(TMessageType.MessageNotifyBeginStreaming, UIntPtr.Zero);
			transform.ProcessMessage(TMessageType.MessageNotifyStartOfStream, UIntPtr.Zero);

			_transform = transform;
			_codecApi = codecApi;
			_width = width;
			_height = height;
			_providesSamples = (info.Flags & (int)OutputStreamInfoFlags.OutputStreamProvidesSamples) != 0;
			_outputBufferSize = Math.Max(info.Size, Math.Max(width * height * 2, 1024 * 1024));
			_sequenceHeader = [];
			_needsKeyframe = true;
			_framesSinceKeyframe = 0;
			_lastLagLogTicks = 0;
			codecApi = null;

			RefreshSequenceHeader();
			Log.Info("encode", $"H.264 encoder: {name}, {width}x{height}, {bitrateKbps} kbps, ICodecAPI={(_codecApi is not null ? "yes" : "NO")}");
			return true;
		}
		catch (Exception ex)
		{
			codecApi?.Dispose();
			Util.WriteLineVerbose($"[encode] Skipping MFT '{name}': {ex.Message}");
			return false;
		}
	}

	private IMFMediaType CreateInputType(int width, int height)
	{
		IMFMediaType type = MediaFactory.MFCreateMediaType();
		try
		{
			type.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video).CheckError();
			type.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.NV12).CheckError();
			MediaFactory.MFSetAttributeSize(type, MediaTypeAttributeKeys.FrameSize, (uint)width, (uint)height).CheckError();
			MediaFactory.MFSetAttributeRatio(type, MediaTypeAttributeKeys.FrameRate, (uint)_fps, 1).CheckError();
			MediaFactory.MFSetAttributeRatio(type, MediaTypeAttributeKeys.PixelAspectRatio, 1, 1).CheckError();
			type.Set(MediaTypeAttributeKeys.InterlaceMode, (uint)VideoInterlaceMode.Progressive).CheckError();
			return type;
		}
		catch
		{
			type.Dispose();
			throw;
		}
	}

	private IMFMediaType CreateOutputType(int width, int height, uint bitrateBps)
	{
		IMFMediaType type = MediaFactory.MFCreateMediaType();
		try
		{
			type.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video).CheckError();
			type.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.H264).CheckError();
			type.Set(MediaTypeAttributeKeys.AvgBitrate, bitrateBps).CheckError();
			MediaFactory.MFSetAttributeSize(type, MediaTypeAttributeKeys.FrameSize, (uint)width, (uint)height).CheckError();
			MediaFactory.MFSetAttributeRatio(type, MediaTypeAttributeKeys.FrameRate, (uint)_fps, 1).CheckError();
			MediaFactory.MFSetAttributeRatio(type, MediaTypeAttributeKeys.PixelAspectRatio, 1, 1).CheckError();
			type.Set(MediaTypeAttributeKeys.InterlaceMode, (uint)VideoInterlaceMode.Progressive).CheckError();
			type.Set(MediaTypeAttributeKeys.Mpeg2Profile, 77u); // Main profile
			return type;
		}
		catch
		{
			type.Dispose();
			throw;
		}
	}

	private void SubmitSample()
	{
		byte[] nv12 = _nv12!;
		using IMFMediaBuffer buffer = MediaFactory.MFCreateMemoryBuffer(nv12.Length);
		buffer.Lock(out IntPtr ptr, out _, out _);
		try
		{
			Marshal.Copy(nv12, 0, ptr, nv12.Length);
		}
		finally
		{
			buffer.Unlock();
		}
		buffer.CurrentLength = nv12.Length;

		using IMFSample sample = MediaFactory.MFCreateSample();
		sample.AddBuffer(buffer);
		sample.SampleTime = _timestamp;
		sample.SampleDuration = 10_000_000L / _fps;
		_transform!.ProcessInput(0, sample, 0);
		_lastInputTime = sample.SampleTime;
		_timestamp += sample.SampleDuration;
	}

	private void DrainOutput(List<EncodedFrame> output)
	{
		IMFTransform transform = _transform!;

		while (true)
		{
			IMFSample? ourSample = null;
			if (!_providesSamples)
			{
				using IMFMediaBuffer buffer = MediaFactory.MFCreateMemoryBuffer(_outputBufferSize);
				ourSample = MediaFactory.MFCreateSample();
				ourSample.AddBuffer(buffer);
			}

			IMFSample? producedSample = null;
			try
			{
				OutputDataBuffer data = new() { StreamID = 0, Sample = ourSample };
				Result result = transform.ProcessOutput(ProcessOutputFlags.None, 1, ref data, out _);

				if (_providesSamples)
					producedSample = data.Sample;

				if (result == ResultCode.TransformNeedMoreInput)
					break;

				if (result == (Result)MF_E_BUFFERTOOSMALL)
					throw new InvalidOperationException("H.264 output buffer was too small.");

				result.CheckError();

				if (!_providesSamples)
					producedSample = ourSample;

				if (producedSample is null)
					continue;

				byte[] bytes = ReadSample(producedSample);
				if (bytes.Length > 0)
				{
					ReportLag(producedSample.SampleTime, bytes.Length);
					ProcessOutputBytes(bytes, output);
				}
			}
			finally
			{
				if (_providesSamples)
					producedSample?.Dispose();
				else
					ourSample?.Dispose();
			}
		}
	}

	private static byte[] ReadSample(IMFSample sample)
	{
		int length = sample.TotalLength;
		if (length <= 0)
			return [];

		byte[] data = new byte[length];
		using IMFMediaBuffer buffer = sample.ConvertToContiguousBuffer();
		buffer.Lock(out IntPtr ptr, out _, out _);
		try
		{
			Marshal.Copy(ptr, data, 0, length);
		}
		finally
		{
			buffer.Unlock();
		}
		return data;
	}

	private void ReportLag(long outputSampleTime, int byteCount)
	{
		long sampleDuration = 10_000_000L / _fps;
		long lagFrames = (_lastInputTime - outputSampleTime) / sampleDuration;
		long now = Environment.TickCount64;
		if (now - _lastLagLogTicks < 1000)
			return;

		_lastLagLogTicks = now;
		Log.Info("encode", $"H.264 encoder output lag: {lagFrames} frame(s) = {lagFrames * 1000.0 / _fps:0} ms ({byteCount / 1024} KB)");
	}

	private void ProcessOutputBytes(byte[] raw, List<EncodedFrame> output)
	{
		byte[] annexB = NormalizeAnnexB(raw);
		List<NalUnit> nals = ParseNals(annexB);

		bool hasIdr = false, hasSps = false, hasPps = false;
		foreach (NalUnit nal in nals)
		{
			if (nal.Type == 5) hasIdr = true;
			else if (nal.Type == 7) hasSps = true;
			else if (nal.Type == 8) hasPps = true;
		}

		if (hasSps && hasPps)
			_sequenceHeader = ExtractParameterSets(annexB, nals);

		if (hasIdr && !(hasSps && hasPps) && _sequenceHeader.Length > 0)
		{
			byte[] combined = new byte[_sequenceHeader.Length + annexB.Length];
			Buffer.BlockCopy(_sequenceHeader, 0, combined, 0, _sequenceHeader.Length);
			Buffer.BlockCopy(annexB, 0, combined, _sequenceHeader.Length, annexB.Length);
			annexB = combined;
		}

		output.Add(new EncodedFrame(annexB, FrameCodec.H264, hasIdr));
		if (hasIdr)
			_framesSinceKeyframe = 0;
	}

	private void RefreshSequenceHeader()
	{
		if (_transform is null)
			return;

		try
		{
			using IMFMediaType current = _transform.GetOutputCurrentType(0);
			byte[]? blob = TryGetBlob(current, MediaTypeAttributeKeys.MpegSequenceHeader);
			if (blob is { Length: > 0 })
			{
				byte[] parameterSets = ExtractParameterSets(NormalizeAnnexB(blob));
				if (parameterSets.Length > 0)
					_sequenceHeader = parameterSets;
			}
		}
		catch
		{
			// the encoder may not expose the sequence header until after the first frame
		}
	}

	private static byte[]? TryGetBlob(IMFAttributes attributes, Guid key)
	{
		try
		{
			uint size = attributes.GetBlobSize(key);
			return size > 0 ? attributes.GetBlob(key) : null;
		}
		catch
		{
			return null;
		}
	}

	private static byte[] NormalizeAnnexB(byte[] data)
	{
		if (HasStartCode(data))
			return data;

		// some MFTs or sequence-header blobs use 4-byte length-prefixed NAL units (AVCC)
		using MemoryStream ms = new();
		int pos = 0;
		bool any = false;
		while (pos + 4 <= data.Length)
		{
			int length = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(pos, 4));
			if (length <= 0 || pos + 4 + length > data.Length)
				return data;

			ms.Write([0, 0, 0, 1]);
			ms.Write(data, pos + 4, length);
			pos += 4 + length;
			any = true;
		}

		return any && pos == data.Length ? ms.ToArray() : data;
	}

	private static bool HasStartCode(byte[] data)
	{
		if (data.Length >= 4 && data[0] == 0 && data[1] == 0 && data[2] == 0 && data[3] == 1)
			return true;

		return data.Length >= 3 && data[0] == 0 && data[1] == 0 && data[2] == 1;
	}

	private readonly record struct NalUnit(int Start, int Length, int Type);

	private static List<NalUnit> ParseNals(byte[] data)
	{
		List<NalUnit> result = [];
		int i = 0;

		while (i + 3 <= data.Length)
		{
			int startCodeLength = 0;
			if (data[i] == 0 && i + 1 < data.Length && data[i + 1] == 0)
			{
				if (i + 2 < data.Length && data[i + 2] == 1)
					startCodeLength = 3;
				else if (i + 3 < data.Length && data[i + 2] == 0 && data[i + 3] == 1)
					startCodeLength = 4;
			}

			if (startCodeLength == 0)
			{
				i++;
				continue;
			}

			int nalStart = i + startCodeLength;
			if (nalStart >= data.Length)
				break;

			int next = nalStart;
			bool found = false;
			while (next + 2 < data.Length)
			{
				if (data[next] == 0 && data[next + 1] == 0)
				{
					if (data[next + 2] == 1)
					{
						found = true;
						break;
					}
					if (next + 3 < data.Length && data[next + 2] == 0 && data[next + 3] == 1)
					{
						found = true;
						break;
					}
				}
				next++;
			}

			int nalEnd = found ? next : data.Length;
			if (nalEnd > nalStart)
				result.Add(new NalUnit(nalStart, nalEnd - nalStart, data[nalStart] & 0x1F));

			if (!found)
				break;

			i = next;
		}

		return result;
	}

	private static byte[] ExtractParameterSets(byte[] annexB, List<NalUnit>? nals = null)
	{
		nals ??= ParseNals(annexB);
		using MemoryStream ms = new();

		foreach (NalUnit nal in nals)
		{
			if (nal.Type is not (7 or 8))
				continue;

			ms.Write([0, 0, 0, 1]);
			ms.Write(annexB, nal.Start, nal.Length);
		}

		return ms.ToArray();
	}

	private static unsafe void ConvertBgraToNv12(byte[] bgra, byte[] nv12, int width, int height)
	{
		fixed (byte* src = bgra)
		fixed (byte* dst = nv12)
		{
			int stride = width * 4;
			byte* yPlane = dst;
			byte* uvPlane = dst + width * height;

			for (int y = 0; y < height; y += 2)
			{
				byte* row0 = src + y * stride;
				byte* row1 = row0 + stride;
				int yRow = y * width;
				int uvRow = (y >> 1) * width;

				for (int x = 0; x < width; x += 2)
				{
					byte* p0 = row0 + x * 4;
					byte* p1 = p0 + 4;
					byte* p2 = row1 + x * 4;
					byte* p3 = p2 + 4;

					int b0 = p0[0], g0 = p0[1], r0 = p0[2];
					int b1 = p1[0], g1 = p1[1], r1 = p1[2];
					int b2 = p2[0], g2 = p2[1], r2 = p2[2];
					int b3 = p3[0], g3 = p3[1], r3 = p3[2];

					// BT.709 limited range (Y 16-235, UV 16-240)
					yPlane[yRow + x] = (byte)(((47 * r0 + 157 * g0 + 16 * b0 + 128) >> 8) + 16);
					yPlane[yRow + x + 1] = (byte)(((47 * r1 + 157 * g1 + 16 * b1 + 128) >> 8) + 16);
					yPlane[yRow + width + x] = (byte)(((47 * r2 + 157 * g2 + 16 * b2 + 128) >> 8) + 16);
					yPlane[yRow + width + x + 1] = (byte)(((47 * r3 + 157 * g3 + 16 * b3 + 128) >> 8) + 16);

					int b = (b0 + b1 + b2 + b3 + 2) >> 2;
					int g = (g0 + g1 + g2 + g3 + 2) >> 2;
					int r = (r0 + r1 + r2 + r3 + 2) >> 2;

					int u = ((-26 * r - 87 * g + 113 * b + 128) >> 8) + 128;
					int v = ((112 * r - 102 * g - 10 * b + 128) >> 8) + 128;

					int uvIndex = uvRow + x;
					uvPlane[uvIndex] = (byte)Math.Clamp(u, 0, 255);
					uvPlane[uvIndex + 1] = (byte)Math.Clamp(v, 0, 255);
				}
			}
		}
	}

	private void ReleaseTransform()
	{
		_codecApi?.Dispose();
		_codecApi = null;
		_transform?.Dispose();
		_transform = null;
	}

	public void Dispose()
	{
		if (_disposed)
			return;
		_disposed = true;

		ReleaseTransform();

		if (_mfStarted)
		{
			MediaFactory.MFShutdown();
			_mfStarted = false;
		}
	}

	internal sealed unsafe class CodecApi(IntPtr ptr) : IDisposable
	{
		public const uint RateControlCbr = 0;
		public const uint RateControlLowDelayVbr = 4;

		public static readonly Guid AVEncCommonRateControlMode = new("1c0608e9-370c-4710-8a58-cb6181c42423");
		public static readonly Guid AVEncCommonMeanBitRate = new("f7222374-2144-4815-b550-a37f8e12ee52");
		public static readonly Guid AVEncCommonLowLatency = new("9d3ecd55-89e8-490a-970a-0c9548d5a56e");
		public static readonly Guid AVLowLatencyMode = new("9c27891a-ed7a-40e1-88e8-b22727a024ee");
		public static readonly Guid AVEncMPVDefaultBPictureCount = new("8d390aac-dc5c-4200-b57f-814d04babab2");
		public static readonly Guid AVEncMPVGOPSize = new("95f31b26-95a4-41aa-9303-246a7fc6eef1");
		public static readonly Guid AVEncVideoMaxNumRefFrame = new("964829ed-94f9-43b4-b74d-ef40944b69a0");
		public static readonly Guid AVEncVideoForceKeyFrame = new("398c1b98-8353-475a-9ef2-8f265d260345");

		private IntPtr _ptr = ptr;

		public void SetUInt32(Guid api, uint value)
		{
			CodecVariant variant = default;
			variant.vt = 19; // VT_UI4
			variant.ulVal = value;
			TrySet(api, &variant);
		}

		public void SetBool(Guid api, bool value)
		{
			CodecVariant variant = default;
			variant.vt = 11; // VT_BOOL
			variant.boolVal = value ? (short)-1 : (short)0;
			TrySet(api, &variant);
		}

		private readonly HashSet<Guid> _reportedFailures = [];

		private void TrySet(Guid api, CodecVariant* variant)
		{
			if (_ptr == IntPtr.Zero)
				return;

			// ICodecAPI : IUnknown; SetValue is vtable slot 9
			void*** vtbl = (void***)_ptr;
			var setValue = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, CodecVariant*, int>)vtbl[0][9];
			int hr = setValue(_ptr, &api, variant);
			if (hr < 0 && _reportedFailures.Add(api))
				Log.Warn("encode", $"ICodecAPI {api} failed: 0x{hr:X8}");
		}

		public bool IsSupported(Guid api)
		{
			if (_ptr == IntPtr.Zero)
				return false;

			// ICodecAPI : IUnknown; IsSupported is vtable slot 3
			void*** vtbl = (void***)_ptr;
			var isSupported = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, int>)vtbl[0][3];
			return isSupported(_ptr, &api) == 0;
		}

		public bool IsModifiable(Guid api)
		{
			if (_ptr == IntPtr.Zero)
				return false;

			// IsModifiable is vtable slot 4
			void*** vtbl = (void***)_ptr;
			var isModifiable = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, int>)vtbl[0][4];
			return isModifiable(_ptr, &api) == 0;
		}

		public bool GetBool(Guid api)
		{
			CodecVariant variant = default;
			int hr = TryGet(api, &variant);
			return hr >= 0 && variant.vt == 11 && variant.boolVal != 0;
		}

		private int TryGet(Guid api, CodecVariant* variant)
		{
			if (_ptr == IntPtr.Zero)
				return -1;

			// ICodecAPI : IUnknown; GetValue is vtable slot 8
			void*** vtbl = (void***)_ptr;
			var getValue = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, CodecVariant*, int>)vtbl[0][8];
			return getValue(_ptr, &api, variant);
		}

		public void Dispose()
		{
			if (_ptr == IntPtr.Zero)
				return;

			// IUnknown::Release is vtable slot 2
			void*** vtbl = (void***)_ptr;
			var release = (delegate* unmanaged[Stdcall]<IntPtr, uint>)vtbl[0][2];
			_ = release(_ptr);
			_ptr = IntPtr.Zero;
		}
	}

	[StructLayout(LayoutKind.Explicit, Size = 24)]
	private struct CodecVariant
	{
		[FieldOffset(0)] public ushort vt;
		[FieldOffset(8)] public uint ulVal;
		[FieldOffset(8)] public short boolVal;
	}
}
