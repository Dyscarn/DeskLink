using System.Runtime.InteropServices;
using DeskLink.Core;
using DeskLink.Core.Capture;
using SharpGen.Runtime;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace DeskLink.Host.Capture;

/// <summary>
/// Captures the desktop using DXGI Desktop Duplication.
/// </summary>
/// <remarks>
/// Each monitor owns a separate D3D11 device, duplication object and staging texture, which is a fair amount of state to keep alive. The duplication can be lost at any time, so captures are retried after it is rebuilt.
/// </remarks>
internal sealed class DxgiScreenCapture : IScreenCapture
{
	// dxgi hands us this when the duplication dies: resolution change, driver reset, a fullscreen app, whatever
	private const int ACCESS_LOST = unchecked((int)0x887A0026);

	// try the newest feature level first and fall back, because some gpus are stuck in the past
	private static readonly FeatureLevel[] FeatureLevels =
	{
		FeatureLevel.Level_11_1, FeatureLevel.Level_11_0,
		FeatureLevel.Level_10_1, FeatureLevel.Level_10_0,
		FeatureLevel.Level_9_3, FeatureLevel.Level_9_2, FeatureLevel.Level_9_1,
	};

	private readonly IDXGIFactory1? _factory;
	private readonly List<OutputSlot> _slots = new();

	/// <summary>
	/// Holds the capture state for a single monitor: its D3D11 device, duplication object and staging texture.
	/// </summary>
	private sealed class OutputSlot : IDisposable
	{
		public required MonitorInfo Info;
		public required IDXGIAdapter1 Adapter;
		public required IDXGIOutput Output;
		public required IDXGIOutput1 Output1;
		public ID3D11Device? Device;
		public ID3D11DeviceContext? Context;
		public IDXGIOutputDuplication? Duplication;
		public ID3D11Texture2D? Staging;
		public CapturedFrame? LastFrame;
		public byte[]? CursorPixels;
		public OutduplPointerShapeInfo CursorShape;
		public bool HasCursorShape;
		public int CursorX, CursorY;
		public bool CursorVisible;

		public void Dispose()
		{
			Duplication?.Dispose();
			Staging?.Dispose();
			Context?.Dispose();
			Device?.Dispose();
			Output1.Dispose();
			Output.Dispose();
			Adapter.Dispose();
		}
	}

	public IReadOnlyList<MonitorInfo> Monitors => _slots.Select(s => s.Info).ToList();

	public DxgiScreenCapture()
	{
		DXGI.CreateDXGIFactory1(out _factory);
		EnumerateOutputs();
	}

	// walk every adapter and output, keep only the ones actually attached to the desktop
	private void EnumerateOutputs()
	{
		if (_factory is null) return;

		int i = 0;
		for (uint a = 0; ; a++)
		{
			IDXGIAdapter1 adapter;
			_factory.EnumAdapters1(a, out adapter);
			if (adapter is null) break;

			bool used = false;
			for (uint o = 0; ; o++)
			{
				IDXGIOutput output;
				adapter.EnumOutputs(o, out output);
				if (output is null) break;

				OutputDescription desc = output.Description;
				if (!desc.AttachedToDesktop)
				{
					output.Dispose();
					continue;
				}

				int w = desc.DesktopCoordinates.Right - desc.DesktopCoordinates.Left;
				int h = desc.DesktopCoordinates.Bottom - desc.DesktopCoordinates.Top;

				_slots.Add(new OutputSlot
				{
					Info = new MonitorInfo(
						i++,
						desc.DeviceName,
						desc.DesktopCoordinates.Left,
						desc.DesktopCoordinates.Top,
						w,
						h,
						desc.DesktopCoordinates.Left == 0
							&& desc.DesktopCoordinates.Top == 0),
					Adapter = adapter,
					Output = output,
					Output1 = output.QueryInterface<IDXGIOutput1>(),
				});
				used = true;
			}

			if (!used) adapter.Dispose();
		}
	}

