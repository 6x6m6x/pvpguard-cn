using System;
using System.Runtime.InteropServices;
using PvPGuard;

namespace PvPGuard;

/// <summary>Camera zoom/FOV unlock, ported from jayotterbein/FFXIV-Zoom-Hack (7.3+ offsets).</summary>
public sealed unsafe class CameraZoom : IDisposable
{
    private const string Signature =
        "48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 39 35 ?? ?? ?? ?? 74 11 48 8B 0D ?? ?? ?? ?? 48 85 C9 74 05 E8 ?? ?? ?? ?? 48 8D 0D";

    // 7.3+ offsets (FFXIV-Zoom-Hack Form1.cs)
    private const nint CurrentZoom = 0x124;
    private const nint MinZoom = 0x128;
    private const nint MaxZoom = 0x12C;
    private const nint CurrentFov = 0x130;
    private const nint MinFov = 0x134;
    private const nint MaxFov = 0x138;

    private nint pointerAddress;
    public bool Ready { get; private set; }

    public CameraZoom()
    {
        try
        {
            var scan = Plugin.SigScanner.ScanText(Signature);
            var rel = Marshal.ReadInt32(scan + 3);
            pointerAddress = scan + 7 + rel;
            Ready = *(nint*)pointerAddress != 0;
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "CameraZoom signature unavailable.");
        }
    }

    public void Apply(float zoom, float fov, bool setCurrent = false)
    {
        if (!Ready) return;
        try
        {
            var cameraStruct = *(nint*)pointerAddress;
            if (cameraStruct == 0) return;
            if (setCurrent) *(float*)(cameraStruct + CurrentZoom) = zoom;
            *(float*)(cameraStruct + MinZoom) = 0.01f;
            *(float*)(cameraStruct + MaxZoom) = zoom;
            *(float*)(cameraStruct + MinFov) = 0.01f;
            *(float*)(cameraStruct + MaxFov) = fov;
            *(float*)(cameraStruct + CurrentFov) = fov;
        }
        catch { }
    }

    public void Dispose() { }
}
