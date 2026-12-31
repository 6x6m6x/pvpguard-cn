using System;
using System.Collections.Generic;
using System.Numerics;
using System.Text;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace PvPGuard;

/// <summary>
/// Draws hostile PvP players on the native minimap (_NaviMap / MapBase node) and the AreaMap (M key),
/// player-centred (world delta * map scale), following KeitaToolbox's verified CN layout:
///   minimap: origin = MapBase(cx), scale = addon.Scale * MarkerPositionScaling * (MapBase.Width / map.Width)   [Sansflaire-verified]
///   v1.1.28: only enemy DRG(22)/DNC(38) are drawn; out-of-radius dots are skipped (no rim clamp)
///   area   : origin = PlayerPin(cx), scale = addon.Scale * AreaMap.MapScale * AgentMap.CurrentMapSizeFactorFloat
/// Enemy detection: party/alliance excluded; ActionManager.ClassifyTarget / CanUseActionOnTarget(29402)
/// or battalion difference or IsHostile.
/// </summary>
public sealed unsafe class NativeMapOverlay : IDisposable
{
    private readonly Plugin plugin;
    private readonly List<(Vector3 Pos, uint Color)> dots = new();
    private readonly StringBuilder diag = new();
    private long lastDiagMs;
    private const uint EnemyDotColor = 0xFF3B6EFFu;

    private static string F(double v, string fmt = "F1") => v.ToString(fmt, System.Globalization.CultureInfo.InvariantCulture);

    public NativeMapOverlay(Plugin plugin)
    {
        this.plugin = plugin;
        Plugin.PluginInterface.UiBuilder.Draw += OnDraw;
    }

    public void Dispose() => Plugin.PluginInterface.UiBuilder.Draw -= OnDraw;

    private void OnDraw()
    {
        dots.Clear();
        diag.Clear();
        var cfg = plugin.Configuration;
        if (!cfg.NativeMapOverlayEnabled) return;
        if (Plugin.ObjectTable.LocalPlayer is not { } local) return;

        var now = Environment.TickCount64;
        var logNow = cfg.DiagnosticLog && now - lastDiagMs >= 2000;
        if (logNow) lastDiagMs = now;

        var isPvp = Plugin.ClientState.IsPvP;
        var agentMap = AgentMap.Instance();
        var localCh = (Character*)local.Address;
        var localBat = localCh != null ? localCh->CharacterData.Battalion : (byte)0;

        int objTotal = 0, charaTotal = 0, pcTotal = 0, nonPc = 0, dead = 0, partyCnt = 0;
        int classEnemyCnt = 0, canUseCnt = 0, hostileFlagCnt = 0, diffBatCnt = 0, drgDncCnt = 0, samples = 0;
        foreach (var obj in Plugin.ObjectTable)
        {
            objTotal++;
            if (obj is not IBattleChara bc) continue;
            charaTotal++;
            if (bc.EntityId == local.EntityId) continue;
            var isPc = (int)obj.ObjectKind == 1; // Dalamud ObjectKind.Pc
            if (!isPc) { nonPc++; continue; }
            pcTotal++;
            var job = bc.ClassJob.RowId;
            var ch = (Character*)bc.Address;
            if (ch == null) continue;
            var bat = ch->CharacterData.Battalion;
            var hostileFlag = ch->IsHostile;
            var party = ch->IsPartyMember || ch->IsAllianceMember;
            var friend = ch->IsFriend;
            if (hostileFlag) hostileFlagCnt++;
            var diffBat = bat != localBat;
            if (diffBat) diffBatCnt++;
            var hpOk = bc.CurrentHp > 0 && bc.MaxHp > 0;

            var classEnemy = false;
            var canUse = false;
            try
            {
                classEnemy = ActionManager.ClassifyTarget(ch) == ActionManager.TargetCategory.Enemy;
                if (!classEnemy && bc.IsTargetable)
                    canUse = ActionManager.CanUseActionOnTarget(29402, (FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)ch);
            }
            catch { }
            if (classEnemy) classEnemyCnt++;
            if (canUse) canUseCnt++;
            var enemy = hpOk && !party && (classEnemy || canUse || diffBat || (hostileFlag && !friend));

            if (logNow && samples < 6)
            {
                samples++;
                diag.Append("\n[DIAG][MAP] obj eid=0x" + bc.EntityId.ToString("X") +
                            " job=" + job +
                            " hp=" + bc.CurrentHp + "/" + bc.MaxHp +
                            " classEnemy=" + classEnemy + " canUse=" + canUse +
                            " hostileFlag=" + hostileFlag + " bat=" + bat + " localBat=" + localBat +
                            " party=" + party + " friend=" + friend + " enemy=" + enemy +
                            " dist=" + F(Vector3.Distance(local.Position, bc.Position), "F0") + "m");
            }
            if (!hpOk) { dead++; continue; }
            if (party) { partyCnt++; continue; }
            if (!enemy) continue;
            if (job is not (22u or 38u)) continue; // v1.1.28: only enemy DRG / DNC
            drgDncCnt++;
            dots.Add((bc.Position, EnemyDotColor));
        }

        if (logNow)
        {
            diag.Append("\n[DIAG][MAP] frame pvp=" + isPvp + " terr=" + Plugin.ClientState.TerritoryType +
                        " objects=" + objTotal + " charas=" + charaTotal + " pcs=" + pcTotal + " nonPc=" + nonPc +
                        " dead=" + dead + " party=" + partyCnt +
                        " classEnemy=" + classEnemyCnt + " canUse=" + canUseCnt +
                        " hostileFlag=" + hostileFlagCnt + " batDiff=" + diffBatCnt + " drgDnc=" + drgDncCnt + " dots=" + dots.Count +
                        " localBat=" + localBat + " factor=" + (agentMap != null ? F(agentMap->CurrentMapSizeFactorFloat, "F4") : "null") +
                        " pos=(" + F(local.Position.X) + "," + F(local.Position.Z) + ")");
        }

        if (!isPvp || dots.Count == 0)
        {
            if (logNow) Plugin.LogDiag(diag.ToString().TrimStart('\n'));
            return;
        }

        var naviDrawn = DrawNaviMap(local.Position, logNow);
        var areaDrawn = DrawAreaMap(local.Position, logNow);
        if (logNow)
        {
            diag.Append("\n[DIAG][MAP] result drawnNavi=" + naviDrawn + " drawnArea=" + areaDrawn);
            Plugin.LogDiag(diag.ToString().TrimStart('\n'));
        }
    }

