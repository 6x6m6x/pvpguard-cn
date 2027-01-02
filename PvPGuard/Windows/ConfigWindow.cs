using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Interface.Windowing;
using Dalamud.Bindings.ImGui;

namespace PvPGuard.Windows;

public sealed class ConfigWindow : Window
{
    private readonly Plugin plugin;
    private int selectedTab;

    private static readonly string[] Tabs = { "防护", "一键防武士", "自动恢复", "战斗增强", "地图显示", "状态表" };
    private static readonly Vector4 DrBlue = new(0.22f, 0.56f, 0.92f, 1f);
    private static readonly Vector4 DrBlueHover = new(0.36f, 0.68f, 1f, 1f);
    private static readonly Vector4 DrBlueActive = new(0.16f, 0.44f, 0.76f, 1f);

    private static readonly string[] JobNames = {
        "自动（当前职业）", "骑士 PLD", "武僧 MNK", "战士 WAR", "龙骑 DRG", "诗人 BRD",
        "白魔 WHM", "黑魔 BLM", "召唤 SMN", "学者 SCH", "忍者 NIN", "机工 MCH",
        "黑骑 DRK", "占星 AST", "武士 SAM", "赤魔 RDM", "枪刃 GNB", "舞者 DNC",
        "钐镰 RPR", "贤者 SGE", "蝰蛇 VPR", "绘灵 PCT"
    };
    private static readonly uint[][] JobShieldIds = {
        new uint[]{}, new uint[]{29067,29066}, new uint[]{29482}, new uint[]{29082}, new uint[]{}, new uint[]{},
        new uint[]{29227,29240}, new uint[]{}, new uint[]{29670,29292}, new uint[]{29232}, new uint[]{29511}, new uint[]{29126},
        new uint[]{29093}, new uint[]{29243}, new uint[]{29536}, new uint[]{29695,29696}, new uint[]{29697}, new uint[]{},
        new uint[]{29552}, new uint[]{29256}, new uint[]{}, new uint[]{}
    };
    private static readonly uint[][] JobHealIds = {
        new uint[]{}, new uint[]{}, new uint[]{29482}, new uint[]{29082}, new uint[]{}, new uint[]{},
        new uint[]{29224,29225}, new uint[]{}, new uint[]{}, new uint[]{29232}, new uint[]{29508}, new uint[]{29129},
        new uint[]{}, new uint[]{29254}, new uint[]{29536}, new uint[]{}, new uint[]{29697}, new uint[]{29429},
        new uint[]{}, new uint[]{29258,29256}, new uint[]{}, new uint[]{}
    };

