using System.Diagnostics;
using System.Runtime.InteropServices;
using Screenshotter.Core;
using SharpGen.Runtime;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace Screenshotter.Recording;

/// <summary>
/// Records a screen region to a video file. Video is captured with DXGI Desktop Duplication on the
/// monitor that contains the region, GPU-cropped to the region, read back as BGRA and piped as raw
/// video to an ffmpeg child process (which encodes/muxes to MP4/GIF/WebM). Frames are paced to a
/// fixed fps - on a static screen the last frame is re-sent so the timeline stays real-time.
/// (Audio is layered on in a later phase.)
/// </summary>
public sealed class ScreenRecorder : IDisposable
{
    private const int DxgiErrorAccessLost = unchecked((int)0x887A0026);

    private ID3D11Device? _device;
    private ID3D11DeviceContext? _context;
    private IDXGIOutput1? _output1;
    private IDXGIOutputDuplication? _dupl;
    private ID3D11Texture2D? _staging;

    private Process? _ffmpeg;
    private Stream? _ffmpegIn;
    private Thread? _thread;
    private volatile bool _running;
    private string? _lastErr;
    private readonly List<AudioPipe> _audioPipes = new();
    private AudioPipe? _sysPipe, _micPipe;

    public bool HasSystemAudio => _sysPipe is not null;
    public bool HasMicrophone => _micPipe is not null;
    public bool SystemMuted { get => _sysPipe?.Muted ?? true; set { if (_sysPipe is not null) _sysPipe.Muted = value; } }
    public bool MicMuted { get => _micPipe?.Muted ?? true; set { if (_micPipe is not null) _micPipe.Muted = value; } }

    private int _rx, _ry, _rw, _rh;
    private int _fps;

    public bool IsRecording => _running;
    public string OutputPath { get; private set; } = "";
    public Exception? Error { get; private set; }
    public string? FfmpegError => _lastErr;

