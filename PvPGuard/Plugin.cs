using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Dalamud.Game;
using Dalamud.Hooking;
using Dalamud.Game.ClientState.Objects;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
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
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;
    [PluginService] internal static IObjectTable ObjectTable { get; private set; } = null!;

    private const string CommandName = "/pvpguard";

    public Configuration Configuration { get; init; } = null!;
    public readonly WindowSystem WindowSystem = new("PvPGuard");
    private ConfigWindow ConfigWindow { get; init; } = null!;
    private IndicatorWindow IndicatorWindow { get; init; } = null!;

    // Knockback hook: byte Knockback(IntPtr actor, uint angle, uint distance, uint time, uint a5, uint a6)
    private delegate byte KnockbackDelegate(IntPtr actor, uint angle, uint distance, uint knockTime, uint a5, uint a6);
    private Hook<KnockbackDelegate>? knockbackHook;

    // Status blocking: hook StatusManager.Update + status-list packet processing.
    // Rewritten to mirror DailyRoutines' AutoBlockStatus (zero the whole entry, not RemainingTime).
    private unsafe delegate void StatusManagerUpdateDelegate(StatusManager* manager);
    private Hook<StatusManagerUpdateDelegate>? statusManagerHook;
    private StatusManager* cachedLocalManager; // captured from hook, used by per-frame scrub

    // StatusEffectList packet: entId, packet, isReplayGroup, isFirstHalf.
    [StructLayout(LayoutKind.Explicit, Pack = 1, Size = 8)]
    private struct StatusEffectListEntry
    {
        [FieldOffset(0)] public ushort StatusID;
        [FieldOffset(2)] public ushort StackCount;
        [FieldOffset(4)] public float RemainingTime;
        [FieldOffset(8)] public uint SourceID;
    }
    [StructLayout(LayoutKind.Explicit)]
    private unsafe struct StatusEffectList
    {
        [FieldOffset(20)] private fixed byte entryData[240];
        public unsafe Span<StatusEffectListEntry> Entries
        {
            get { fixed (byte* p = entryData) return new Span<StatusEffectListEntry>(p, 30); }
        }
    }
    private unsafe delegate void StatusPacketDelegate(uint entityId, StatusEffectList* packet, byte isReplayGroup, byte isFirstHalf);
    private Hook<StatusPacketDelegate>? statusPacketHook;

    // No fall damage: filter the 0x700 fall-damage flags in the position packet.
    private unsafe delegate long FallCheckDelegate(long arg1, uint flags);
    private Hook<FallCheckDelegate>? fallCheckHook;

    // Ignore charm/fear forced actions: swallow the forced-move call.
    private unsafe delegate nint ForcedActionDelegate(GameObject* gameObject, float x, float y, float z, int arg5, nint arg6);
    private Hook<ForcedActionDelegate>? forcedActionHook;

    private const string KnockbackSignature = "48 8B C4 57 48 81 EC ?? ?? ?? ?? 0F 29 70 ?? 0F 28 C1";
    private const string StatusManagerSignature =
        "4C 8B DC 55 49 8D AB ?? ?? ?? ?? 48 81 EC ?? ?? ?? ?? 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 85 ?? ?? ?? ?? 49 89 73";
    private const string StatusPacketSignature = "48 8B C4 44 88 48 ?? 55 57";
    private const string NoFallSignature = "E8 ?? ?? ?? ?? 85 ?? 78 ?? 48 ?? ?? ?? ?? ?? ?? 4C ?? ?? ?? ?? ?? ?? 44";
    private const string ForcedActionSignature = "E8 ?? ?? ?? ?? B0 ?? C7 43 ?? ?? ?? ?? ?? EB ??";

    private bool lastInPvp;

    public unsafe Plugin()
    {
        Configuration = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        Configuration.Initialize(PluginInterface);
        Configuration.EnsureBlockedIds();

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
            knockbackHook = Interop.HookFromAddress<KnockbackDelegate>(SigScanner.ScanText(KnockbackSignature), KnockbackDetour);
            knockbackHook.Enable();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Anti-knockback hook unavailable.");
        }

        // Rewritten anti-status: two-layer hook (manager + packet), zero entire entries.
        try
        {
            statusManagerHook = Interop.HookFromAddress<StatusManagerUpdateDelegate>(
                SigScanner.ScanText(StatusManagerSignature), StatusManagerUpdateDetour);
            statusManagerHook.Enable();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "StatusManager hook unavailable.");
        }
        try
        {
            statusPacketHook = Interop.HookFromAddress<StatusPacketDelegate>(
                SigScanner.ScanText(StatusPacketSignature), StatusPacketDetour);
            statusPacketHook.Enable();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Status packet hook unavailable.");
        }

        try
        {
            fallCheckHook = Interop.HookFromAddress<FallCheckDelegate>(SigScanner.ScanText(NoFallSignature), FallCheckDetour);
            fallCheckHook.Enable();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "No-fall-damage hook unavailable.");
        }

        try
        {
            forcedActionHook = Interop.HookFromAddress<ForcedActionDelegate>(SigScanner.ScanText(ForcedActionSignature), ForcedActionDetour);
            forcedActionHook.Enable();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Forced-action hook unavailable.");
        }

        Framework.Update += OnFrameworkUpdate;
    }

    private byte KnockbackDetour(IntPtr actor, uint angle, uint distance, uint knockTime, uint a5, uint a6)
    {
        if (Configuration.AntiKnockback && ShouldProtect())
            return 0;
        return knockbackHook!.Original(actor, angle, distance, knockTime, a5, a6);
    }

    private unsafe void StatusManagerUpdateDetour(StatusManager* manager)
    {
        if (Configuration.AntiStatus && ShouldProtect() && manager != null &&
            manager->Owner != null && ObjectTable.LocalPlayer != null &&
            manager->Owner->EntityId == ObjectTable.LocalPlayer.EntityId)
        {
            cachedLocalManager = manager;
            foreach (ref var status in manager->Status)
            {
                if (status.StatusId != 0 && Configuration.BlockedStatusIds.Contains(status.StatusId))
                    status = default;
            }
        }
        statusManagerHook!.Original(manager);
    }

    private unsafe void StatusPacketDetour(uint entityId, StatusEffectList* packet, byte isReplayGroup, byte isFirstHalf)
    {
        if (Configuration.AntiStatus && ShouldProtect() && packet != null &&
            ObjectTable.LocalPlayer != null && entityId == ObjectTable.LocalPlayer.EntityId)
        {
            foreach (ref var entry in packet->Entries)
            {
                if (entry.StatusID != 0 && Configuration.BlockedStatusIds.Contains(entry.StatusID))
                    entry = default;
            }
        }
        statusPacketHook!.Original(entityId, packet, isReplayGroup, isFirstHalf);
    }

    private long FallCheckDetour(long arg1, uint flags)
    {
        if (Configuration.NoFallDamage && (flags & 0x700) != 0)
            flags = (flags & ~0x700u) | 2u;
        return fallCheckHook!.Original(arg1, flags);
    }

    private unsafe nint ForcedActionDetour(GameObject* gameObject, float x, float y, float z, int arg5, nint arg6)
    {
        if (Configuration.IgnoreCharmFear && ObjectTable.LocalPlayer != null)
            return nint.Zero;
        return forcedActionHook!.Original(gameObject, x, y, z, arg5, arg6);
    }

    private bool ShouldProtect()
    {
        if (!Configuration.PvPOnly)
            return true;
        return ClientState.IsPvP || lastInPvp;
    }

    private unsafe void OnFrameworkUpdate(IFramework framework)
    {
        lastInPvp = ClientState.IsPvP;
        if (!Configuration.AntiStatus || !ShouldProtect()) return;
        try
        {
            var manager = cachedLocalManager;
            if (manager == null) return;
            // Validate the cached pointer still belongs to the local player.
            var local = ObjectTable.LocalPlayer;
            if (local == null || manager->Owner == null || manager->Owner->EntityId != local.EntityId)
            {
                cachedLocalManager = null;
                return;
            }
            foreach (ref var status in manager->Status)
            {
                if (status.StatusId != 0 && Configuration.BlockedStatusIds.Contains(status.StatusId))
                    status = default;
            }
            // Clear forced-movement direction used by charm/fear/forced-march statuses.
            if (Configuration.IgnoreCharmFear)
                manager->SpecialStatusTimerOrDirection = 0f;
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Frame status scrub skipped.");
        }
    }

    private void OnCommand(string command, string args)
    {
        if (args.Trim().Equals("on", StringComparison.OrdinalIgnoreCase))
        {
            Configuration.AntiKnockback = true;
            Configuration.AntiStatus = true;
            Configuration.Save();
            return;
        }
        if (args.Trim().Equals("off", StringComparison.OrdinalIgnoreCase))
        {
            Configuration.AntiKnockback = false;
            Configuration.AntiStatus = false;
            Configuration.Save();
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
        statusManagerHook?.Dispose();
        statusPacketHook?.Dispose();
        fallCheckHook?.Dispose();
        forcedActionHook?.Dispose();
        WindowSystem.RemoveAllWindows();
    }
}
