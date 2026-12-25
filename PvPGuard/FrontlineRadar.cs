using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using FFXIVClientStructs.FFXIV.Component.GUI;
using FFXIVClientStructs.STD;
using Lumina.Excel.Sheets;
using ObjectKind = Dalamud.Game.ClientState.Objects.Enums.ObjectKind;
using TerritoryType = Lumina.Excel.Sheets.TerritoryType;

namespace PvPGuard;

/// <summary>Frontline enemy minimap overlay, ported from 0xPvpPlugin/FrontlineRadar + Radar.</summary>
public sealed unsafe class FrontlineRadar : IDisposable
{
    public static readonly (byte Id, string Abbr, string Name, byte Role)[] Jobs =
    {
        (1,  "PLD", "骑士",       1), (2,  "WAR", "战士",       1),
        (3,  "DRK", "暗黑骑士",   1), (4,  "GNB", "绝枪战士",   1),
        (5,  "MNK", "武僧",       3), (6,  "DRG", "龙骑士",     3),
        (7,  "NIN", "忍者",       3), (8,  "SAM", "武士",       3),
        (9,  "RPR", "钐镰客",     3), (10, "VPR", "蝰蛇剑士",   3),
        (11, "BRD", "吟游诗人",   3), (12, "MCH", "机工士",     3),
        (13, "DNC", "舞者",       3), (14, "BLM", "黑魔法师",   3),
        (15, "SMN", "召唤师",     3), (16, "RDM", "赤魔法师",   3),
        (17, "PCT", "绘灵法师",   3), (18, "WHM", "白魔法师",   2),
        (19, "SCH", "学者",       2), (20, "AST", "占星术士",   2),
        (21, "SGE", "贤者",       2),
    };

    private readonly Plugin plugin;
    private readonly Dictionary<uint, ushort> sizeFactorDict;
    private readonly List<(Vector3 pos, string label, uint color)> dots = new();
    private Vector2? mapOrigin;
    private readonly Vector2[] mapPosSize = new Vector2[2];
    private float globalUiScale = 1f;
    private readonly bool canAttackReady;

    private delegate int CanAttackDelegate(int arg, nint objectAddress);
    private CanAttackDelegate? canAttack;
    private const string CanAttackSignature =
        "48 89 5C 24 ?? 57 48 83 EC 20 48 8B DA 8B F9 E8 ?? ?? ?? ?? 4C 8B C3";

    private float MapScale => *(float*)((byte*)MapAddon + 956);
    private AtkUnitBase* MapAddon => Plugin.GameGui.GetAddonByName<AtkUnitBase>("AreaMap", 1);
    private float WorldToMapScale =>
        MapScale * (sizeFactorDict.TryGetValue(Plugin.ClientState.TerritoryType, out var sf) ? sf : 100f) / 100f * globalUiScale;

