using System;
using System.Numerics;
using Dalamud.Interface.Windowing;
using Dalamud.Bindings.ImGui;

namespace PvPGuard.Windows;

public sealed class ConfigWindow : Window
{
    private readonly Plugin plugin;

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
        HelpMarker("独立功能：吃到眩晕/加重/止步/沉默/冻结/自然的奇迹时自动施放净化(29056)，一次全解，2000MP，4s CD。");
        if (autoPurify)
        {
            ImGui.Indent(16f);
            var autoHeal = cfg.AutoHeal;
            if (ImGui.Checkbox("低血量自动恢复", ref autoHeal))
            {
                cfg.AutoHeal = autoHeal;
                cfg.Save();
            }
            ImGui.SameLine();
            HelpMarker("血量低于阈值时自动使用配置的治疗技能或 PvP 自愈(29711)/军用圣灵药(29055)。");
            ImGui.Unindent(16f);
        }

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

        if (cfg.AutoPurify && cfg.AutoHeal)
        {
            ImGui.Separator();
            ImGui.TextColored(new Vector4(0.4f, 1f, 0.6f, 1f), "自动净化 / 恢复");
            var thresh = cfg.AutoHealThreshold;
            if (ImGui.SliderFloat("恢复血量阈值", ref thresh, 0f, 100f, "%.0f%%"))
            {
                cfg.AutoHealThreshold = thresh;
                cfg.Save();
            }
            var hids = cfg.HealActionIds ?? "";
            if (ImGui.InputText("治疗技能 ID", ref hids, 256))
            {
                cfg.HealActionIds = hids;
                cfg.Save();
            }
            ImGui.SameLine();
            HelpMarker("优先施放填入的职业治疗技能，随后回退到 PvP 自愈(29711)与军用圣灵药(29055)。");
        }

        if (cfg.AntiSamurai)
        {
            ImGui.Separator();
            ImGui.TextColored(new Vector4(1f, 0.42f, 0.08f, 1f), "一键防武士");
            if (!cfg.AutoGuardSamurai)
            {
                var ids = cfg.ShieldActionIds ?? "";
                if (ImGui.InputText("护盾技能 ID", ref ids, 256))
                {
                    cfg.ShieldActionIds = ids;
                    cfg.Save();
                }
                ImGui.SameLine();
                HelpMarker("填本职业可上血盾的 PvP 技能 ID，逗号分隔，按优先级从左到右尝试。留空则不自动施放。");
                ImGui.TextDisabled("例：29067 圣盾阵 / 29232 鼓舞激励之策 / 29243 吉星相位 / 29093 至黑之夜 / 29536 明镜止水");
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
