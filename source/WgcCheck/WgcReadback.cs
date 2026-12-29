using System.Diagnostics;
using System.Runtime.InteropServices;

namespace MesetaOverlayProbe;

internal enum CaptureMethod { Verify, Regions }
internal readonly record struct FrameMetadata(long Generation,long Sequence,long Monotonic100ns,long CaptureUtcTicks,long ReadUtcTicks,bool WgcTime);
internal delegate void RegionConsumer(FrameMetadata metadata, CaptureRegion gauge, ReadOnlySpan<byte> gaugePixels,
    CaptureRegion notice, ReadOnlySpan<byte> noticePixels);

internal readonly record struct CaptureSample(bool Matches, bool HasColor);

internal sealed unsafe class WgcReadback : IDisposable
{
    private const uint Bgra8 = 87;
    private const uint Staging = 3;
    private const uint CpuRead = 0x20000;
    private const uint MapRead = 1;
    private const int FrameBuffers = 2;
    private static readonly Guid ItemInterop = new("3628e81b-3cac-4c60-b7f4-23ce0e0c3356");
    private static readonly Guid Item = new("79c3f95b-31f7-4ec2-a464-632ef5d30760");
    private static readonly Guid PoolStatics2 = new("589b103f-6bbc-5df5-a991-02e28b3b66d5");
    private static readonly Guid DxgiDevice = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
    private static readonly Guid Direct3DDevice = new("a37624ab-8d5f-4650-9d3e-9eae3d9bc670");
    private static readonly Guid DxgiInterfaceAccess = new("a9b3d012-3df2-4ee3-b8d1-8695f457d3c1");
    private static readonly Guid Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
    private static readonly Guid Closable = new("30d5a829-7fa4-4026-83bb-d75bae4ea99e");

    private bool initialized;
    private nint item;
    private nint device;
    private nint context;
    private nint winDevice;
    private nint pool;
    private nint session;
    private FrameSize size;
    private static long nextGeneration;
    private long sequence;
    private long generation = Interlocked.Increment(ref nextGeneration);
    private long lastAccepted;
    internal void Resume(){
        // Discard the pre-resume queue, including frames without source times.
        minQpc=Stopwatch.GetTimestamp();
        PollSize();
    }
    private long minQpc = Stopwatch.GetTimestamp();
    private CaptureRegion[] allocated = [];
    internal long Generation => generation;
    private CaptureClosedHandler? closedHandler;
    private long closedToken;
    private ReadbackBuffer? full;
    private readonly ReadbackBuffer?[] regions = new ReadbackBuffer?[2];
    private readonly byte[]?[] cpuCrops = new byte[]?[2];

    internal int Width => size.Width;
    internal int Height => size.Height;
    internal bool HasClosedNotification => closedHandler is not null;