    public FrontlineRadar(Plugin plugin)
    {
        this.plugin = plugin;
        sizeFactorDict = Plugin.DataManager.GetExcelSheet<TerritoryType>()!
            .ToDictionary(r => r.RowId, r => r.Map.Value.SizeFactor);
        try
        {
            canAttack = Marshal.GetDelegateForFunctionPointer<CanAttackDelegate>(
                Plugin.SigScanner.ScanText(CanAttackSignature));
            canAttackReady = true;
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "Frontline CanAttack signature unavailable.");
        }
        Plugin.PluginInterface.UiBuilder.Draw += OnDraw;
    }

    public bool Ready => canAttackReady;

    public void Dispose() => Plugin.PluginInterface.UiBuilder.Draw -= OnDraw;

    private void OnDraw()
    {
        dots.Clear();
        var cfg = plugin.Configuration;
        if (!cfg.FrontlineRadarEnabled || canAttack == null) return;
        if (Plugin.ObjectTable.LocalPlayer is not { } local || !Plugin.ClientState.IsPvP) return;
        if (Plugin.Condition[ConditionFlag.BetweenAreas] || Plugin.Condition[ConditionFlag.BetweenAreas51]) return;

        foreach (var o in Plugin.ObjectTable)
        {
            if (o == null || o.EntityId == local.EntityId || o.ObjectKind != ObjectKind.Pc) continue;
            try
            {
                if (canAttack(142, o.Address) != 1) continue;
                var ch = (Character*)o.Address;
                var jobId = ch->ClassJob;
                if (cfg.FrontlineJobFilterEnabled && !cfg.FrontlineFilteredJobs.Contains(jobId)) continue;

                var job = Jobs.FirstOrDefault(j => j.Id == jobId);
                var label = cfg.FrontlineShowJob && job.Abbr != null ? job.Abbr : string.Empty;
                uint color = job.Role switch
                {
                    1 => 0xFFE6C96Au, // tank
                    2 => 0xFF6BE6A0u, // healer
                    3 => 0xFF6A8CFFu, // dps
                    _ => 0xFFFFFFFFu,
                };
                dots.Add((o.Position, label, color));
            }
            catch { }
        }
        var me = new Vector2(local.Position.X, local.Position.Z);

        // Independent radar window (always works, no dependency on AreaMap node layout).
        DrawRadarWindow(me, cfg.FrontlineRadarRange);

        // Also overlay the in-game minimap if its anchor is found.
        RefreshMapOrigin();
        if (mapOrigin is { } origin && origin != Vector2.Zero)
        {
            var draw = ImGui.GetBackgroundDrawList(ImGui.GetMainViewport());
            draw.PushClipRect(mapPosSize[0], mapPosSize[1]);
            foreach (var d in dots)
            {
                var p = origin + (new Vector2(d.pos.X, d.pos.Z) - me) * WorldToMapScale;
                DrawMapTextDot(draw, p, d.label, d.color);
            }
            draw.PopClipRect();
        }
    }

    private void DrawRadarWindow(Vector2 me, float range)
    {
        ImGui.SetNextWindowSize(new Vector2(240, 260), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowBgAlpha(0.55f);
        if (!ImGui.Begin("敌人雷达###statushelper_radar",
                ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoCollapse))
            return;
        var draw = ImGui.GetWindowDrawList();
        var rectMin = ImGui.GetWindowContentRegionMin() + ImGui.GetWindowPos();
        var rectMax = ImGui.GetWindowContentRegionMax() + ImGui.GetWindowPos();
        var center = (rectMin + rectMax) * 0.5f;
        var radius = MathF.Min(rectMax.X - rectMin.X, rectMax.Y - rectMin.Y) * 0.5f - 6f;
        if (radius > 10f)
        {
            draw.AddCircleFilled(center, radius, 0x55000000u, 32);
            draw.AddCircle(center, radius, 0x88FFFFFFu, 0, 1f);
            for (var i = 1; i <= 3; i++)
                draw.AddCircle(center, radius * i / 4f, 0x44FFFFFFu, 0, 1f);
            draw.AddLine(center + new Vector2(-radius, 0), center + new Vector2(radius, 0), 0x44FFFFFFu, 1f);
            draw.AddLine(center + new Vector2(0, -radius), center + new Vector2(0, radius), 0x44FFFFFFu, 1f);
        }
        var scale = radius / MathF.Max(range, 1f);
        foreach (var d in dots)
        {
            var delta = new Vector2(d.pos.X, d.pos.Z) - me;
            var dist = delta.Length();
            if (dist > range) continue;
            var p = center + delta * scale;
            DrawMapTextDot(draw, p, d.label, d.color);
        }
        draw.AddCircleFilled(center, 4f, 0xFF00FF00u, 8);
        ImGui.End();
    }

    private void RefreshMapOrigin()
    {
        mapOrigin = null;
        var addon = MapAddon;
        if (addon == null || !addon->IsVisible) return;
        globalUiScale = addon->Scale;
        if (addon->UldManager.NodeListCount <= 4) return;
        var ptr = (AtkComponentNode*)addon->UldManager.NodeList[3];
        var node = ptr->AtkResNode;
        if (ptr->Component->UldManager.NodeListCount < 233) return;
        for (var i = 6; i < ptr->Component->UldManager.NodeListCount - 1; i++)
        {
            var child = ptr->Component->UldManager.NodeList[i];
            if (!child->IsVisible()) continue;
            var ptr2 = (AtkComponentNode*)child;
            var ptr3 = (AtkImageNode*)ptr2->Component->UldManager.NodeList[4];
            string? text = null;
            if (ptr3->PartsList != null && ptr3->PartId <= ptr3->PartsList->PartCount)
            {
                var uldAsset = ptr3->PartsList->Parts[(int)ptr3->PartId].UldAsset;
                if (uldAsset->AtkTexture.TextureType == TextureType.Resource)
                {
                    StdString fileName = uldAsset->AtkTexture.Resource->TexFileResourceHandle->ResourceHandle.FileName;
                    text = Path.GetFileName(fileName.ToString());
                }
            }
            if (text != "060443.tex" && text != "060443_hr1.tex") continue;
            var node2 = ((AtkComponentNode*)child)->AtkResNode;
            var addonPos = new Vector2(addon->X, addon->Y);
            var vp = ImGui.GetMainViewport().Pos;
            mapOrigin = vp + addonPos +
                (new Vector2(node.X, node.Y) + new Vector2(node2.X, node2.Y) + new Vector2(node2.OriginX, node2.OriginY)) * globalUiScale;
            mapPosSize[0] = vp + addonPos + new Vector2(node.X, node.Y) * globalUiScale;
            mapPosSize[1] = vp + addonPos + new Vector2(node.X, node.Y) +
                new Vector2(node.Width, node.Height) * globalUiScale;
            break;
        }
    }

    private static void DrawMapTextDot(ImDrawListPtr draw, Vector2 pos, string text, uint fg, uint bg = 0xFF000000u)
    {
        if (!string.IsNullOrEmpty(text))
        {
            var sz = ImGui.CalcTextSize(text);
            var t = pos - new Vector2(sz.X / 2f, 0f);
            draw.AddText(t + new Vector2(-1, -1), bg, text);
            draw.AddText(t + new Vector2(1, -1), bg, text);
            draw.AddText(t + new Vector2(-1, 1), bg, text);
            draw.AddText(t + new Vector2(1, 1), bg, text);
            draw.AddText(t, fg, text);
        }
        draw.AddCircleFilled(pos, 4f, fg, 8);
        draw.AddCircle(pos, 4f, bg, 0, 1f);
    }
}