    private static Vector2 RotateScale(Vector2 delta, float scale, float angle)
    {
        var (s, c) = MathF.SinCos(angle);
        return scale * new Vector2(delta.X * c - delta.Y * s, delta.X * s + delta.Y * c);
    }

    private int DrawNaviMap(Vector3 localPos, bool logNow)
    {
        try
        {
            var ui = (AddonNaviMap*)Plugin.GameGui.GetAddonByName("_NaviMap", 1).Address;
            if (ui == null)
            {
                if (logNow) diag.Append("\n[DIAG][MAP] navi: addon=null");
                return 0;
            }
            if (!ui->IsReady || !ui->IsVisible)
            {
                if (logNow) diag.Append("\n[DIAG][MAP] navi: addon=0x" + ((nint)ui).ToString("X") + " ready=" + ui->IsReady + " visible=" + ui->IsVisible);
                return 0;
            }
            var agentMap = AgentMap.Instance();
            if (agentMap == null || ui->MapBase == null)
            {
                if (logNow) diag.Append("\n[DIAG][MAP] navi: agentMap=" + (agentMap != null) + " MapBase=" + (ui->MapBase != null));
                return 0;
            }
            var node = (AtkResNode*)ui->MapBase;
            if (!node->IsVisible())
            {
                if (logNow) diag.Append("\n[DIAG][MAP] navi: MapBase not visible");
                return 0;
            }
            ref var map = ref ui->NaviMap;
            var vp = ImGui.GetMainViewport().Pos;
            var addonScale = ui->Scale;
            var width = node->Width;
            var height = node->Height;
            var radius = MathF.Min(width, height) * 0.5f * addonScale;
            var middle = vp + new Vector2(node->ScreenX, node->ScreenY) + new Vector2(width, height) * (addonScale * 0.5f);
            var angle = !map.NorthLockedUp && map.CompassFrame != null ? map.CompassFrame->Rotation : 0f;
            var zoom = map.MarkerPositionScaling > 0 ? map.MarkerPositionScaling : ui->MarkerPositionScaling;
            // v1.1.28: Sansflaire-verified scale (px per yalm) includes the MapBase/Atk2DMap width ratio (2x on default HUD)
            var scale = addonScale * zoom * (width / map.Width);
            var scaleKeita = addonScale * zoom * agentMap->CurrentMapSizeFactorFloat;
            if (logNow)
            {
                diag.Append("\n[DIAG][MAP] navi: addon=0x" + ((nint)ui).ToString("X") +
                            " addonScale=" + F(addonScale, "F2") + " mapBaseScreen=(" + F(node->ScreenX, "F0") + "," + F(node->ScreenY, "F0") + ")" +
                            " mapBaseWH=(" + F(width) + "," + F(height) + ") center=(" + F(middle.X, "F0") + "," + F(middle.Y, "F0") + ")" +
                            " R=" + F(radius, "F1") + " northLock=" + map.NorthLockedUp + " angle=" + F(angle, "F3") +
                            " zoom=" + F(zoom, "F4") + " naviMarkerScale=" + F(ui->MarkerPositionScaling, "F4") +
                            " mapXY=(" + F(map.X) + "," + F(map.Y) + ")" +
                            " scaleSans=" + F(scale, "F3") + " scaleKeita=" + F(scaleKeita, "F3"));
            }
            if (!float.IsFinite(scale) || scale < 0.01f || radius < 20f || radius > 600f)
            {
                if (logNow) diag.Append(" navi: invalid scale/radius, skip");
                return 0;
            }
            var draw = ImGui.GetForegroundDrawList();
            var self = new Vector2(localPos.X, localPos.Z);
            var maxR = radius - 4f;
            int drawn = 0, skipped = 0;
            foreach (var d in dots)
            {
                var p = middle + RotateScale(new Vector2(d.Pos.X, d.Pos.Z) - self, scale, angle);
                if (Vector2.DistanceSquared(p, middle) > maxR * maxR) { skipped++; continue; }
                draw.AddCircleFilled(p, 3.5f, d.Color, 8);
                draw.AddCircle(p, 3.5f, 0xFF000000u, 0, 1f);
                drawn++;
            }
            if (logNow) diag.Append(" scale=" + F(scale, "F4") + " naviDrawn=" + drawn + " naviSkippedRadius=" + skipped);
            return drawn;
        }
        catch (Exception ex)
        {
            if (logNow) diag.Append("\n[DIAG][MAP] navi EX: " + ex.Message);
            return 0;
        }
    }

