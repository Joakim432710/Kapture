using System.IO.Pipes;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Screenshotter.Recording;

/// <summary>Bridges a WASAPI capture (system loopback or microphone) to a Windows named pipe that
/// ffmpeg reads as a raw-PCM audio input. We forward the device's native float samples verbatim;
/// ffmpeg resamples, mixes and encodes. (ffmpeg can't do WASAPI loopback itself on Windows.)</summary>
internal sealed class AudioPipe : IDisposable
{
    public string PipeName { get; }
    public WaveFormat Format { get; }

    private readonly IWaveIn _capture;
    private readonly NamedPipeServerStream _server;
    private volatile bool _connected;
    private volatile bool _stopping;
    private byte[] _silence = Array.Empty<byte>();

    /// <summary>When true, write silence to the pipe instead of the captured samples (live mute).
    /// The stream keeps flowing so ffmpeg's audio clock stays aligned.</summary>
    public volatile bool Muted;

    private AudioPipe(string pipeName, IWaveIn capture)
    {
        PipeName = pipeName;
        _capture = capture;
        Format = capture.WaveFormat;
        _server = new NamedPipeServerStream(pipeName, PipeDirection.Out, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 1 << 20, 1 << 20);
        _capture.DataAvailable += OnData;
    }

    public static AudioPipe System(string name) => new(name, new WasapiLoopbackCapture());
    public static AudioPipe Microphone(string name) => new(name, new WasapiCapture());

    /// <summary>The ffmpeg input flags for this pipe (<c>-f .. -ar .. -ac .. -i \\.\pipe\name</c>).</summary>
    public string[] FfmpegInput()
    {
        string fmt = Format.Encoding == WaveFormatEncoding.IeeeFloat ? "f32le"
                   : Format.BitsPerSample == 16 ? "s16le" : "f32le";
        return new[]
        {
            "-f", fmt, "-ar", Format.SampleRate.ToString(), "-ac", Format.Channels.ToString(),
            "-thread_queue_size", "1024", "-i", $@"\\.\pipe\{PipeName}",
        };
    }

    public void Start()
    {
        _server.BeginWaitForConnection(ar => { try { _server.EndWaitForConnection(ar); _connected = true; } catch { /* aborted */ } }, null);
        _capture.StartRecording();
    }

    private void OnData(object? sender, WaveInEventArgs e)
    {
        if (!_connected || _stopping || e.BytesRecorded == 0) return;
        try
        {
            if (Muted)
            {
                if (_silence.Length < e.BytesRecorded) _silence = new byte[e.BytesRecorded];
                _server.Write(_silence, 0, e.BytesRecorded);
            }
            else
            {
                _server.Write(e.Buffer, 0, e.BytesRecorded);
            }
        }
        catch { _connected = false; }
    }

    public void Stop()
    {
        if (_stopping) return;
        _stopping = true;
        try { _capture.StopRecording(); } catch { }
        try { if (_server.IsConnected) { _server.Flush(); _server.Disconnect(); } } catch { }
        try { _server.Dispose(); } catch { }
    }

    public void Dispose()
    {
        Stop();
        try { _capture.Dispose(); } catch { }
    }
}
