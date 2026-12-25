using System;
using System.Numerics;
using Dalamud.Interface.Windowing;
using Dalamud.Bindings.ImGui;

namespace PvPGuard.Windows;

public sealed class ConfigWindow : Window
{
    private readonly Plugin plugin;

    public ConfigWindow(Plugin plugin) : base("状态辅助", ImGuiWindowFlags.AlwaysAutoResize)
    {
        this.plugin = plugin;
        Size = new Vector2(720, 0);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public override void Draw()
    {
        var cfg = plugin.Configuration;

        ImGui.TextColored(new Vector4(0.4f, 1f, 0.6f, 1f), "状态辅助 — 战场防护与调节");
        ImGui.Separator();
        ImGui.TextWrapped("命令 /statushelper 打开本窗口；on|off 防护；cast|backswing|triple|select 切换增强；speed|range|radius <值>；enh-off 全关增强。");
        ImGui.NewLine();

        ImGui.Columns(2, "statushelper_cfg", false);
        ImGui.SetColumnWidth(0, 235f);

        // ── 左列：防护 ──
        ImGui.TextColored(new Vector4(0.4f, 1f, 0.6f, 1f), "防护");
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

        ImGui.NewLine();
        ImGui.Text("被拦截的状态 ID：");
        ImGui.TextWrapped(string.Join(", ", cfg.BlockedStatusIds));

        ImGui.NextColumn();

        // ── 右列：调节与增强 ──
        ImGui.TextColored(new Vector4(1f, 0.75f, 0.35f, 1f), "调节与增强（默认全关）");
        ImGui.Separator();

        var speedOn = cfg.SpeedAdjust;
        if (ImGui.Checkbox("调节移动速度", ref speedOn))
        {
            cfg.SpeedAdjust = speedOn && cfg.SpeedAdd > 0f;
            cfg.Save();
        }
        ImGui.SameLine();
        ImGui.TextDisabled(plugin.SpeedHookReady ? "[签名已命中]" : "[签名未命中]");
        var speedAdd = cfg.SpeedAdd;
        if (ImGui.SliderFloat("移速增量", ref speedAdd, 0f, 20f, "%.3f"))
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
        if (ImGui.Checkbox("技能释放距离加长（长臂猿）", ref rangeOn))
        {
            cfg.ActionRangeExtend = rangeOn && cfg.ActionRangeAdd > 0f;
            cfg.Save();
        }
        ImGui.SameLine();
        ImGui.TextDisabled(plugin.ActionRangeHookReady ? "[签名已命中]" : "[签名未命中]");
        var rangeAdd = cfg.ActionRangeAdd;
        if (ImGui.SliderFloat("距离增量", ref rangeAdd, 0f, 20f, "%.1f"))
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
        if (ImGui.Checkbox("目标判定半径加长", ref radiusOn))
        {
            cfg.ActorRadiusExtend = radiusOn && cfg.ActorRadiusAdd > 0f;
            cfg.Save();
        }
        ImGui.SameLine();
        ImGui.TextDisabled(plugin.ActorRadiusHookReady ? "[签名已命中]" : "[签名未命中]");
        var radiusAdd = cfg.ActorRadiusAdd;
        if (ImGui.SliderFloat("半径增量", ref radiusAdd, 0f, 5f, "%.1f"))
        {
            cfg.ActorRadiusAdd = radiusAdd;
            if (radiusAdd > 0f && !cfg.ActorRadiusExtend) cfg.ActorRadiusExtend = true;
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

        var autoSelect = cfg.AutoSelectLowHp;
        if (ImGui.Checkbox("自动选中血量低的敌方", ref autoSelect))
        {
            cfg.AutoSelectLowHp = autoSelect;
            cfg.Save();
        }
        ImGui.SameLine();
        HelpMarker("100ms 节流，选范围内血量百分比最低者，排除 1301/1302/3039 保护状态。");
        if (autoSelect)
        {
            var thresh = cfg.AutoSelectHpThreshold;
            if (ImGui.SliderFloat("血量阈值", ref thresh, 0.1f, 0.9f, "%.0f%%"))
            {
                cfg.AutoSelectHpThreshold = thresh;
                cfg.Save();
            }
            var range = cfg.AutoSelectRange;
            if (ImGui.SliderFloat("选敌距离", ref range, 5f, 30f, "%.0fm"))
            {
                cfg.AutoSelectRange = range;
                cfg.Save();
            }
        }

        ImGui.NewLine();
        ImGui.TextColored(new Vector4(1f, 0.6f, 0.3f, 1f), "注意：本插件修改游戏内存行为，属灰色地带，账号风险自负。");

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