    public void Start(RecordingOptions opts)
    {
        if (_running) throw new InvalidOperationException("Already recording.");
        OutputPath = opts.OutputPath;
        _fps = Math.Clamp(opts.Fps, 5, 60);
        Error = null;

        SetupDuplication(opts.Region);
        SetupAudio(opts);
        StartFfmpeg(opts);
        foreach (AudioPipe p in _audioPipes) p.Start(); // accept ffmpeg's connection + begin capturing

        _running = true;
        _thread = new Thread(CaptureLoop) { IsBackground = true, Name = "KaptureRecorder", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    private void SetupAudio(RecordingOptions opts)
    {
        if (opts.Format == VideoFormat.Gif) return; // GIF carries no audio
        int pid = Environment.ProcessId;
        // Arm both sources (when the device exists) so they can be muted/unmuted live from the bar;
        // the initial mute state comes from settings. A muted source writes silence, not device audio.
        try { _sysPipe = AudioPipe.System($"kap_sys_{pid}"); _sysPipe.Muted = !opts.CaptureSystemAudio; _audioPipes.Add(_sysPipe); }
        catch (Exception ex) { _lastErr = "system audio unavailable: " + ex.Message; }
        try { _micPipe = AudioPipe.Microphone($"kap_mic_{pid}"); _micPipe.Muted = !opts.CaptureMicrophone; _audioPipes.Add(_micPipe); }
        catch (Exception ex) { _lastErr = "microphone unavailable: " + ex.Message; }
    }

    /// <summary>Stops recording and finalises the file. Returns the output path on success, else null.</summary>
    public string? Stop()
    {
        if (_thread is null) return null;
        _running = false;
        _thread.Join(5000);
        _thread = null;

        foreach (AudioPipe p in _audioPipes) p.Stop();               // audio EOF
        try { _ffmpegIn?.Flush(); _ffmpegIn?.Close(); } catch { /* video EOF; pipe already gone */ }
        try { _ffmpeg?.WaitForExit(20000); } catch { /* leave it */ }
        int exit = -1;
        try { exit = _ffmpeg?.HasExited == true ? _ffmpeg.ExitCode : -1; } catch { }
        foreach (AudioPipe p in _audioPipes) p.Dispose();
        _audioPipes.Clear();
        _sysPipe = _micPipe = null;
        CleanupD3D();

        bool ok = Error is null && exit == 0 && File.Exists(OutputPath) && new FileInfo(OutputPath).Length > 0;
        return ok ? OutputPath : null;
    }

    /// <summary>Stops recording and discards the output file (no finalise). Used by the discard button.</summary>
    public void Abort()
    {
        if (_thread is null) return;
        _running = false;
        _thread.Join(5000);
        _thread = null;

        foreach (AudioPipe p in _audioPipes) p.Stop();
        try { _ffmpegIn?.Close(); } catch { }
        // Don't wait for a clean finalise - kill ffmpeg so the (partial) file can be deleted promptly.
        try { if (_ffmpeg is { HasExited: false }) _ffmpeg.Kill(); } catch { }
        try { _ffmpeg?.WaitForExit(3000); } catch { }
        foreach (AudioPipe p in _audioPipes) p.Dispose();
        _audioPipes.Clear();
        _sysPipe = _micPipe = null;
        CleanupD3D();

        try { if (File.Exists(OutputPath)) File.Delete(OutputPath); } catch { /* best effort */ }
    }

    // ---- setup ----

    private void SetupDuplication(PixelRect region)
    {
        int cx = (region.Left + region.Right) / 2, cy = (region.Top + region.Bottom) / 2;
        using IDXGIFactory1 factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
        for (uint a = 0; factory.EnumAdapters1(a, out IDXGIAdapter1 adapter).Success; a++)
        {
            using (adapter)
            {
                for (uint o = 0; adapter.EnumOutputs(o, out IDXGIOutput output).Success; o++)
                {
                    using (output)
                    {
                        OutputDescription desc = output.Description;
                        var dc = desc.DesktopCoordinates;
                        bool inside = cx >= dc.Left && cx < dc.Right && cy >= dc.Top && cy < dc.Bottom;
                        if (!desc.AttachedToDesktop || !inside) continue;
                        CreateFor(adapter, output, new PixelRect(dc.Left, dc.Top, dc.Right, dc.Bottom), region);
                        return;
                    }
                }
            }
        }
        throw new InvalidOperationException("No monitor contains the recording region.");
    }

    private void CreateFor(IDXGIAdapter1 adapter, IDXGIOutput output, PixelRect monitor, PixelRect region)
    {
        FeatureLevel[] levels = { FeatureLevel.Level_11_1, FeatureLevel.Level_11_0 };
        D3D11.D3D11CreateDevice(adapter, DriverType.Unknown, DeviceCreationFlags.BgraSupport, levels, out ID3D11Device? device).CheckError();
        _device = device!;
        _context = _device.ImmediateContext;
        _output1 = output.QueryInterface<IDXGIOutput1>();
        _dupl = _output1.DuplicateOutput(_device);

        int rx = Math.Clamp(region.Left - monitor.Left, 0, Math.Max(0, monitor.Width - 2));
        int ry = Math.Clamp(region.Top - monitor.Top, 0, Math.Max(0, monitor.Height - 2));
        _rx = rx;
        _ry = ry;
        _rw = Math.Max(2, Math.Min(region.Width, monitor.Width - rx) & ~1);
        _rh = Math.Max(2, Math.Min(region.Height, monitor.Height - ry) & ~1);

        _staging = _device.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)_rw,
            Height = (uint)_rh,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Staging,
            BindFlags = BindFlags.None,
            CPUAccessFlags = CpuAccessFlags.Read,
        });
    }

    private bool RecreateDuplication()
    {
        try { _dupl?.Dispose(); _dupl = _output1!.DuplicateOutput(_device!); return true; }
        catch { return false; }
    }

    // ---- ffmpeg ----

    private void StartFfmpeg(RecordingOptions opts)
    {
        var psi = new ProcessStartInfo(FfmpegLocator.Resolve())
        {
            RedirectStandardInput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string arg in BuildArgs(opts)) psi.ArgumentList.Add(arg);

        _ffmpeg = Process.Start(psi) ?? throw new InvalidOperationException("Could not start ffmpeg.");
        _ffmpegIn = _ffmpeg.StandardInput.BaseStream;

        StreamReader err = _ffmpeg.StandardError;
        new Thread(() =>
        {
            try { while (err.ReadLine() is { } line) _lastErr = line; } catch { /* pipe closed */ }
        })
        { IsBackground = true, Name = "KaptureFfmpegErr" }.Start();
    }

    private IReadOnlyList<string> BuildArgs(RecordingOptions opts)
    {
        var a = new List<string> { "-y" };
        // Input 0: raw BGRA video on stdin.
        a.AddRange(new[] { "-f", "rawvideo", "-pixel_format", "bgra", "-video_size", $"{_rw}x{_rh}",
            "-framerate", _fps.ToString(), "-thread_queue_size", "512", "-i", "pipe:0" });
        // Inputs 1..n: the audio pipes (system loopback / mic).
        foreach (AudioPipe p in _audioPipes) a.AddRange(p.FfmpegInput());
        int nAudio = _audioPipes.Count;

        if (opts.Format == VideoFormat.Gif)
        {
            a.AddRange(new[] { "-vf", "split[a][b];[a]palettegen=stats_mode=diff[p];[b][p]paletteuse=dither=bayer:bayer_scale=3", "-map", "0:v" });
            a.Add(opts.OutputPath);
            return a;
        }

        if (nAudio >= 2)
        {
            string labels = string.Concat(Enumerable.Range(1, nAudio).Select(i => $"[{i}:a]"));
            a.AddRange(new[] { "-filter_complex", $"{labels}amix=inputs={nAudio}:normalize=0[aout]", "-map", "0:v", "-map", "[aout]" });
        }
        else if (nAudio == 1)
        {
            a.AddRange(new[] { "-map", "0:v", "-map", "1:a" });
        }
        else
        {
            a.AddRange(new[] { "-map", "0:v" });
        }

        if (opts.Format == VideoFormat.WebM)
        {
            a.AddRange(new[] { "-c:v", "libvpx-vp9", "-b:v", "0", "-crf", "32", "-pix_fmt", "yuv420p" });
            if (nAudio > 0) a.AddRange(new[] { "-c:a", "libopus", "-b:a", "160k" });
        }
        else // Mp4
        {
            a.AddRange(new[] { "-c:v", "libx264", "-preset", "veryfast", "-pix_fmt", "yuv420p", "-movflags", "+faststart" });
            if (nAudio > 0) a.AddRange(new[] { "-c:a", "aac", "-b:a", "192k" });
        }

        a.Add(opts.OutputPath);
        return a;
    }

    // ---- capture loop ----

    private void CaptureLoop()
    {
        var frame = new byte[_rw * _rh * 4]; // last delivered BGRA frame (top-down)
        bool haveFrame = Prime(frame);
        var sw = Stopwatch.StartNew();
        double interval = 1.0 / _fps;
        double next = interval;

        try
        {
            while (_running)
            {
                Result hr = _dupl!.AcquireNextFrame(8, out _, out IDXGIResource? res);
                if (hr.Success && res is not null)
                {
                    try
                    {
                        using ID3D11Texture2D tex = res.QueryInterface<ID3D11Texture2D>();
                        CopyRegion(tex, frame);
                        haveFrame = true;
                    }
                    finally { res.Dispose(); _dupl.ReleaseFrame(); }
                }
                else if (hr.Code == DxgiErrorAccessLost)
                {
                    if (!RecreateDuplication()) throw new SharpGenException(hr);
                    continue;
                }
                // else: timeout - reuse the last frame.

                double now = sw.Elapsed.TotalSeconds;
                double sleep = next - now;
                if (sleep > 0.001) Thread.Sleep((int)(sleep * 1000));
                next += interval;
                if (next < sw.Elapsed.TotalSeconds) next = sw.Elapsed.TotalSeconds + interval; // fell behind; resync

                if (haveFrame) _ffmpegIn!.Write(frame, 0, frame.Length);
            }
        }
        catch (Exception ex)
        {
            Error = ex;
            _running = false;
        }
    }

    private bool Prime(byte[] frame)
    {
        for (int i = 0; i < 10 && _running; i++)
        {
            Result hr = _dupl!.AcquireNextFrame(200, out _, out IDXGIResource? res);
            if (hr.Success && res is not null)
            {
                try { using ID3D11Texture2D tex = res.QueryInterface<ID3D11Texture2D>(); CopyRegion(tex, frame); return true; }
                finally { res.Dispose(); _dupl.ReleaseFrame(); }
            }
            res?.Dispose();
        }
        return true; // start from a black frame if the screen is perfectly static
    }

    private void CopyRegion(ID3D11Texture2D src, byte[] dst)
    {
        ID3D11DeviceContext ctx = _context!;
        ID3D11Texture2D staging = _staging!;
        var box = new Box(_rx, _ry, 0, _rx + _rw, _ry + _rh, 1);
        ctx.CopySubresourceRegion(staging, 0, 0, 0, 0, src, 0, box);
        MappedSubresource map = ctx.Map(staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
        try
        {
            int rowBytes = _rw * 4;
            for (int y = 0; y < _rh; y++)
                Marshal.Copy(map.DataPointer + (nint)((long)y * map.RowPitch), dst, y * rowBytes, rowBytes);
        }
        finally { ctx.Unmap(staging, 0); }
    }

    private void CleanupD3D()
    {
        _staging?.Dispose(); _staging = null;
        _dupl?.Dispose(); _dupl = null;
        _output1?.Dispose(); _output1 = null;
        _context?.Dispose(); _context = null;
        _device?.Dispose(); _device = null;
    }

    public void Dispose()
    {
        if (_thread is not null) Stop();
        else CleanupD3D();
        try { if (_ffmpeg is { HasExited: false }) _ffmpeg.Kill(); } catch { }
        _ffmpeg?.Dispose();
    }
}
