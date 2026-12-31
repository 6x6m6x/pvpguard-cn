using System;
using System.Collections.Generic;
using System.Numerics;
using System.Text;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace PvPGuard;

/// <summary>
/// Draws hostile PvP players directly onto the game's native NaviMap (top-right minimap)
/// and AreaMap (M key) using foreground draw lists, so the game UI never covers the dots.
/// Enemy detection: Frontline uses CharacterData.Battalion (different battalion = enemy),
/// fallback to Character.IsHostile outside Frontline. All steps emit [DIAG][MAP] logs.
/// </summary>
public sealed unsafe class NativeMapOverlay : IDisposable
{
    private readonly Plugin plugin;
    private readonly List<(Vector3 Pos, uint Color, string Label)> dots = new();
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
        var localCh = (Character*)local.Address;
        var localBat = localCh != null ? localCh->CharacterData.Battalion : (byte)0;

        int objTotal = 0, charaTotal = 0, pcTotal = 0, nonPc = 0, dead = 0, partyCnt = 0;
        int hostileFlagCnt = 0, diffBatCnt = 0, samples = 0;
        foreach (var obj in Plugin.ObjectTable)
        {
            objTotal++;
            if (obj is not IBattleChara bc) continue;
            charaTotal++;
            if (bc.EntityId == local.EntityId) continue;
            var isPc = (int)obj.ObjectKind == 1; // Dalamud ObjectKind.Pc
            if (!isPc) { nonPc++; continue; }
            pcTotal++;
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
            var enemy = hpOk && !party && (diffBat || (hostileFlag && !friend));
            if (logNow && samples < 6)
            {
                samples++;
                diag.Append("\n[DIAG][MAP] obj objKind=" + (int)obj.ObjectKind +
                            " eid=0x" + bc.EntityId.ToString("X") +
                            " hp=" + bc.CurrentHp + "/" + bc.MaxHp +
                            " hostileFlag=" + hostileFlag + " bat=" + bat + " localBat=" + localBat +
                            " party=" + party + " friend=" + friend + " diffBat=" + diffBat + " enemy=" + enemy +
                            " dist=" + F(Vector3.Distance(local.Position, bc.Position), "F0") + "m");
            }
            if (!hpOk) { dead++; continue; }
            if (party) { partyCnt++; continue; }
            if (!enemy) continue;
            dots.Add((bc.Position, EnemyDotColor, string.Empty));
        }

        if (logNow)
        {
            diag.Append("\n[DIAG][MAP] frame pvp=" + isPvp + " terr=" + Plugin.ClientState.TerritoryType +
                        " objects=" + objTotal + " charas=" + charaTotal + " pcs=" + pcTotal + " nonPc=" + nonPc +
                        " dead=" + dead + " party=" + partyCnt + " hostileFlag=" + hostileFlagCnt +
                        " batDiff=" + diffBatCnt + " dots=" + dots.Count + " localBat=" + localBat +
                        " pos=(" + F(local.Position.X) + "," + F(local.Position.Z) + ")");
        }

        if (!isPvp || dots.Count == 0)
        {
            if (logNow) Plugin.LogDiag(diag.ToString().TrimStart('\n'));
            return;
        }

