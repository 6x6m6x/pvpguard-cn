using System.Numerics;
using Dalamud.Interface.Windowing;
using ImGuiNET;

namespace PvPGuard.Windows;

public sealed class IndicatorWindow : Window
{
    private readonly Plugin plugin;

    public IndicatorWindow(Plugin plugin)
        : base("PvPGuard Indicator",
               ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoBackground |
               ImGuiWindowFlags.NoInputs | ImGuiWindowFlags.NoFocusOnAppearing |
               ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoScrollbar)
    {
        this.plugin = plugin;
        Position = new Vector2(10, 10);
        PositionCondition = ImGuiCond.FirstUseEver;
    }

    public override bool DrawCondition()
    {
        var cfg = plugin.Configuration;
        return cfg.ShowIndicator && (cfg.AntiKnockback || cfg.AntiStatus);
    }

    public override void Draw()
    {
        var cfg = plugin.Configuration;
        var text = cfg.AntiKnockback && cfg.AntiStatus ? "PvPGuard: KB+STATUS ON"
            : cfg.AntiKnockback ? "PvPGuard: KB ON"
            : cfg.AntiStatus ? "PvPGuard: STATUS ON"
            : "PvPGuard: OFF";
        var color = (cfg.AntiKnockback || cfg.AntiStatus)
            ? new Vector4(0.4f, 1f, 0.6f, 0.9f)
            : new Vector4(1f, 0.5f, 0.5f, 0.9f);
        ImGui.TextColored(color, text);
        ImGui.SetWindowSize(new Vector2(ImGui.CalcTextSize(text).X + 20, 24));
    }
}
