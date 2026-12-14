using System;
using System.Linq;
using System.Runtime.InteropServices;
using Dalamud.Game;
using Dalamud.Hooking;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Statuses;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Dalamud.Bindings.ImGui;
using PvPGuard.Windows;

namespace PvPGuard;

public sealed class Plugin : IDalamudPlugin
{
    public string Name => "PvPGuard";

    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] internal static ICommandManager CommandManager { get; private set; } = null!;
    [PluginService] internal static IClientState ClientState { get; private set; } = null!;
    [PluginService] internal static IFramework Framework { get; private set; } = null!;
    [PluginService] internal static ISigScanner SigScanner { get; private set; } = null!;
    [PluginService] internal static IGameInteropProvider Interop { get; private set; } = null!;
    [PluginService] internal static IChatGui ChatGui { get; private set; } = null!;
    [PluginService] internal static ICondition Condition { get; private set; } = null!;
    [PluginService] internal static IObjectTable ObjectTable { get; private set; } = null!;

    private const string CommandName = "/pvpguard";

    public Configuration Configuration { get; init; } = null!;
    public readonly WindowSystem WindowSystem = new("PvPGuard");
    private ConfigWindow ConfigWindow { get; init; } = null!;
    private IndicatorWindow IndicatorWindow { get; init; } = null!;

    // Knockback hook: byte Knockback(IntPtr actor, uint angle, uint distance, uint time, uint a5, uint a6)
    private delegate byte KnockbackDelegate(IntPtr actor, uint angle, uint distance, uint knockTime, uint a5, uint a6);
    private Hook<KnockbackDelegate>? knockbackHook;
    private IntPtr knockbackAddress = IntPtr.Zero;

    // Signature from the original 0xPvpPlugin (verified working on CN client).
    private const string KnockbackSignature = "48 8B C4 48 89 70 ?? 57 48 81 EC ?? ?? ?? ?? 0F 29 70 ?? 0F 28 C1";

    private bool lastInPvp;
    private DateTime lastStatusCheck = DateTime.MinValue;

    public Plugin()
    {
        Configuration = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        Configuration.Initialize(PluginInterface);

        ConfigWindow = new ConfigWindow(this);
        IndicatorWindow = new IndicatorWindow(this);
        WindowSystem.AddWindow(ConfigWindow);
        WindowSystem.AddWindow(IndicatorWindow);

        CommandManager.AddHandler(CommandName, new Dalamud.Game.Command.CommandInfo(OnCommand)
        {
            HelpMessage = "Open PvPGuard settings (anti-knockback / anti-status).",
            ShowInHelp = true,
        });

        PluginInterface.UiBuilder.Draw += WindowSystem.Draw;
        PluginInterface.UiBuilder.OpenConfigUi += OpenConfig;
        PluginInterface.UiBuilder.OpenMainUi += OpenConfig;

        try
        {
            knockbackAddress = SigScanner.ScanText(KnockbackSignature);
            knockbackHook = Interop.HookFromAddress<KnockbackDelegate>(knockbackAddress, KnockbackDetour);
            knockbackHook.Enable();
            ChatGui.Print("[PvPGuard] Anti-knockback hook installed.");
        }
        catch (Exception ex)
        {
            ChatGui.PrintError($"[PvPGuard] Hook failed: {ex.Message}");
        }

        Framework.Update += OnFrameworkUpdate;
    }

    private byte KnockbackDetour(IntPtr actor, uint angle, uint distance, uint knockTime, uint a5, uint a6)
    {
        if (Configuration.AntiKnockback && ShouldProtect())
            return 0; // consume knockback: stay in place
        return knockbackHook!.Original(actor, angle, distance, knockTime, a5, a6);
    }

    private bool ShouldProtect()
    {
        if (!Configuration.PvPOnly)
            return true;
        return ClientState.IsPvP || lastInPvp;
    }

    private void OnFrameworkUpdate(IFramework framework)
    {
        lastInPvp = ClientState.IsPvP;

        if (!Configuration.AntiStatus || !ShouldProtect())
            return;

        // Throttle status cleanup to 10 Hz.
        if (DateTime.UtcNow - lastStatusCheck < TimeSpan.FromMilliseconds(100))
            return;
        lastStatusCheck = DateTime.UtcNow;

        var player = ClientState.LocalPlayer;
        if (player == null || player.StatusList == null)
            return;

        try
        {
            foreach (var status in player.StatusList.ToArray())
            {
                if (status == null)
                    continue;
                if (!Configuration.BlockedStatusIds.Contains(status.StatusId))
                    continue;
                // Remove by writing remaining time = 0 via the status struct.
                unsafe
                {
                    var ptr = (FFXIVClientStructs.FFXIV.Client.Game.Status*)status.Address;
                    if (ptr != null)
                        ptr->RemainingTime = 0f;
                }
            }
        }
        catch
        {
            // Status list can change during iteration; ignore transient failures.
        }
    }

    private void OnCommand(string command, string args)
    {
        if (args.Trim().Equals("on", StringComparison.OrdinalIgnoreCase))
        {
            Configuration.AntiKnockback = true;
            Configuration.Save();
            ChatGui.Print("[PvPGuard] protections ON");
            return;
        }
        if (args.Trim().Equals("off", StringComparison.OrdinalIgnoreCase))
        {
            Configuration.AntiKnockback = false;
            Configuration.Save();
            ChatGui.Print("[PvPGuard] protections OFF");
            return;
        }
        OpenConfig();
    }

    private void OpenConfig() => ConfigWindow.IsOpen = true;

    public void Dispose()
    {
        Framework.Update -= OnFrameworkUpdate;
        PluginInterface.UiBuilder.Draw -= WindowSystem.Draw;
        PluginInterface.UiBuilder.OpenConfigUi -= OpenConfig;
        PluginInterface.UiBuilder.OpenMainUi -= OpenConfig;
        CommandManager.RemoveHandler(CommandName);
        knockbackHook?.Dispose();
        WindowSystem.RemoveAllWindows();
    }
}
