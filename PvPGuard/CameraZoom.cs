using System;
using System.Runtime.InteropServices;
using PvPGuard;

namespace PvPGuard;

/// <summary>Camera parameter unlock, ported from MnFeN/Triggernometry BridgeNamazu.CameraModule (CN 7.3+).</summary>
public sealed unsafe class CameraZoom : IDisposable
{
    // (pattern, byte offset of the lea r?, [rip+rel32] instruction from match start)
    private static readonly (string Pattern, int LeaOffset)[] Signatures =
    {
        ("48 8B F1 48 8B FA 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 8B D8 48 85 C0 75 ??", 6),   // 7.2 / CN 7.59
        ("48 89 5C 24 ?? 48 89 74 24 ?? 57 48 83 EC ?? 48 8B D9 48 8D 35 ?? ?? ?? ?? 48 8B 09 BF 01", 18), // 7.2 backup
        ("48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 39 35 ?? ?? ?? ?? 74 11 48 8B 0D ?? ?? ?? ?? 48 85 C9 74 05 E8 ?? ?? ?? ?? 48 8D 0D", 0), // FFXIV-Zoom-Hack 7.3
    };

    // CameraModule.OffsetsCN / OffsetsGlobal (7.3+)
    private const nint Distance = 0x124;
    private const nint MinDistance = 0x128;
    private const nint MaxDistance = 0x12C;
    private const nint FoV = 0x130;
    private const nint MinFoV = 0x134;
    private const nint MaxFoV = 0x138;
    private const nint MinAngleV = 0x158;
    private const nint MaxAngleV = 0x15C;

    private nint cameraPtrPtr;
    public bool Ready { get; private set; }
    public int SignatureIndex { get; private set; } = -1;

    public CameraZoom()
    {
        for (int i = 0; i < Signatures.Length; i++)
        {
            try
            {
                var scan = Plugin.SigScanner.ScanText(Signatures[i].Pattern);
                var lea = scan + Signatures[i].LeaOffset;
                var rel = Marshal.ReadInt32(lea + 3);
                var addr = lea + 7 + rel;
                if (*(nint*)addr != 0)
                {
                    cameraPtrPtr = addr;
                    SignatureIndex = i;
                    Ready = true;
                    Plugin.Log.Info("CameraZoom matched signature " + i + " -> " + addr.ToString("X"));
                    break;
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.Debug(ex, "CameraZoom signature " + i + " unavailable.");
            }
        }
        if (!Ready)
            Plugin.Log.Warning("CameraZoom: no signature matched; camera limits unlocked unavailable.");
    }

    private nint CameraPtr => Ready ? *(nint*)cameraPtrPtr : 0;

    /// <summary>Apply CameraModule.DefaultEditedParams. Does NOT touch current distance/FOV unless setCurrent.</summary>
    public void Apply(float zoom, float fov, bool setCurrent = false)
    {
        var cam = CameraPtr;
        if (cam == 0) return;
        try
        {
            *(float*)(cam + MinDistance) = 0.5f;
            *(float*)(cam + MaxDistance) = 9999f;
            *(float*)(cam + MinFoV) = 0.69f;
            *(float*)(cam + MaxFoV) = 0.78f;
            *(float*)(cam + MinAngleV) = -1.569f;
            *(float*)(cam + MaxAngleV) = 1.569f;
            if (setCurrent)
                *(float*)(cam + Distance) = Math.Clamp(zoom, 0.5f, 9999f);
        }
        catch { }
    }

    public float GetDistance()
    {
        var cam = CameraPtr;
        return cam == 0 ? 0f : *(float*)(cam + Distance);
    }

    public void Dispose() { }
}
