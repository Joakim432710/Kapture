using System.Runtime.InteropServices;

namespace Screenshotter.Capture;

/// <summary>
/// HDR helpers: converting a duplicated HDR desktop frame (scRGB, linear FP16, where 1.0 = 80 nits and
/// values run above 1.0 for HDR highlights) into an SDR 8-bit sRGB image, plus reading the display's
/// "SDR content brightness" (SDR white level) so SDR-referenced content lands at the right brightness.
///
/// Pipeline per pixel: clamp negatives -> normalise by SDR white so SDR white = 1.0 -> filmic highlight
/// rolloff on luminance (preserving hue, so bright HDR highlights keep detail instead of clipping) ->
/// sRGB gamma -> BGRA8.
/// </summary>
public static class Hdr
{
    private const float Knee = 0.80f; // luminance below this is left untouched; above it rolls off toward 1.0

    /// <summary>Tonemaps one row of scRGB FP16 (RGBA halves) into BGRA8 in <paramref name="dst"/>.</summary>
    public static void TonemapRowToBgra(byte[] src, int srcOff, byte[] dst, int dstOff, int width, float sdrWhiteNits)
    {
        float inv = 80f / sdrWhiteNits; // scale so SDR white (sdrWhiteNits) maps to scRGB 1.0
        for (int x = 0; x < width; x++)
        {
            int s = srcOff + x * 8, d = dstOff + x * 4;
            float r = MathF.Max(0f, (float)BitConverter.ToHalf(src.AsSpan(s))) * inv;
            float g = MathF.Max(0f, (float)BitConverter.ToHalf(src.AsSpan(s + 2))) * inv;
            float b = MathF.Max(0f, (float)BitConverter.ToHalf(src.AsSpan(s + 4))) * inv;

            // Roll off highlights on luminance only, so hue/saturation are preserved.
            float lum = 0.2126f * r + 0.7152f * g + 0.0722f * b;
            if (lum > Knee)
            {
                float rolled = Knee + (1f - Knee) * (1f - MathF.Exp(-(lum - Knee) / (1f - Knee)));
                float scale = rolled / lum;
                r *= scale; g *= scale; b *= scale;
            }

            dst[d + 0] = SrgbByte(b); // BGRA
            dst[d + 1] = SrgbByte(g);
            dst[d + 2] = SrgbByte(r);
            dst[d + 3] = 255;
        }
    }

    private static byte SrgbByte(float c)
    {
        if (c <= 0f) return 0;
        if (c >= 1f) return 255;
        float e = c <= 0.0031308f ? 12.92f * c : 1.055f * MathF.Pow(c, 1f / 2.4f) - 0.055f;
        return (byte)(e * 255f + 0.5f);
    }

    // ---- SDR white level (DISPLAYCONFIG) ----

    private const uint QdcOnlyActivePaths = 0x00000002;
    private const uint GetSourceName = 1;
    private const uint GetSdrWhiteLevel = 11;

    /// <summary>The display's SDR white level in nits (the "SDR content brightness" slider), matched by
    /// GDI device name (e.g. "\\.\DISPLAY1"). Falls back to Windows' 200-nit default on any failure.</summary>
    public static float SdrWhiteNits(string gdiDeviceName)
    {
        try
        {
            if (GetDisplayConfigBufferSizes(QdcOnlyActivePaths, out uint numPath, out uint numMode) != 0) return 200f;
            var paths = new PathInfo[numPath];
            var modes = new ModeInfo[numMode];
            if (QueryDisplayConfig(QdcOnlyActivePaths, ref numPath, paths, ref numMode, modes, IntPtr.Zero) != 0) return 200f;

            for (int i = 0; i < numPath; i++)
            {
                var name = new SourceDeviceName
                {
                    header = new DeviceInfoHeader
                    {
                        type = GetSourceName,
                        size = (uint)Marshal.SizeOf<SourceDeviceName>(),
                        adapterId = paths[i].sourceInfo.adapterId,
                        id = paths[i].sourceInfo.id,
                    },
                };
                if (DisplayConfigGetDeviceInfo(ref name) != 0) continue;
                if (!string.Equals(name.viewGdiDeviceName, gdiDeviceName, StringComparison.OrdinalIgnoreCase)) continue;

                var white = new SdrWhiteLevel
                {
                    header = new DeviceInfoHeader
                    {
                        type = GetSdrWhiteLevel,
                        size = (uint)Marshal.SizeOf<SdrWhiteLevel>(),
                        adapterId = paths[i].targetInfo.adapterId,
                        id = paths[i].targetInfo.id,
                    },
                };
                if (DisplayConfigGetDeviceInfo(ref white) != 0) continue;
                // SDRWhiteLevel is (nits / 80) * 1000.
                float nits = white.SDRWhiteLevel / 1000f * 80f;
                return Math.Clamp(nits, 80f, 600f);
            }
        }
        catch { /* fall through to default */ }
        return 200f;
    }

    [DllImport("user32.dll")] private static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPath, out uint numMode);
    [DllImport("user32.dll")] private static extern int QueryDisplayConfig(uint flags, ref uint numPath, [Out] PathInfo[] paths, ref uint numMode, [Out] ModeInfo[] modes, IntPtr topology);
    [DllImport("user32.dll")] private static extern int DisplayConfigGetDeviceInfo(ref SourceDeviceName request);
    [DllImport("user32.dll")] private static extern int DisplayConfigGetDeviceInfo(ref SdrWhiteLevel request);

    [StructLayout(LayoutKind.Sequential)] private struct Luid { public uint LowPart; public int HighPart; }
    [StructLayout(LayoutKind.Sequential)] private struct Rational { public uint Numerator; public uint Denominator; }

    [StructLayout(LayoutKind.Sequential)]
    private struct PathSourceInfo { public Luid adapterId; public uint id; public uint modeInfoIdx; }

    [StructLayout(LayoutKind.Sequential)]
    private struct PathTargetInfo
    {
        public Luid adapterId; public uint id; public uint modeInfoIdx;
        public uint outputTechnology; public uint rotation; public uint scaling;
        public Rational refreshRate; public uint scanLineOrdering;
        public int targetAvailable; public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PathInfo { public PathSourceInfo sourceInfo; public PathTargetInfo targetInfo; public uint flags; }

    // DISPLAYCONFIG_MODE_INFO is 64 bytes; we never read its contents, only pass the array through.
    [StructLayout(LayoutKind.Sequential, Size = 64)] private struct ModeInfo { public uint infoType; }

    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceInfoHeader { public uint type; public uint size; public Luid adapterId; public uint id; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SourceDeviceName
    {
        public DeviceInfoHeader header;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string viewGdiDeviceName;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SdrWhiteLevel { public DeviceInfoHeader header; public uint SDRWhiteLevel; }
}
