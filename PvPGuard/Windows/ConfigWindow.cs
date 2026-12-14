using System;
using System.Numerics;
using Dalamud.Interface.Windowing;
using Dalamud.Bindings.ImGui;

namespace PvPGuard.Windows;

public sealed class ConfigWindow : Window
{
    private readonly Plugin plugin;

    public ConfigWindow(Plugin plugin) : base("PvPGuard 设置", ImGuiWindowFlags.AlwaysAutoResize)
    {
        this.plugin = plugin;
        Size = new Vector2(440, 0);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public override void Draw()
    {
        var cfg = plugin.Configuration;

        ImGui.TextColored(new Vector4(0.4f, 1f, 0.6f, 1f), "PvPGuard — 战场防护");
        ImGui.Separator();
        ImGui.TextWrapped("仅限国服卫月 (Dalamud Soil)。命令 /pvpguard 打开本窗口，/pvpguard on|off 快速开关。");
        ImGui.NewLine();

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
        HelpMarker("自动清除眩晕/沉睡/束缚/重度/沉默/麻痹/缓速等常见 PvP 异常状态。");

        var pvpOnly = cfg.PvPOnly;
        if (ImGui.Checkbox("仅在 PvP 区域生效", ref pvpOnly))
        {
            cfg.PvPOnly = pvpOnly;
            cfg.Save();
        }
        ImGui.SameLine();
        HelpMarker("勾选后只在战场/PvP 区域生效，避免影响日常玩法。");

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
        ImGui.Separator();
        ImGui.Text("被拦截的状态 ID：");
        ImGui.TextWrapped(string.Join(", ", cfg.BlockedStatusIds));

        ImGui.NewLine();
        ImGui.TextColored(new Vector4(1f, 0.6f, 0.3f, 1f), "注意：本插件修改游戏内存行为，属灰色地带，账号风险自负。");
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