    internal WgcReadback(nint hwnd)
    {
        try
        {
            Check(RoInitialize(1), "RoInitialize");
            initialized = true;

            nint factory = Activate("Windows.Graphics.Capture.GraphicsCaptureItem", ItemInterop);
            try
            {
                Guid iid = Item;
                nint result = 0;
                Check(((delegate* unmanaged[Stdcall]<nint, nint, Guid*, nint*, int>)Slot(factory, 3))
                    (factory, hwnd, &iid, &result), "CreateForWindow");
                item = result;
            }
            finally
            {
                Release(factory);
            }

            FrameSize initial = default;
            Check(((delegate* unmanaged[Stdcall]<nint, FrameSize*, int>)Slot(item, 7))
                (item, &initial), "GraphicsCaptureItem.Size");
            ValidateSize(initial);
            size = initial;
            RegisterClosedNotification();

            Check(D3D11CreateDevice(0, 1, 0, 0x20, 0, 0, 7, out device, 0, out context), "D3D11CreateDevice");
            nint dxgi = Query(device, DxgiDevice);
            try
            {
                Check(CreateDirect3D11DeviceFromDXGIDevice(dxgi, out nint inspectable), "CreateDirect3D11DeviceFromDXGIDevice");
                try
                {
                    winDevice = Query(inspectable, Direct3DDevice);
                }
                finally
                {
                    Release(inspectable);
                }
            }
            finally
            {
                Release(dxgi);
            }

            factory = Activate("Windows.Graphics.Capture.Direct3D11CaptureFramePool", PoolStatics2);
            try
            {
                nint result = 0;
                Check(((delegate* unmanaged[Stdcall]<nint, nint, uint, int, FrameSize, nint*, int>)Slot(factory, 6))
                    (factory, winDevice, Bgra8, FrameBuffers, size, &result), "CreateFreeThreaded");
                pool = result;
            }
            finally
            {
                Release(factory);
            }

            nint captureSession = 0;
            Check(((delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)Slot(pool, 10))
                (pool, item, &captureSession), "CreateCaptureSession");
            session = captureSession;
            Check(((delegate* unmanaged[Stdcall]<nint, int>)Slot(session, 6))(session), "StartCapture");
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal void PollSize() => ReadFrame(CaptureMethod.Regions, [], null);
    internal CaptureSample? TryRead(CaptureMethod method, CaptureRegion[] requested, RegionConsumer consume)
        => ReadFrame(method, requested, consume);

    private CaptureSample? ReadFrame(CaptureMethod method, CaptureRegion[] requested, RegionConsumer? consume)
    {
        if (closedHandler?.WasClosed == true)
            throw new InvalidOperationException("Windows Graphics Captureが対象の終了を通知しました。");

        nint frame = 0;
        try
        {
            // Drain only the buffered frames so a faster source cannot starve a timed sample.
            for (int index = 0; index < FrameBuffers; index++)
            {
                nint next = 0;
                Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(pool, 7))
                    (pool, &next), "TryGetNextFrame");
                if (next == 0)
                    break;
                Close(frame);
                frame = next;
            }

            if (frame == 0)
                return null;

            FrameSize content = default;
            Check(((delegate* unmanaged[Stdcall]<nint, FrameSize*, int>)Slot(frame, 8))
                (frame, &content), "Direct3D11CaptureFrame.ContentSize");
            if (!content.Equals(size))
            {
                ValidateSize(content);
                Close(frame);
                frame = 0;
                Check(((delegate* unmanaged[Stdcall]<nint, nint, uint, int, FrameSize, int>)Slot(pool, 6))
                    (pool, winDevice, Bgra8, FrameBuffers, content), "FramePool.Recreate");
                FreeBuffers();
                generation = Interlocked.Increment(ref nextGeneration);
                minQpc = Stopwatch.GetTimestamp();
                sequence = 0;
                size = content;
                return null;
            }

            if (consume is null) return null;
            foreach (CaptureRegion region in requested)
            {
                if (!region.Fits(size.Width, size.Height))
                    throw new InvalidOperationException($"領域 {region.X},{region.Y},{region.Width},{region.Height} が "
                        + $"WGC画像 {size.Width}×{size.Height} の範囲外です。");
            }

            nint surface = 0;
            Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(frame, 6))(frame, &surface), "Frame.Surface");
            try
            {
                nint access = Query(surface, DxgiInterfaceAccess);
                try
                {
                    Guid iid = Texture2D;
                    nint texture = 0;
                    Check(((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Slot(access, 3))
                        (access, &iid, &texture), "GetInterface(Texture2D)");
                    try
                    {
                        long sourceTime = 0;
                        bool validTime = ((delegate* unmanaged[Stdcall]<nint, long*, int>)Slot(frame, 7))(frame, &sourceTime) >= 0;
                        long readTick = Stopwatch.GetTimestamp();
                        long utc = DateTime.UtcNow.Ticks;
                        long qpc = (long)((Int128)readTick * 10_000_000 / Stopwatch.Frequency);
                        bool usable=validTime && sourceTime>0;
                        long creation = (long)((Int128)minQpc * 10_000_000 / Stopwatch.Frequency);
                        if (Meseta.Measurement.FrameTime.Select(validTime,sourceTime,qpc,creation,lastAccepted) is not long accepted)return null;
                        lastAccepted=accepted;
                        if (!requested.AsSpan().SequenceEqual(allocated))
                        {
                            FreeBuffers();
                            allocated = requested.ToArray();
                        }
                        CaptureSample result = ReadTexture(texture, method, requested);
                        var metadata = new FrameMetadata(generation, ++sequence, accepted,
                            usable ? utc - (qpc - sourceTime) : utc, utc, usable);
                        consume(metadata, requested[0], regions[0]!.Pixels, requested[1], regions[1]!.Pixels);
                        return result;
                    }
                    finally
                    {
                        Release(texture);
                    }
                }
                finally
                {
                    Release(access);
                }
            }
            finally
            {
                Release(surface);
            }
        }
        finally
        {
            Close(frame);
        }
    }

    private CaptureSample ReadTexture(nint texture, CaptureMethod method, CaptureRegion[] requested)
    {
        TextureDescription desc = default;
        ((delegate* unmanaged[Stdcall]<nint, TextureDescription*, void>)Slot(texture, 10))(texture, &desc);
        if (desc.Format != Bgra8 || desc.Width < size.Width || desc.Height < size.Height
            || desc.MipLevels != 1 || desc.ArraySize != 1 || desc.SampleCount != 1)
            throw new InvalidOperationException($"WGCテクスチャ形式が検証条件と異なります ({desc.Width}×{desc.Height}, DXGI {desc.Format})。");

        var whole = new CaptureRegion(0, 0, size.Width, size.Height);
        if (method != CaptureMethod.Regions && full is null)
            full = Allocate(whole);
        for (int index = 0; index < requested.Length; index++)
        {
            regions[index] ??= Allocate(requested[index]);
            if (method != CaptureMethod.Regions)
                cpuCrops[index] ??= new byte[requested[index].Bytes];
        }

        if (method != CaptureMethod.Regions)
        {
            if (desc.Width == size.Width && desc.Height == size.Height)
                ((delegate* unmanaged[Stdcall]<nint, nint, nint, void>)Slot(context, 47))(context, full!.Texture, texture);
            else
                CopyRegion(texture, full!, whole);
            ReadMapped(full!, whole);
            for (int index = 0; index < requested.Length; index++)
                CapturePixels.CropRgba(full!.Pixels, size.Width, requested[index], cpuCrops[index]);
        }
        {
            // Submit all copies before mapping so the first Map can wait for the queued work together.
            for (int index = 0; index < requested.Length; index++)
                CopyRegion(texture, regions[index]!, requested[index]);
            for (int index = 0; index < requested.Length; index++)
                ReadMapped(regions[index]!, requested[index]);
        }

        bool matches = true;
        bool hasColor = false;
        if (method == CaptureMethod.Verify)
        {
            hasColor = true;
            for (int index = 0; index < requested.Length; index++)
            {
                matches &= regions[index]!.Pixels.AsSpan().SequenceEqual(cpuCrops[index]);
                hasColor &= CapturePixels.HasColor(cpuCrops[index]);
            }
        }

        return new CaptureSample(matches, hasColor);
    }

    private ReadbackBuffer Allocate(CaptureRegion region)
    {
        var buffer = new ReadbackBuffer(region.Bytes);
        var desc = new TextureDescription
        {
            Width = (uint)region.Width, Height = (uint)region.Height,
            MipLevels = 1, ArraySize = 1, Format = Bgra8, SampleCount = 1,
            Usage = Staging, CpuAccessFlags = CpuRead
        };
        nint texture = 0;
        Check(((delegate* unmanaged[Stdcall]<nint, TextureDescription*, nint, nint*, int>)Slot(device, 5))
            (device, &desc, 0, &texture), "CreateTexture2D(staging)");
        buffer.Texture = texture;
        return buffer;
    }

    private void CopyRegion(nint source, ReadbackBuffer destination, CaptureRegion region)
    {
        var box = new TextureBox((uint)region.X, (uint)region.Y, 0,
            (uint)(region.X + region.Width), (uint)(region.Y + region.Height), 1);
        ((delegate* unmanaged[Stdcall]<nint, nint, uint, uint, uint, uint, nint, uint, TextureBox*, void>)Slot(context, 46))
            (context, destination.Texture, 0, 0, 0, 0, source, 0, &box);
    }

    private void ReadMapped(ReadbackBuffer buffer, CaptureRegion region)
    {
        MappedSubresource mapped = default;
        Check(((delegate* unmanaged[Stdcall]<nint, nint, uint, uint, uint, MappedSubresource*, int>)Slot(context, 14))
            (context, buffer.Texture, 0, MapRead, 0, &mapped), "Map(staging)");
        try
        {
            int rowBytes = region.Width * 4;
            if (mapped.Data == null || mapped.RowPitch < rowBytes)
                throw new InvalidOperationException("D3D11のRowPitchまたは画素ポインターが不正です。");

            for (int y = 0; y < region.Height; y++)
            {
                var row = new ReadOnlySpan<byte>(mapped.Data + (nint)y * mapped.RowPitch, rowBytes);
                CapturePixels.ToOpaqueRgba(row, buffer.Pixels.AsSpan(y * rowBytes, rowBytes));
            }
        }
        finally
        {
            ((delegate* unmanaged[Stdcall]<nint, nint, uint, void>)Slot(context, 15))(context, buffer.Texture, 0);
        }
    }

    private static void ValidateSize(FrameSize value)
    {
        if (value.Width is <= 0 or > 16_384 || value.Height is <= 0 or > 16_384
            || (long)value.Width * value.Height > 8_294_400)
            throw new InvalidOperationException($"試作の取得範囲外です ({value.Width}×{value.Height})。対応範囲は最大8,294,400画素です。");
    }

    private void FreeBuffers()
    {
        Release(full?.Texture ?? 0);
        full = null;
        for (int index = 0; index < regions.Length; index++)
        {
            Release(regions[index]?.Texture ?? 0);
            regions[index] = null;
            cpuCrops[index] = null;
        }
        allocated = [];
    }

    public void Dispose()
    {
        if (closedHandler is not null)
        {
            ((delegate* unmanaged[Stdcall]<nint, long, int>)Slot(item, 9))(item, closedToken);
            closedHandler = null;
        }
        Close(session);
        session = 0;
        Close(pool);
        pool = 0;
        FreeBuffers();
        Release(item);
        item = 0;
        Release(winDevice);
        winDevice = 0;
        Release(context);
        context = 0;
        Release(device);
        device = 0;
        if (initialized)
        {
            RoUninitialize();
            initialized = false;
        }
    }

    private void RegisterClosedNotification()
    {
        var handler = new CaptureClosedHandler();
        nint callback = 0;
        try
        {
            callback = Marshal.GetComInterfaceForObject(handler, typeof(ICaptureClosedHandler));
            long token = 0;
            int result = ((delegate* unmanaged[Stdcall]<nint, nint, long*, int>)Slot(item, 8))
                (item, callback, &token);
            if (result >= 0)
            {
                closedHandler = handler;
                closedToken = token;
            }
        }
        catch (Exception error) when (error is ArgumentException or COMException or PlatformNotSupportedException)
        {
            // HWND and process identity checks continue if the runtime cannot marshal the callback.
        }
        finally
        {
            Release(callback);
        }
    }

    private static nint Activate(string name, Guid iid)
    {
        Check(WindowsCreateString(name, (uint)name.Length, out nint text), "WindowsCreateString");
        try
        {
            Check(RoGetActivationFactory(text, in iid, out nint result), $"RoGetActivationFactory({name})");
            return result;
        }
        finally
        {
            WindowsDeleteString(text);
        }
    }

    private static nint Query(nint source, Guid iid)
    {
        Check(Marshal.QueryInterface(source, in iid, out nint result), $"QueryInterface({iid})");
        return result;
    }

    private static void Release(nint source)
    {
        if (source != 0)
            Marshal.Release(source);
    }

    private static void Close(nint source)
    {
        if (source == 0)
            return;
        Guid iid = Closable;
        if (Marshal.QueryInterface(source, in iid, out nint close) >= 0)
        {
            ((delegate* unmanaged[Stdcall]<nint, int>)Slot(close, 6))(close);
            Release(close);
        }
        Release(source);
    }

    // Windows x64 WinRT and D3D11 interface slots, including the inherited IUnknown/IInspectable methods.
    private static nint Slot(nint instance, int index) => (*(nint**)instance)[index];

    private static void Check(int result, string operation)
    {
        if (result < 0)
            throw new COMException($"{operation} に失敗しました (0x{(uint)result:X8})。", result);
    }

    private sealed class ReadbackBuffer(int bytes)
    {
        internal nint Texture;
        internal readonly byte[] Pixels = new byte[bytes];
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct FrameSize(int Width, int Height);

    [StructLayout(LayoutKind.Sequential)]
    private struct TextureDescription
    {
        public uint Width, Height, MipLevels, ArraySize, Format, SampleCount, SampleQuality,
            Usage, BindFlags, CpuAccessFlags, MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct TextureBox(uint Left, uint Top, uint Front, uint Right, uint Bottom, uint Back);

    [StructLayout(LayoutKind.Sequential)]
    private struct MappedSubresource
    {
        public byte* Data;
        public uint RowPitch, DepthPitch;
    }

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int RoInitialize(uint flags);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern void RoUninitialize();

    [DllImport("combase.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int WindowsCreateString(string source, uint length, out nint value);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int WindowsDeleteString(nint value);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int RoGetActivationFactory(nint name, in Guid iid, out nint result);

    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int D3D11CreateDevice(nint adapter, uint driverType, nint software, uint flags,
        nint featureLevels, uint featureLevelCount, uint sdkVersion, out nint device,
        nint chosenFeatureLevel, out nint immediateContext);

    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(nint dxgi, out nint result);
}

[ComVisible(true)]
[Guid("e9c610c0-a68c-5bd9-8021-8589346eeee2")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface ICaptureClosedHandler
{
    [PreserveSig]
    int Invoke(nint sender, nint args);
}

[ComVisible(true)]
[ClassInterface(ClassInterfaceType.None)]
public sealed class CaptureClosedHandler : ICaptureClosedHandler
{
    private volatile bool wasClosed;
    internal bool WasClosed => wasClosed;

    int ICaptureClosedHandler.Invoke(nint sender, nint args)
    {
        wasClosed = true;
        return 0;
    }
}