    public ConfigWindow(Plugin plugin) : base("懒羊羊插件###StatusHelper-Cfg")
    {
        this.plugin = plugin;
        Size = new Vector2(820, 520);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(680, 420) };
        Flags = ImGuiWindowFlags.NoScrollbar;
    }

    public override void Draw()
    {
        var cfg = plugin.Configuration;
        DrawSidebar();
        ImGui.SameLine();
        ImGui.BeginChild("DRContent", new Vector2(0, 0), false, ImGuiWindowFlags.NoScrollbar);
        {
            ImGui.Dummy(new Vector2(1f, 10f));
            switch (selectedTab)
            {
                case 0: DrawProtection(cfg); break;
                case 1: DrawAntiSamurai(cfg); break;
                case 2: DrawRecovery(cfg); break;
                case 3: DrawCombat(cfg); break;
                case 4: DrawMap(cfg); break;
                case 5: DrawStatusTable(cfg); break;
            }
        }
        ImGui.EndChild();
    }

    private void DrawSidebar()
    {
        ImGui.BeginChild("DRSidebar", new Vector2(188f, 0f), false, ImGuiWindowFlags.NoScrollbar);
        {
            ImGui.Dummy(new Vector2(1f, 18f));
            var startX = ImGui.GetCursorPosX();
            var availW = ImGui.GetContentRegionAvail().X;
            var title = "懒羊羊插件";
            ImGui.SetCursorPosX(startX + (availW - ImGui.CalcTextSize(title).X) / 2f);
            ImGui.TextColored(DrBlue, title);
            var ver = "[" + (typeof(Plugin).Assembly.GetName().Version?.ToString(3) ?? "?") + "]";
            ImGui.SetCursorPosX(startX + (availW - ImGui.CalcTextSize(ver).X) / 2f);
            ImGui.TextDisabled(ver);
            ImGui.Dummy(new Vector2(1f, 14f));

            for (var i = 0; i < Tabs.Length; i++)
            {
                if (DrawNavButton(Tabs[i], selectedTab == i, ImGui.GetContentRegionAvail().X))
                    selectedTab = i;
                ImGui.Spacing();
            }
        }
        ImGui.EndChild();
    }

    private static bool DrawNavButton(string text, bool selected, float width)
    {
        ImGui.PushStyleColor(ImGuiCol.Button, selected ? ImGui.GetColorU32(DrBlue) : ImGui.GetColorU32(ImGuiCol.FrameBg));
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, ImGui.GetColorU32(DrBlueHover));
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, ImGui.GetColorU32(DrBlueActive));
        var clicked = ImGui.Button(text, new Vector2(width, 30f));
        ImGui.PopStyleColor(3);
        return clicked;
    }

    private static void Section(string title)
    {
        ImGui.TextColored(DrBlue, title);
        ImGui.Separator();
        ImGui.Spacing();
    }

    private void Toggle2(string label, bool value, Action<bool> setter, string? tip = null)
    {
        var v = value;
        if (ImGui.Checkbox(label, ref v))
        {
            setter(v);
            plugin.Configuration.Save();
        }
        if (tip != null)
        {
            ImGui.SameLine();
            HelpMarker(tip);
        }
    }

    private void DrawProtection(Configuration cfg)
    {
        Section("防护");
        Toggle2("防击退 / 免位移", cfg.AntiKnockback, v => cfg.AntiKnockback = v, "拦截游戏击退函数，免疫 DK 马桶、战士死斗等吸引/击退位移。");
        Toggle2("防异常状态", cfg.AntiStatus, v => cfg.AntiStatus = v, "清除眩晕/束缚/沉默/加重/易伤等表内异常；已排除 DoT 与崩破 3202。");
        Toggle2("仅在 PvP 区域生效", cfg.PvPOnly, v => cfg.PvPOnly = v, "勾选后只在战场/PvP 区域生效。");
        Toggle2("显示状态指示器", cfg.ShowIndicator, v => cfg.ShowIndicator = v);
        Toggle2("忽略魅惑/恐惧强制动作", cfg.IgnoreCharmFear, v => cfg.IgnoreCharmFear = v);
        Toggle2("诊断日志（排查用）", cfg.DiagnosticLog, v => cfg.DiagnosticLog = v,
            "开关 [DIAG] 日志：状态屏蔽/条件位/强制移动/击退/地图雷达。打一把后把 dalamud.log 里 [DIAG] 行发给作者定位问题。");
    }

    private void DrawAntiSamurai(Configuration cfg)
    {
        Section("一键防武士");
        Toggle2("启用一键防武士", cfg.AntiSamurai, v => cfg.AntiSamurai = v,
            "标记开地天的武士；吃到崩破(3202)瞬间自动上护盾抵消斩铁剑即死判定。");
        if (!cfg.AntiSamurai) return;
        ImGui.Indent(14f);
        Toggle2("标记地天武士", cfg.MarkDitian, v => cfg.MarkDitian = v);
        var col = cfg.DitianMarkColor;
        if (col == null || col.Length < 4) col = new float[] { 1f, 0.42f, 0.08f, 1f };
        var c4 = new Vector4(col[0], col[1], col[2], col[3]);
        if (ImGui.ColorEdit4("标记颜色", ref c4))
        {
            cfg.DitianMarkColor = new float[] { c4.X, c4.Y, c4.Z, c4.W };
            cfg.Save();
        }
        Toggle2("地天武士不可选中", cfg.BlockTargetDitian, v => cfg.BlockTargetDitian = v,
            "自动选敌与Tab/残留选中跳过带地天(1240)的武士；每帧取消残留选中（手选的目标除外）。白魔(24)/学者(28)/贤者(40)为白名单：不屏蔽地天武士，可调戏武士。手选目标权限高于所有自动选择。");
        Toggle2("自然的祝福反制斩铁剑(白魔)", cfg.AutoMiracleSamurai, v => cfg.AutoMiracleSamurai = v,
            "仅白魔(特职24)：武士释放斩铁剑(29537)的瞬间自动对其释放自然的祝福(29228)，使其变形失控丢失斩铁剑。白魔同时加入白名单（不屏蔽地天武士）。");
        Toggle2("魔弹射手防护", cfg.AutoGuardMachinist, v => cfg.AutoGuardMachinist = v,
            "敌方机工读条魔弹射手(29415)且目标是你时，自动进入防御(29054)硬吃 LB。");
        DrawJobSelector(cfg);
        ImGui.Unindent(14f);
    }

    private void DrawRecovery(Configuration cfg)
    {
        Section("自动恢复");
        Toggle2("自动净化（仅自身）", cfg.AutoPurify, v => cfg.AutoPurify = v,
            "吃到眩晕/加重/止步/沉默/冻结/自然的奇迹时自动施放净化(29056)，目标恒为自身，2000MP，4s CD。");
        Toggle2("低血量自动回血（仅自身）", cfg.AutoHeal, v => cfg.AutoHeal = v,
            "单纯回血：优先职业治疗技能，回退 PvP 自愈(29711)，不使用军用圣灵药。");
        if (!cfg.AutoHeal) return;
        ImGui.Indent(14f);
        var thresh = cfg.AutoHealThreshold;
        if (ImGui.SliderFloat("恢复血量阈值", ref thresh, 0f, 100f, "%.0f%%"))
        {
            cfg.AutoHealThreshold = thresh;
            cfg.Save();
        }
        DrawJobSelector(cfg);
        ImGui.Unindent(14f);
    }

    private void DrawCombat(Configuration cfg)
    {
        Section("战斗增强");
        Toggle2("自动中断咏唱", cfg.AutoCancelCast, v => cfg.AutoCancelCast = v, "读条目标死亡或消失时自动 CancelCast，200ms 节流。");
        Toggle2("取消技能后摇（含极限技）", cfg.NoBackswing, v => cfg.NoBackswing = v, "ReceiveActionEffect 回执与每帧均将 AnimationLock 清零，含 LB 后摇。与「三插」互斥。");
        Toggle2("三插（动画锁 0.15s）", cfg.TripleWeave, v => cfg.TripleWeave = v, "将 AnimationLock 压到 0.15s 实现 GCD 内三插。");

        ImGui.Spacing();
        Section("移动与判定");
        DrawSliderToggle("移动速度", cfg.SpeedAdjust, v => { cfg.SpeedAdjust = v && cfg.SpeedAdd > 0f; },
            () => cfg.SpeedAdd, v => { cfg.SpeedAdd = v; if (v > 0f) cfg.SpeedAdjust = true; }, 0f, 20f, "%.3f",
            ("0", 0f), ("0.125", 0.125f), ("0.25", 0.25f), ("0.35", 0.35f));
        DrawSliderToggle("技能释放距离", cfg.ActionRangeExtend, v => { cfg.ActionRangeExtend = v && cfg.ActionRangeAdd > 0f; },
            () => cfg.ActionRangeAdd, v => { cfg.ActionRangeAdd = v; if (v > 0f) cfg.ActionRangeExtend = true; }, 0f, 20f, "%.1f",
            ("归零", 0f), ("2", 2f), ("5", 5f), ("20", 20f));
        DrawSliderToggle("目标判定半径", cfg.ActorRadiusExtend, v => { cfg.ActorRadiusExtend = v && cfg.ActorRadiusAdd > 0f; },
            () => cfg.ActorRadiusAdd, v => { cfg.ActorRadiusAdd = v; if (v > 0f) cfg.ActorRadiusExtend = true; }, 0f, 5f, "%.1f");

        ImGui.Spacing();
        Section("选敌");
        Toggle2("自动选中血量低的敌方", cfg.AutoSelectLowHp, v => cfg.AutoSelectLowHp = v,
            "分层优先级：①勾选职业(血量最低) → ②未保护的龙骑/舞者 → ③未保护的远程职业 → ④就近兜底。地图物件永不入选；被标记过(防御/地天/被保护)的目标永久拒绝并自动切换到下一位。手选目标(点击/Tab)权限最高；自动选敌仅在目标为空/死亡时补选，施法/动作中绝不切换（v1.1.50 防打断技能）。");

        if (cfg.AutoSelectLowHp)
        {
            ImGui.TextUnformatted("自动索敌职业（多选，仅第①层生效）：");
            ImGui.Indent(14f);
            (string Name, uint Id)[] jobList =
            {
                ("骑士",19),("战士",21),("暗黑",32),("绝枪",37),
                ("白魔",24),("学者",28),("占星",33),("贤者",40),
                ("武僧",20),("龙骑",22),("忍者",30),("武士",34),("镰刀",39),("蛇剑",41),
                ("吟游",23),("机工",31),("舞者",38),
                ("黑魔",25),("召唤",27),("赤魔",35),("画家",42),
            };
            cfg.AutoTargetJobIds ??= new List<uint>();
            for (var i = 0; i < jobList.Length; i++)
            {
                if (i % 6 != 0) ImGui.SameLine();
                var on = cfg.AutoTargetJobIds.Contains(jobList[i].Id);
                if (ImGui.Checkbox(jobList[i].Name, ref on))
                {
                    if (on) cfg.AutoTargetJobIds.Add(jobList[i].Id);
                    else cfg.AutoTargetJobIds.Remove(jobList[i].Id);
                    cfg.Save();
                }
            }
            ImGui.Unindent(14f);
        }
        if (cfg.AutoSelectLowHp)
        {
            var thresh = cfg.AutoSelectHpThreshold * 100f;
            if (ImGui.SliderFloat("血量阈值", ref thresh, 0f, 100f, "%.0f%%"))
            {
                cfg.AutoSelectHpThreshold = thresh / 100f;
                cfg.Save();
            }
            var range = cfg.AutoSelectRange;
            if (ImGui.SliderFloat("选敌距离", ref range, 5f, 100f, "%.0fm"))
            {
                cfg.AutoSelectRange = range;
                cfg.Save();
            }
        }
    }

    private void DrawSliderToggle(string label, bool enabled, Action<bool> setEnabled,
        Func<float> getVal, Action<float> setVal, float min, float max, string fmt,
        params (string Text, float Value)[] presets)
    {
        var e = enabled;
        if (ImGui.Checkbox(label, ref e))
        {
            setEnabled(e);
            plugin.Configuration.Save();
        }
        var v = getVal();
        if (ImGui.SliderFloat("##" + label, ref v, min, max, fmt))
        {
            setVal(v);
            plugin.Configuration.Save();
        }
        foreach (var (text, val) in presets)
        {
            ImGui.SameLine();
            if (ImGui.Button(text))
            {
                setVal(val);
                plugin.Configuration.Save();
            }
        }
    }

    private void DrawMap(Configuration cfg)
    {
        Section("地图显示");
        Toggle2("屏幕显示敌方龙骑/舞者", cfg.NativeMapOverlayEnabled, v => cfg.NativeMapOverlayEnabled = v,
            "仅在敌方龙骑士/舞者头顶画圈与距离（屏幕锚定，不会漂移）；PvP 区域内生效。");
    }

    private void DrawStatusTable(Configuration cfg)
    {
        Section("状态表");
        ImGui.TextWrapped($"当前拦截 {cfg.BlockedStatusIds.Count} 项异常状态（已排除持续掉血 DoT 与崩破 3202）。");
        if (ImGui.CollapsingHeader("查看全部 ID"))
            ImGui.TextWrapped(string.Join(", ", cfg.BlockedStatusIds));
    }

    private void DrawJobSelector(Configuration cfg)
    {
        var idx = cfg.SelectedJobIndex;
        if (idx < 0 || idx >= JobNames.Length) idx = 0;
        if (ImGui.Combo("职业", ref idx, JobNames, JobNames.Length))
        {
            cfg.SelectedJobIndex = idx;
            cfg.ShieldActionIds = string.Join(",", JobShieldIds[idx]);
            cfg.HealActionIds = string.Join(",", JobHealIds[idx]);
            cfg.Save();
        }
    }

    private static void HelpMarker(string text)
    {
        ImGui.TextDisabled("(?)");
        if (!ImGui.IsItemHovered()) return;
        ImGui.BeginTooltip();
        ImGui.PushTextWrapPos(ImGui.GetFontSize() * 35f);
        ImGui.TextUnformatted(text);
        ImGui.PopTextWrapPos();
        ImGui.EndTooltip();
    }
}
