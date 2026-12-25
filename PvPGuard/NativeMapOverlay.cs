using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace PvPGuard;

/// <summary>
/// Draws hostile PvP players directly onto the game's native NaviMap (top-right minimap)
/// and AreaMap (M key) using foreground draw lists, so the game UI never covers the dots.
/// </summary>
public sealed unsafe class NativeMapOverlay : IDisposable
{
    private readonly Plugin plugin;
    private readonly System.Collections.Generic.List<(Vector3 Pos, uint Color, string Label)> dots = new();

    public NativeMapOverlay(Plugin plugin)
    {
        this.plugin = plugin;
        Plugin.PluginInterface.UiBuilder.Draw += OnDraw;
    }

    public void Dispose() => Plugin.PluginInterface.UiBuilder.Draw -= OnDraw;

    private void OnDraw()
    {
        dots.Clear();
        var cfg = plugin.Configuration;
        if (!cfg.NativeMapOverlayEnabled) return;
        if (Plugin.ClientState.LocalPlayer is not { } local || !Plugin.ClientState.IsPvP) return;
        if (Plugin.Condition[ConditionFlag.BetweenAreas] || Plugin.Condition[ConditionFlag.BetweenAreas51]) return;

        foreach (var obj in Plugin.ObjectTable)
        {
            if (obj is not IBattleChara bc || obj.EntityId == local.EntityId) continue;
            if (bc.CurrentHp <= 0 || bc.MaxHp <= 0) continue;
            var ch = (Character*)bc.Address;
            if (ch == null || !ch->IsHostile) continue;
            if (ch->IsPartyMember || ch->IsAllianceMember || ch->IsFriend) continue;
            dots.Add((bc.Position, 0xFF3B6EFFu, string.Empty));
        }
        if (dots.Count == 0) return;

        DrawNaviMap();
        DrawAreaMap(local.Position);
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

    private void DrawNaviMap()
    {
        var addon = (AddonNaviMap*)Plugin.GameGui.GetAddonByName("_NaviMap", 1);
        if (addon == null || !addon->IsVisible || addon->NaviMap.PlayerPin == null) return;
        ref var map = ref addon->NaviMap;
        var scaling = map.MarkerPositionScaling * map.MarkerRadiusScale;
        if (!float.IsFinite(scaling) || scaling <= 0f) return;
        var half = new Vector2(map.Width, map.Height);
        if (half.X <= 0f || half.Y <= 0f) return;

        var center = new Vector2(map.X, map.Y);
        var rotation = !map.NorthLockedUp && map.CompassFrame != null ? map.CompassFrame->Rotation : 0f;
        var transform = Matrix3x2.CreateRotation(rotation);
        var parent = map.PlayerPin->AtkResNode.ParentNode;
        var screenCenter = new Vector2(addon->X, addon->Y) + GetNodeOffset(parent) * addon->Scale;
        var radius = MathF.Min(half.X, half.Y);
        var draw = ImGui.GetForegroundDrawList();
        foreach (var d in dots)
        {
            var offset = Vector2.TransformNormal((new Vector2(d.Pos.X, d.Pos.Z) - center) * scaling, transform);
            if (offset.Length() > radius - 4f) continue;
            var p = screenCenter + offset;
            draw.AddCircleFilled(p, 3.5f, d.Color, 8);
            draw.AddCircle(p, 3.5f, 0xFF000000u, 0, 1f);
        }
    }

    private void DrawAreaMap(Vector3 localPos)
    {
        var addon = Plugin.GameGui.GetAddonByName<AtkUnitBase>("AreaMap", 1);
        if (addon == null || !addon->IsVisible) return;
        var mapScale = *(float*)((byte*)addon + 956);
        if (!float.IsFinite(mapScale) || mapScale <= 0f) return;
        var uiScale = addon->Scale;
        if (addon->UldManager.NodeListCount <= 4) return;
        var ptr = (AtkComponentNode*)addon->UldManager.NodeList[3];
        var node = ptr->AtkResNode;
        if (ptr->Component->UldManager.NodeListCount < 233) return;
        var territory = Plugin.ClientState.TerritoryType;
        var sf = Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>()?.GetRow(territory).Map.Value.SizeFactor ?? 100f;
        var scale = mapScale * sf / 100f * uiScale;
        var me = new Vector2(localPos.X, localPos.Z);
        var vp = ImGui.GetMainViewport().Pos;
        var addonPos = new Vector2(addon->X, addon->Y);

        for (var i = 6; i < ptr->Component->UldManager.NodeListCount - 1; i++)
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
            }
            draw.PopClipRect();
            break;
        }
    }
}