    private int DrawAreaMap(Vector3 localPos, bool logNow)
    {
        try
        {
            var ui = (AddonAreaMap*)Plugin.GameGui.GetAddonByName("AreaMap", 1).Address;
            if (ui == null)
            {
                if (logNow) diag.Append("\n[DIAG][MAP] area: addon=null");
                return 0;
            }
            if (!ui->IsReady || !ui->IsVisible)
            {
                if (logNow) diag.Append("\n[DIAG][MAP] area: addon=0x" + ((nint)ui).ToString("X") + " ready=" + ui->IsReady + " visible=" + ui->IsVisible);
                return 0;
            }
            var agentMap = AgentMap.Instance();
            if (agentMap == null || ui->ComponentMap == null)
            {
                if (logNow) diag.Append("\n[DIAG][MAP] area: agentMap=" + (agentMap != null) + " ComponentMap=" + (ui->ComponentMap != null));
                return 0;
            }
            ref var area = ref ui->AreaMap;
            if (area.PlayerPin == null)
            {
                if (logNow) diag.Append("\n[DIAG][MAP] area: PlayerPin=null");
                return 0;
            }
            if (agentMap->CurrentMapId != agentMap->SelectedMapId)
            {
                if (logNow) diag.Append("\n[DIAG][MAP] area: mapId mismatch cur=" + agentMap->CurrentMapId + " sel=" + agentMap->SelectedMapId);
                return 0;
            }
            var pin = (AtkResNode*)area.PlayerPin;
            var frame = (AtkResNode*)ui->ComponentMap->OwnerNode;
            if (frame == null || !frame->IsVisible() || frame->Width < 30f || frame->Height < 30f)
            {
                if (logNow) diag.Append("\n[DIAG][MAP] area: frame invalid/not visible");
                return 0;
            }
            var vp = ImGui.GetMainViewport().Pos;
            var addonScale = ui->Scale;
            var min = vp + new Vector2(frame->ScreenX, frame->ScreenY);
            var max = min + new Vector2(frame->Width, frame->Height) * addonScale;
            var origin = vp + new Vector2(pin->ScreenX, pin->ScreenY) + new Vector2(pin->Width, pin->Height) * (addonScale * 0.5f);
            var scale = addonScale * area.MapScale * agentMap->CurrentMapSizeFactorFloat;
            if (logNow)
            {
                diag.Append("\n[DIAG][MAP] area: addon=0x" + ((nint)ui).ToString("X") +
                            " addonScale=" + F(addonScale, "F2") + " areaMapScale=" + F(area.MapScale, "F4") +
                            " pinScreen=(" + F(pin->ScreenX, "F0") + "," + F(pin->ScreenY, "F0") + ") pinWH=(" + F(pin->Width) + "," + F(pin->Height) + ")" +
                            " origin=(" + F(origin.X, "F0") + "," + F(origin.Y, "F0") + ")" +
                            " clip=(" + F(min.X, "F0") + "," + F(min.Y, "F0") + ")-(" + F(max.X, "F0") + "," + F(max.Y, "F0") + ")" +
                            " scale=" + F(scale, "F4") + " mapXY=(" + F(area.X) + "," + F(area.Y) + ")");
            }
            if (!float.IsFinite(scale) || scale < 0.01f || scale > 100f)
            {
                if (logNow) diag.Append(" area: invalid scale, skip");
                return 0;
            }
            var draw = ImGui.GetForegroundDrawList();
            draw.PushClipRect(min, max, true);
            var self = new Vector2(localPos.X, localPos.Z);
            var drawn = 0;
            foreach (var d in dots)
            {
                var p = origin + (new Vector2(d.Pos.X, d.Pos.Z) - self) * scale;
                draw.AddCircleFilled(p, 4f, d.Color, 8);
                draw.AddCircle(p, 4f, 0xFF000000u, 0, 1f);
                drawn++;
            }
            draw.PopClipRect();
            if (logNow) diag.Append(" areaDrawn=" + drawn);
            return drawn;
        }
        catch (Exception ex)
        {
            if (logNow) diag.Append("\n[DIAG][MAP] area EX: " + ex.Message);
            return 0;
        }
    }
}
