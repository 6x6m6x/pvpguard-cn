using System;
using System.Collections.Generic;
using System.Numerics;
using System.Text;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;

namespace PvPGuard;

/// <summary>
/// v1.1.29: screen-space enemy markers (DR FrontlinePlayerRadar style) for enemy DRG(22)/DNC(38) only.
/// Anchored to the enemy via WorldToScreen, so positions cannot drift; native map math removed entirely.
/// </summary>
public sealed unsafe class EnemyMarkerOverlay : IDisposable
{
    private readonly Plugin plugin;
    private readonly StringBuilder diag = new();
    private long lastDiagMs;
    private const uint TextColor = 0xFFFFFFFFu;
    // ABGR: 0xFF3B6EFF = RGB(255,110,59) 橙色(舞者)；0xFFFF6E3B = RGB(59,110,255) 蓝色(龙骑)

    public EnemyMarkerOverlay(Plugin plugin)
    {
        this.plugin = plugin;
        Plugin.PluginInterface.UiBuilder.Draw += OnDraw;
    }

    public void Dispose() => Plugin.PluginInterface.UiBuilder.Draw -= OnDraw;

    private void OnDraw()
    {
        diag.Clear();
        var cfg = plugin.Configuration;
        if (!cfg.NativeMapOverlayEnabled) return;
        if (Plugin.ObjectTable.LocalPlayer is not { } local) return;
        if (!Plugin.ClientState.IsPvP) return;

        var now = Environment.TickCount64;
        var logNow = cfg.DiagnosticLog && now - lastDiagMs >= 2000;
        if (logNow) lastDiagMs = now;

        var localCh = (Character*)local.Address;
        var localBat = localCh != null ? localCh->CharacterData.Battalion : (byte)0;

        var dl = ImGui.GetForegroundDrawList();
        int drawn = 0, offscreen = 0, sampled = 0;
        foreach (var obj in Plugin.ObjectTable)
        {
            if (obj is not IBattleChara bc) continue;
            if (bc.EntityId == local.EntityId) continue;
            if ((int)obj.ObjectKind != 1) continue; // Pc only
            var job = bc.ClassJob.RowId;
            if (job is not (22u or 38u)) continue;  // DRG / DNC only
            var ch = (Character*)bc.Address;
            if (ch == null) continue;
            if (ch->IsPartyMember || ch->IsAllianceMember) continue;
            if (bc.CurrentHp <= 0 || bc.MaxHp <= 0) continue;
            var enemy = ch->IsHostile && !ch->IsFriend
                        || ch->CharacterData.Battalion != localBat;
            if (!enemy) continue;

            var dist = Vector3.Distance(local.Position, bc.Position);
            if (logNow && sampled < 6)
            {
                sampled++;
                diag.Append("\n[DIAG][MARK] obj eid=0x" + bc.EntityId.ToString("X") + " job=" + job +
                            " hp=" + bc.CurrentHp + "/" + bc.MaxHp + " bat=" + ch->CharacterData.Battalion +
                            " hostile=" + ch->IsHostile + " dist=" + dist.ToString("F0") + "m");
            }
            if (!Plugin.GameGui.WorldToScreen(bc.Position + new Vector3(0f, 2.4f, 0f), out var sp)) { offscreen++; continue; }
            var p = new Vector2(sp.X, sp.Y);
            var ring = job == 22u ? 0xFFFF6E3Bu : 0xFF3B6EFFu;   // 龙骑=蓝，舞者=橙
            var fill = job == 22u ? 0x60FF6E3Bu : 0x603B6EFFu;
            var label = job == 22u ? "龙骑" : "舞者";
            dl.AddCircleFilled(p, 15f, fill, 24);
            dl.AddCircle(p, 15f, ring, 0, 2.5f);
            dl.AddText(p + new Vector2(-18f, -36f), ring, label);
            dl.AddText(p + new Vector2(-16f, 19f), TextColor, dist.ToString("F0") + "m");
            drawn++;
        }

        if (logNow)
        {
            diag.Append("\n[DIAG][MARK] frame pvp=" + Plugin.ClientState.IsPvP + " terr=" + Plugin.ClientState.TerritoryType +
                        " drawn=" + drawn + " offscreen=" + offscreen);
            Plugin.LogDiag(diag.ToString().TrimStart('\n'));
        }
    }
}
