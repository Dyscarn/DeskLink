namespace DeskLink.Host.Capture;

using System.Runtime.InteropServices;
using DeskLink.Core.Capture;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

internal sealed class DxgiScreenCapture : IScreenCapture
{
    private const int WAIT_TIMEOUT = unchecked((int)0x887A0027);
    private const int ACCESS_LOST = unchecked((int)0x887A0026);

    private static readonly FeatureLevel[] FeatureLevels =
    {
        FeatureLevel.Level_11_1, FeatureLevel.Level_11_0,
        FeatureLevel.Level_10_1, FeatureLevel.Level_10_0,
        FeatureLevel.Level_9_3, FeatureLevel.Level_9_2, FeatureLevel.Level_9_1,
    };

    private readonly IDXGIFactory1? _factory;
    private readonly List<OutputSlot> _slots = new();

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

    private void EnumerateOutputs()
    {
        if(_factory is null) return;

        int i = 0;
        for(uint a = 0; ; a++)
        {
            IDXGIAdapter1 adapter;
            _factory.EnumAdapters1(a, out adapter);
            if(adapter is null) break;

            bool used = false;
            for(uint o = 0; ; o++)
            {
                IDXGIOutput output;
                adapter.EnumOutputs(o, out output);
                if(output is null) break;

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

            if(!used) adapter.Dispose();
        }
    }

    private static void EnsureReady(OutputSlot slot)
    {
        if(slot.Duplication is not null) return;

        D3D11.D3D11CreateDevice(
            slot.Adapter,
            DriverType.Unknown,
            DeviceCreationFlags.BgraSupport,
            FeatureLevels,
            out ID3D11Device? device,
            out ID3D11DeviceContext? context
        );

        if(device is null || context is null)
            throw new InvalidOperationException($"D3D11 device creation failed for {slot.Info.DeviceName}");

        slot.Device = device;
        slot.Context = context;
        slot.Duplication = slot.Output1.DuplicateOutput(device);

        if(slot.Duplication.Description.Rotation != ModeRotation.Identity)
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

    public CapturedFrame? CaptureAsync(int monitorIndex, int timeoutMs)
    {
        OutputSlot slot = _slots[monitorIndex];

        try
        {
            EnsureReady(slot);
            return CaptureOnce(slot, monitorIndex, timeoutMs);
        }
        catch(SharpGen.Runtime.SharpGenException ex) when (ex.HResult == ACCESS_LOST)
        {
            Recreate(slot);
            return CaptureOnce(slot, monitorIndex, timeoutMs);
        }
    }

    private static CapturedFrame? CaptureOnce(OutputSlot slot, int monitorIndex, int timeoutMs)
    {
        EnsureReady(slot);
        IDXGIOutputDuplication dup = slot.Duplication!;

        dup.AcquireNextFrame((uint)timeoutMs, out OutduplFrameInfo info, out IDXGIResource? resource);
        
        if(resource is null)
            return null;

        try
        {
            using ID3D11Texture2D desktop = resource.QueryInterface<ID3D11Texture2D>();

            slot.Context!.CopyResource(slot.Staging, desktop);
            
            MappedSubresource map = slot.Context.Map(slot.Staging!, 0, MapMode.Read);
            try
            {
                int stride = slot.Info.Width * 4;
                byte[] pixels = new byte[stride * slot.Info.Height];

                for(int y = 0; y < slot.Info.Height; y++)
                    Marshal.Copy(IntPtr.Add(map.DataPointer, y * (int)map.RowPitch), pixels, y * stride, stride);

                return new CapturedFrame(slot.Info.Width, slot.Info.Height, stride, pixels, monitorIndex);
            }
            finally
            {
                slot.Context.Unmap(slot.Staging!, 0);
            }
        }
        finally
        {
            dup.ReleaseFrame();
        }
    }

    private void Recreate(OutputSlot slot)
    {
        slot.Duplication?.Dispose();
        slot.Duplication = null;
        slot.Staging?.Dispose();
        slot.Staging = null;
        slot.Context?.Dispose();
        slot.Context = null;
        slot.Device?.Dispose();
        slot.Device = null;
    }

    public void Dispose()
    {
        foreach(OutputSlot s in _slots) s.Dispose();
        _factory?.Dispose();
    }
}