	// set up the d3d device and duplication lazily, no point doing it for monitors nobody looks at
	private static void EnsureReady(OutputSlot slot)
	{
		if (slot.Duplication is not null) return;

		D3D11.D3D11CreateDevice(
			slot.Adapter,
			DriverType.Unknown,
			DeviceCreationFlags.BgraSupport,
			FeatureLevels,
			out ID3D11Device? device,
			out ID3D11DeviceContext? context
		);

		if (device is null || context is null)
			throw new InvalidOperationException($"D3D11 device creation failed for {slot.Info.DeviceName}");

		slot.Device = device;
		slot.Context = context;
		slot.Duplication = slot.Output1.DuplicateOutput(device);

		// rotated monitors are a whole separate headache, not touching that yet
		if (slot.Duplication.Description.Rotation != ModeRotation.Identity)
			throw new NotSupportedException($"Rotation {slot.Duplication.Description.Rotation} is not supported yet.");

		slot.Staging = device.CreateTexture2D(new Texture2DDescription
		{
			Width = (uint)slot.Info.Width,
			Height = (uint)slot.Info.Height,
			MipLevels = 1,
			ArraySize = 1,
			Format = Format.B8G8R8A8_UNorm,
			SampleDescription = { Count = 1, Quality = 0 },
			Usage = ResourceUsage.Staging,
			BindFlags = BindFlags.None,
			CPUAccessFlags = CpuAccessFlags.Read,
			MiscFlags = ResourceOptionFlags.None,
		});
	}

	// grab a frame, and if dxgi lost the duplication, rebuild it and try once more
	public CapturedFrame? CaptureAsync(int monitorIndex, int timeoutMs)
	{
		OutputSlot slot = _slots[monitorIndex];

		try
		{
			EnsureReady(slot);
			return CaptureOnce(slot, monitorIndex, timeoutMs, true);
		}
		catch (SharpGen.Runtime.SharpGenException ex) when (ex.HResult == ACCESS_LOST)
		{
			Recreate(slot);
			return CaptureOnce(slot, monitorIndex, timeoutMs, true);
		}
	}

	private static CapturedFrame? CaptureOnce(OutputSlot slot, int monitorIndex, int timeoutMs, bool retry)
	{
		EnsureReady(slot);
		IDXGIOutputDuplication dup = slot.Duplication!;
		long deadline = Environment.TickCount64 + timeoutMs;

		// keep asking until we get a fresh frame or the clock runs out
		while (true)
		{
			int remaining = (int)(deadline - Environment.TickCount64);
			if (remaining < 0) remaining = 0;

			SharpGen.Runtime.Result result = dup.AcquireNextFrame((uint)remaining, out OutduplFrameInfo info, out IDXGIResource? resource);

			if (result == Vortice.DXGI.ResultCode.WaitTimeout)
				return null;

			if (result == Vortice.DXGI.ResultCode.AccessLost)
			{
				if (!retry) return null;
				Recreate(slot);
				return CaptureOnce(slot, monitorIndex, timeoutMs, false);
			}

			result.CheckError();
			if (resource is null)
				return null;

			try
			{
				bool pointerChanged = false;
				
				if(info.PointerShapeBufferSize > 0)
				{
					CapturePointerShape(dup, info.PointerShapeBufferSize, slot);
					pointerChanged = true;
				}
				
				if(info.LastMouseUpdateTime != 0)
				{
					Int2 pos = info.PointerPosition.Position;
					int x = pos.X, y = pos.Y;
					bool visible = info.PointerPosition.Visible;
					
					if(slot.CursorX != x || slot.CursorY != y || slot.CursorVisible != visible)
					{
						slot.CursorX = x;
						slot.CursorY = y;
						slot.CursorVisible = visible;
						pointerChanged = true;
					}
				}
				
				// no new frame since last time, hand back the old one so the viewer isn't staring at black
				if (info.LastPresentTime == 0 && slot.LastFrame is not null)
				{
					if (pointerChanged)
					{
						slot.LastFrame = slot.LastFrame with { Cursor = BuildCursor(slot) };
						return slot.LastFrame;
					}

					if (Environment.TickCount64 >= deadline)
						return null;

					continue;
				}

				using ID3D11Texture2D desktop = resource.QueryInterface<ID3D11Texture2D>();
				Texture2DDescription dd = desktop.Description;
				Util.WriteLineVerbose($"[capture] {dd.Width}x{dd.Height} {dd.Format} lastPresent={info.LastPresentTime} accum={info.AccumulatedFrames} masked={info.ProtectedContentMaskedOut}");

				// we only know how to deal with bgra, everything else is someone else's problem
				if (dd.Format != Format.B8G8R8A8_UNorm)
				{
					Console.WriteLine($"[capture] unsupported desktop format {dd.Format} {dd.Width}x{dd.Height}");
					return null;
				}

				if (slot.Staging is null ||
				slot.Staging.Description.Width != dd.Width ||
				slot.Staging.Description.Height != dd.Height ||
				slot.Staging.Description.Format != dd.Format)
				{
					slot.Staging?.Dispose();
					slot.Staging = slot.Device!.CreateTexture2D(new Texture2DDescription
					{
						Width = dd.Width,
						Height = dd.Height,
						MipLevels = 1,
						ArraySize = 1,
						Format = dd.Format,
						SampleDescription = { Count = 1, Quality = 0 },
						Usage = ResourceUsage.Staging,
						BindFlags = BindFlags.None,
						CPUAccessFlags = CpuAccessFlags.Read,
						MiscFlags = ResourceOptionFlags.None,
					});
				}

				// the desktop texture lives on the gpu, so copy it into a staging texture we can actually read
				slot.Context!.CopyResource(slot.Staging, desktop);

				MappedSubresource map = slot.Context.Map(slot.Staging!, 0, MapMode.Read);
				try
				{
					int stride = (int)dd.Width * 4;
					byte[] pixels = new byte[stride * (int)dd.Height];
					// copy row by row because the gpu pads each row and our buffer doesn't
					for (int y = 0; y < (int)dd.Height; y++)
						Marshal.Copy(IntPtr.Add(map.DataPointer, y * (int)map.RowPitch), pixels, y * stride, stride);

					CapturedFrame frame = new((int)dd.Width, (int)dd.Height, stride, pixels, monitorIndex, BuildCursor(slot));
					slot.LastFrame = frame;
					return frame;
				}
				finally { slot.Context.Unmap(slot.Staging!, 0); }
			}
			finally
			{
				dup.ReleaseFrame();
			}
		}
	}
	