        var naviDrawn = DrawNaviMap(logNow);
        var areaDrawn = DrawAreaMap(local.Position, logNow);
        if (logNow)
        {
            diag.Append("\n[DIAG][MAP] result drawnNavi=" + naviDrawn + " drawnArea=" + areaDrawn);
            Plugin.LogDiag(diag.ToString().TrimStart('\n'));
        }
    }

    private static Vector2 GetNodeOffset(AtkResNode* node)
    {
        float x = 0f, y = 0f;
        for (var cur = node; cur != null; cur = cur->ParentNode)
        {
            x += cur->X;
            y += cur->Y;
        }
        return new Vector2(x, y);
    }

    private int DrawNaviMap(bool logNow)
    {
        try
        {
            var addon = (AddonNaviMap*)Plugin.GameGui.GetAddonByName("_NaviMap", 1).Address;
            if (addon == null)
            {
                if (logNow) diag.Append("\n[DIAG][MAP] navi: addon=null");
                return 0;
            }
            if (!addon->IsVisible)
            {
                if (logNow) diag.Append("\n[DIAG][MAP] navi: addon=0x" + ((nint)addon).ToString("X") + " not visible");
                return 0;
            }
            ref var map = ref addon->NaviMap;
            if (map.PlayerPin == null)
            {
                if (logNow) diag.Append("\n[DIAG][MAP] navi: PlayerPin=null");
                return 0;
            }
            var scaling = map.MarkerPositionScaling * map.MarkerRadiusScale;
            var half = new Vector2(map.Width, map.Height);
            var center = new Vector2(map.X, map.Y);
            var rotation = !map.NorthLockedUp && map.CompassFrame != null ? map.CompassFrame->Rotation : 0f;
            var parent = map.PlayerPin->AtkResNode.ParentNode;
            var nodeOffset = GetNodeOffset(parent);
            var screenCenter = new Vector2(addon->X, addon->Y) + nodeOffset * addon->Scale;
            var radius = MathF.Min(half.X, half.Y);
            if (logNow)
            {
                diag.Append("\n[DIAG][MAP] navi: addon=0x" + ((nint)addon).ToString("X") +
                            " addonXY=(" + F(addon->X, "F0") + "," + F(addon->Y, "F0") + ") scale=" + F(addon->Scale, "F2") +
                            " mapXY=(" + F(map.X) + "," + F(map.Y) + ") wh=(" + F(map.Width) + "," + F(map.Height) + ")" +
                            " markerScale=" + F(map.MarkerPositionScaling, "F4") + " radiusScale=" + F(map.MarkerRadiusScale, "F4") +
                            " scaling=" + F(scaling, "F4") + " northLock=" + map.NorthLockedUp +
                            " compass=0x" + ((nint)map.CompassFrame).ToString("X") + " rot=" + F(rotation, "F2") +
                            " parent=0x" + ((nint)parent).ToString("X") + " nodeOff=(" + F(nodeOffset.X, "F0") + "," + F(nodeOffset.Y, "F0") + ")" +
                            " center=(" + F(screenCenter.X, "F0") + "," + F(screenCenter.Y, "F0") + ") R=" + F(radius, "F0"));
            }
            if (!float.IsFinite(scaling) || scaling <= 0f || half.X <= 0f || half.Y <= 0f) return 0;
            var transform = Matrix3x2.CreateRotation(rotation);
            var draw = ImGui.GetForegroundDrawList();
            var drawn = 0;
            var skipped = 0;
            foreach (var d in dots)
            {
                var offset = Vector2.TransformNormal((new Vector2(d.Pos.X, d.Pos.Z) - center) * scaling, transform);
                if (offset.Length() > radius - 4f) { skipped++; continue; }
                var p = screenCenter + offset;
                draw.AddCircleFilled(p, 3.5f, d.Color, 8);
                draw.AddCircle(p, 3.5f, 0xFF000000u, 0, 1f);
                drawn++;
            }
            if (logNow) diag.Append(" naviDrawn=" + drawn + " naviSkippedRadius=" + skipped);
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
            var addon = Plugin.GameGui.GetAddonByName<AtkUnitBase>("AreaMap", 1);
            if (addon == null)
            {
                if (logNow) diag.Append("\n[DIAG][MAP] area: addon=null");
                return 0;
            }
            if (!addon->IsVisible)
            {
                if (logNow) diag.Append("\n[DIAG][MAP] area: addon=0x" + ((nint)addon).ToString("X") + " not visible");
                return 0;
            }
            var mapScale = *(float*)((byte*)addon + 956);
            var uiScale = addon->Scale;
            var nodeCount = addon->UldManager.NodeListCount;
            if (logNow)
            {
                diag.Append("\n[DIAG][MAP] area: addon=0x" + ((nint)addon).ToString("X") +
                            " addonXY=(" + F(addon->X, "F0") + "," + F(addon->Y, "F0") + ") uiScale=" + F(uiScale, "F2") +
                            " mapScale=" + F(mapScale, "F4") + " nodeCount=" + nodeCount);
            }
            if (!float.IsFinite(mapScale) || mapScale <= 0f) return 0;
            if (nodeCount <= 4) return 0;
            var ptr = (AtkComponentNode*)addon->UldManager.NodeList[3];
            if (ptr == null || ptr->Component == null) return 0;
            var node = ptr->AtkResNode;
            var compCount = ptr->Component->UldManager.NodeListCount;
            if (logNow) diag.Append(" compNodes=" + compCount);
            if (compCount < 233) return 0;
            var territory = Plugin.ClientState.TerritoryType;
            var sf = Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>()?.GetRow(territory).Map.Value.SizeFactor ?? 100u;
            var scale = mapScale * sf / 100f * uiScale;
            var me = new Vector2(localPos.X, localPos.Z);
            var vp = ImGui.GetMainViewport().Pos;
            var addonPos = new Vector2(addon->X, addon->Y);
            var areaDrawn = 0;
            var matched = false;

            for (var i = 6; i < compCount - 1; i++)
            {
                var child = ptr->Component->UldManager.NodeList[i];
                if (child == null || !child->IsVisible()) continue;
                var ptr2 = (AtkComponentNode*)child;
                if (ptr2->Component == null || ptr2->Component->UldManager.NodeListCount <= 4) continue;
                var ptr3 = (AtkImageNode*)ptr2->Component->UldManager.NodeList[4];
                if (ptr3 == null || ptr3->PartsList == null || ptr3->PartId > ptr3->PartsList->PartCount) continue;
                var asset = ptr3->PartsList->Parts[(int)ptr3->PartId].UldAsset;
                if (asset == null || asset->AtkTexture.TextureType != TextureType.Resource) continue;
                var fileName = asset->AtkTexture.Resource->TexFileResourceHandle->ResourceHandle.FileName.ToString();
                var tex = System.IO.Path.GetFileName(fileName);
                if (tex != "060443.tex" && tex != "060443_hr1.tex") continue;
                matched = true;

                var node2 = ptr2->AtkResNode;
                var origin = vp + addonPos +
                    (new Vector2(node.X, node.Y) + new Vector2(node2.X, node2.Y) + new Vector2(node2.OriginX, node2.OriginY)) * uiScale;
                var clipMin = vp + addonPos + new Vector2(node.X, node.Y) * uiScale;
                var clipMax = clipMin + new Vector2(node.Width, node.Height) * uiScale;
                var draw = ImGui.GetForegroundDrawList();
                draw.PushClipRect(clipMin, clipMax, true);
                foreach (var d in dots)
                {
                    var p = origin + (new Vector2(d.Pos.X, d.Pos.Z) - me) * scale;
                    draw.AddCircleFilled(p, 4f, d.Color, 8);
                    draw.AddCircle(p, 4f, 0xFF000000u, 0, 1f);
                    areaDrawn++;
                }
                draw.PopClipRect();
                if (logNow)
                {
                    diag.Append(" matchedTex=" + tex + " texNode=" + i + " node2XY=(" + F(node2.X, "F0") + "," + F(node2.Y, "F0") + ")" +
                                " nodeXY=(" + F(node.X, "F0") + "," + F(node.Y, "F0") + ") wh=(" + F(node.Width) + "," + F(node.Height) + ")" +
                                " origin=(" + F(origin.X, "F0") + "," + F(origin.Y, "F0") + ") refScale=" + F(scale, "F3") + " areaDrawn=" + areaDrawn);
                }
                break;
            }
            if (logNow && !matched) diag.Append(" matchedTex=none areaDrawn=0");
            return areaDrawn;
        }
        catch (Exception ex)
        {
            if (logNow) diag.Append("\n[DIAG][MAP] area EX: " + ex.Message);
            return 0;
        }
    }
}
