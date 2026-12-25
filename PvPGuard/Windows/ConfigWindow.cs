using System;
using System.Numerics;
using Dalamud.Interface.Windowing;
using Dalamud.Bindings.ImGui;

namespace PvPGuard.Windows;

public sealed class ConfigWindow : Window
{
    private readonly Plugin plugin;


    private static readonly string[] JobNames = {
        "自动（当前职业）", "骑士 PLD", "武僧 MNK", "战士 WAR", "龙骑 DRG", "诗人 BRD",
        "白魔 WHM", "黑魔 BLM", "召唤 SMN", "学者 SCH", "忍者 NIN", "机工 MCH",
        "黑骑 DRK", "占星 AST", "武士 SAM", "赤魔 RDM", "枪刃 GNB", "舞者 DNC",
        "钐镰 RPR", "贤者 SGE", "蝰蛇 VPR", "绘灵 PCT"
    };
    private static readonly int[] JobIds = {
        0, 19, 20, 21, 22, 23, 24, 25, 27, 28, 30, 31, 32, 33, 34, 35, 37, 38, 39, 40, 41, 42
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

    public ConfigWindow(Plugin plugin) : base("状态辅助")
    {
        this.plugin = plugin;
        Size = new Vector2(780, 540);
        SizeCondition = ImGuiCond.Always;
    }

    public override void Draw()
    {
        var cfg = plugin.Configuration;

        ImGui.Columns(2, "statushelper_cfg", false);
        ImGui.SetColumnWidth(0, 250f);

        // ── 左列：功能开关 ──
        ImGui.TextColored(new Vector4(0.4f, 1f, 0.6f, 1f), "功能开关");
        ImGui.Separator();

        var antiKb = cfg.AntiKnockback;
        if (ImGui.Checkbox("防击退 / 免位移", ref antiKb))
        {
            cfg.AntiKnockback = antiKb;
            cfg.Save();
        }
        ImGui.SameLine();
        HelpMarker("拦截游戏击退函数，免疫 DK 马桶、战士死斗等吸引/击退位移。");

        var antiStatus = cfg.AntiStatus;
        if (ImGui.Checkbox("防异常状态", ref antiStatus))
        {
            cfg.AntiStatus = antiStatus;
            cfg.Save();
        }
        ImGui.SameLine();
        HelpMarker("清除眩晕/沉睡/束缚/重度/沉默/麻痹/缓速等常见 PvP 异常状态。");

        var pvpOnly = cfg.PvPOnly;
        if (ImGui.Checkbox("仅在 PvP 区域生效", ref pvpOnly))
        {
            cfg.PvPOnly = pvpOnly;
            cfg.Save();
        }
        ImGui.SameLine();
        HelpMarker("勾选后只在战场/PvP 区域生效。");

        var indicator = cfg.ShowIndicator;
        if (ImGui.Checkbox("显示状态指示器", ref indicator))
        {
            cfg.ShowIndicator = indicator;
            cfg.Save();
        }

        var noFall = cfg.NoFallDamage;
        if (ImGui.Checkbox("无摔落伤害", ref noFall))
        {
            cfg.NoFallDamage = noFall;
            cfg.Save();
        }

        var ignoreCharm = cfg.IgnoreCharmFear;
        if (ImGui.Checkbox("忽略魅惑/恐惧强制动作", ref ignoreCharm))
        {
            cfg.IgnoreCharmFear = ignoreCharm;
            cfg.Save();
        }

        ImGui.Separator();

        var autoCancel = cfg.AutoCancelCast;
        if (ImGui.Checkbox("自动中断咏唱", ref autoCancel))
        {
            cfg.AutoCancelCast = autoCancel;
            cfg.Save();
        }
        ImGui.SameLine();
        HelpMarker("读条目标死亡或消失时自动 CancelCast（跳过坐骑/任务道具），200ms 节流。");

        var noBackswing = cfg.NoBackswing;
        if (ImGui.Checkbox("取消技能后摇（含极限技）", ref noBackswing))
        {
            cfg.NoBackswing = noBackswing;
            cfg.Save();
        }
        ImGui.SameLine();
        HelpMarker("每帧清零 ActionManager.AnimationLock，含 LB 与所有技能。与「三插」互斥，优先本项。");

        var triple = cfg.TripleWeave;
        if (ImGui.Checkbox("三插（动画锁 0.15s）", ref triple))
        {
            cfg.TripleWeave = triple;
            cfg.Save();
        }
        ImGui.SameLine();
        HelpMarker("将 AnimationLock 压到 0.15s 实现 GCD 内三插。若已启用 FuckAnimationLock 请二选一。");

        ImGui.Separator();

        var autoPurify = cfg.AutoPurify;
        if (ImGui.Checkbox("自动净化", ref autoPurify))
        {
            cfg.AutoPurify = autoPurify;
            cfg.Save();
        }
        ImGui.SameLine();
        HelpMarker("仅对自己：吃到眩晕/加重/止步/沉默/冻结/自然的奇迹时自动施放净化(29056)，目标恒为自身，2000MP，4s CD。");

        var autoHeal = cfg.AutoHeal;
        if (ImGui.Checkbox("低血量自动回血", ref autoHeal))
        {
            cfg.AutoHeal = autoHeal;
            cfg.Save();
        }
        ImGui.SameLine();
        HelpMarker("单纯回血（仅自身）：血量低于阈值时优先用配置的治疗技能，回退 PvP 自愈(29711)，不使用军用圣灵药。");

        var antiSamurai = cfg.AntiSamurai;
        if (ImGui.Checkbox("一键防武士", ref antiSamurai))
        {
            cfg.AntiSamurai = antiSamurai;
            cfg.Save();
        }
        ImGui.SameLine();
        HelpMarker("标记开地天的武士；吃到崩破(3202)瞬间自动上护盾，抵消斩铁剑即死判定。");
        if (antiSamurai)
        {
            ImGui.Indent(16f);
            var markDitian = cfg.MarkDitian;
            if (ImGui.Checkbox("标记地天武士", ref markDitian))
            {
                cfg.MarkDitian = markDitian;
                cfg.Save();
            }
            var blockDitian = cfg.BlockTargetDitian;
            if (ImGui.Checkbox("地天武士不可选中", ref blockDitian))
            {
                cfg.BlockTargetDitian = blockDitian;
                cfg.Save();
            }
            ImGui.SameLine();
            HelpMarker("每帧取消对带地天(1240)武士的选中，自动选敌也跳过，避免攻击触发地天反击吃崩破；学者/贤者自动排除（DoT 为主要输出）。");
            var autoGuard = cfg.AutoGuardSamurai;
            if (ImGui.Checkbox("自带防御替代护盾", ref autoGuard))
            {
                cfg.AutoGuardSamurai = autoGuard;
                cfg.Save();
            }
            ImGui.SameLine();
            HelpMarker("改用自动防御(29054)；与护盾技能互斥（防御期间用技能会立即结束防御）。");
            ImGui.Unindent(16f);
        }

        ImGui.NewLine();
        if (ImGui.CollapsingHeader("被拦截的状态 ID"))
            ImGui.TextWrapped(string.Join(", ", cfg.BlockedStatusIds));

        ImGui.NextColumn();

        // ── 右列：数值参数 ──
        ImGui.TextColored(new Vector4(1f, 0.75f, 0.35f, 1f), "数值参数");
        ImGui.Separator();

        var speedOn = cfg.SpeedAdjust;
        if (ImGui.Checkbox("移动速度", ref speedOn))
        {
            cfg.SpeedAdjust = speedOn && cfg.SpeedAdd > 0f;
            cfg.Save();
        }
        ImGui.SameLine();
        ImGui.TextDisabled(plugin.SpeedHookReady ? "[签名已命中]" : "[签名未命中]");
        var speedAdd = cfg.SpeedAdd;
        if (ImGui.SliderFloat("增量##speed", ref speedAdd, 0f, 20f, "%.3f"))
        {
            cfg.SpeedAdd = speedAdd;
            if (speedAdd > 0f && !cfg.SpeedAdjust) cfg.SpeedAdjust = true;
            cfg.Save();
        }
        if (ImGui.Button("0")) { cfg.SpeedAdd = 0f; cfg.SpeedAdjust = false; cfg.Save(); }
        ImGui.SameLine();
        if (ImGui.Button("0.125")) { cfg.SpeedAdd = 0.125f; cfg.SpeedAdjust = true; cfg.Save(); }
        ImGui.SameLine();
        if (ImGui.Button("0.25")) { cfg.SpeedAdd = 0.25f; cfg.SpeedAdjust = true; cfg.Save(); }
        ImGui.SameLine();
        if (ImGui.Button("0.35")) { cfg.SpeedAdd = 0.35f; cfg.SpeedAdjust = true; cfg.Save(); }
        ImGui.SameLine();
        HelpMarker("在原始移速上叠加固定值。过高会触发 90002 强制断线。");

        ImGui.Separator();

        var rangeOn = cfg.ActionRangeExtend;
        if (ImGui.Checkbox("技能释放距离", ref rangeOn))
        {
            cfg.ActionRangeExtend = rangeOn && cfg.ActionRangeAdd > 0f;
            cfg.Save();
        }
        ImGui.SameLine();
        ImGui.TextDisabled(plugin.ActionRangeHookReady ? "[签名已命中]" : "[签名未命中]");
        var rangeAdd = cfg.ActionRangeAdd;
        if (ImGui.SliderFloat("增量##range", ref rangeAdd, 0f, 20f, "%.1f"))
        {
            cfg.ActionRangeAdd = rangeAdd;
            if (rangeAdd > 0f && !cfg.ActionRangeExtend) cfg.ActionRangeExtend = true;
            cfg.Save();
        }
        if (ImGui.Button("归零")) { cfg.ActionRangeAdd = 0f; cfg.ActionRangeExtend = false; cfg.Save(); }
        ImGui.SameLine();
        if (ImGui.Button("2")) { cfg.ActionRangeAdd = 2f; cfg.ActionRangeExtend = true; cfg.Save(); }
        ImGui.SameLine();
        if (ImGui.Button("5")) { cfg.ActionRangeAdd = 5f; cfg.ActionRangeExtend = true; cfg.Save(); }
        ImGui.SameLine();
        if (ImGui.Button("20")) { cfg.ActionRangeAdd = 20f; cfg.ActionRangeExtend = true; cfg.Save(); }

        var radiusOn = cfg.ActorRadiusExtend;
        if (ImGui.Checkbox("目标判定半径", ref radiusOn))
        {
            cfg.ActorRadiusExtend = radiusOn && cfg.ActorRadiusAdd > 0f;
            cfg.Save();
        }
        ImGui.SameLine();
        ImGui.TextDisabled(plugin.ActorRadiusHookReady ? "[签名已命中]" : "[签名未命中]");
        var radiusAdd = cfg.ActorRadiusAdd;
        if (ImGui.SliderFloat("增量##radius", ref radiusAdd, 0f, 5f, "%.1f"))
        {
            cfg.ActorRadiusAdd = radiusAdd;
            if (radiusAdd > 0f && !cfg.ActorRadiusExtend) cfg.ActorRadiusExtend = true;
            cfg.Save();
        }

        ImGui.Separator();

        var autoSelect = cfg.AutoSelectLowHp;
        if (ImGui.Checkbox("自动选中血量低的敌方", ref autoSelect))
        {
            cfg.AutoSelectLowHp = autoSelect;
            cfg.Save();
        }
        ImGui.SameLine();
        HelpMarker("100ms 节流，仅选敌对且非队友/好友、非空血量，排除 1301/1302/3039 保护状态。");
        if (autoSelect)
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

        if (cfg.AutoHeal)
        {
            ImGui.Separator();
            ImGui.TextColored(new Vector4(0.4f, 1f, 0.6f, 1f), "低血量自动回血");
            var thresh = cfg.AutoHealThreshold;
            if (ImGui.SliderFloat("恢复血量阈值", ref thresh, 0f, 100f, "%.0f%%"))
            {
                cfg.AutoHealThreshold = thresh;
                cfg.Save();
            }
            if (cfg.AutoHeal) DrawJobSelector(cfg);
            var hids = cfg.HealActionIds ?? "";
            if (ImGui.InputText("治疗技能 ID", ref hids, 256))
            {
                cfg.HealActionIds = hids;
                cfg.Save();
            }
            ImGui.SameLine();
            HelpMarker("选职业后自动填入该职业 PvP 治疗技能；留空则只用 PvP 自愈(29711)，不用军用圣灵药。");
        }

        if (cfg.AntiSamurai)
        {
            ImGui.Separator();
            ImGui.TextColored(new Vector4(1f, 0.42f, 0.08f, 1f), "一键防武士");
            if (!cfg.AutoGuardSamurai)
            {
                DrawJobSelector(cfg);
                var ids = cfg.ShieldActionIds ?? "";
                if (ImGui.InputText("护盾技能 ID", ref ids, 256))
                {
                    cfg.ShieldActionIds = ids;
                    cfg.Save();
                }
                ImGui.SameLine();
                HelpMarker("选职业后自动填入该职业 PvP 血盾技能；如与技能栏不符可直接改 ID（逗号分隔）。");
            }
            var col = cfg.DitianMarkColor;
            if (col == null || col.Length < 4) col = new float[] { 1f, 0.42f, 0.08f, 1f };
            var c4 = new Vector4(col[0], col[1], col[2], col[3]);
            if (ImGui.ColorEdit4("地天标记颜色", ref c4))
            {
                cfg.DitianMarkColor = new float[] { c4.X, c4.Y, c4.Z, c4.W };
                cfg.Save();
            }
        }

        ImGui.Columns(1);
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
        if (!ImGui.IsItemHovered())
            return;
        ImGui.BeginTooltip();
        ImGui.PushTextWrapPos(ImGui.GetFontSize() * 35f);
        ImGui.TextUnformatted(text);
        ImGui.PopTextWrapPos();
        ImGui.EndTooltip();
    }
}