	private static CursorOverlay? BuildCursor(OutputSlot slot)
	{
		if(!slot.HasCursorShape || slot.CursorPixels is null)
			return null;
		
		int width = (int)slot.CursorShape.Width;
		int height = (int)slot.CursorShape.Height;
		int pitch = (int)slot.CursorShape.Pitch;
		
		if(width <= 0 || height <= 0 || pitch <= 0 || slot.CursorPixels.Length == 0)
			return null;
		
		CursorShapeType? shapeType = slot.CursorShape.Type switch
		{
			(uint)PointerShapeType.Color => CursorShapeType.Color,
			(uint)PointerShapeType.MaskedColor => CursorShapeType.MaskedColor,
			(uint)PointerShapeType.Monochrome => CursorShapeType.Monochrome,
			_ => null,
		};
		
		if(shapeType is null)
			return null;
		
		return new CursorOverlay(
			slot.CursorX,
			slot.CursorY,
			slot.CursorVisible,
			width,
			height,
			pitch,
			shapeType.Value,
			slot.CursorPixels
		);
	}
	
	private static void CapturePointerShape(IDXGIOutputDuplication dup, uint bufferSize, OutputSlot slot)
	{
		uint size = bufferSize;

		while (true)
		{
			IntPtr buffer = Marshal.AllocHGlobal((int)size);
			try
			{
				Result result = dup.GetFramePointerShape(size, buffer, out uint required, out OutduplPointerShapeInfo shapeInfo);
				
				if(result == Vortice.DXGI.ResultCode.MoreData)
				{
					size = required;
					continue;
				}
				
				result.CheckError();
				
				byte[] pixels = new byte[required];
				Marshal.Copy(buffer, pixels, 0, (int)required);
				
				slot.CursorPixels = pixels;
				slot.CursorShape = shapeInfo;
				slot.HasCursorShape = true;
				return;
			}
			finally
			{
				Marshal.FreeHGlobal(buffer);
			}
		}
	}

	// tear everything down so the next capture rebuilds it from scratch
	private static void Recreate(OutputSlot slot)
	{
		slot.Duplication?.Dispose();
		slot.Duplication = null;
		slot.Staging?.Dispose();
		slot.Staging = null;
		slot.LastFrame = null;
		slot.Context?.Dispose();
		slot.Context = null;
		slot.Device?.Dispose();
		slot.Device = null;
	}

	public void Dispose()
	{
		foreach (OutputSlot s in _slots) s.Dispose();
		_factory?.Dispose();
	}
	
	public void ResetMonitor(int monitorIndex)
	{
		Recreate(_slots[monitorIndex]);
	}
}
