using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Numerics;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Dalamud.Game;
using Dalamud.Hooking;
using Dalamud.Game.ClientState.Objects;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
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
    [PluginService] internal static ITargetManager TargetManager { get; private set; } = null!;
    [PluginService] internal static IGameGui GameGui { get; private set; } = null!;
    [PluginService] internal static IDataManager DataManager { get; private set; } = null!;
    [PluginService] internal static ICondition Condition { get; private set; } = null!;

    private const string CommandName = "/statushelper";

    public Configuration Configuration { get; init; } = null!;
    public readonly WindowSystem WindowSystem = new("StatusHelper");
    private ConfigWindow ConfigWindow { get; init; } = null!;
    private IndicatorWindow IndicatorWindow { get; init; } = null!;
    private CameraZoom? cameraZoom;
    private NativeMapOverlay? nativeMapOverlay;
    private long receiveActionEffectHits;
    private long lastZoomKeyMs;
    private bool lastNumPlus, lastNumMinus;

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);

    // Hook availability flags for the settings UI.
    public bool SpeedHookReady { get; private set; }
    public bool ActionRangeHookReady { get; private set; }
    public bool ActorRadiusHookReady { get; private set; }
    public bool CameraZoomReady => cameraZoom?.Ready ?? false;
    public float CameraDistance => cameraZoom?.GetDistance() ?? 0f;

    // Knockback hook: byte Knockback(IntPtr actor, uint angle, uint distance, uint time, uint a5, uint a6)
    private delegate byte KnockbackDelegate(IntPtr actor, uint angle, uint distance, uint knockTime, uint a5, uint a6);
    private Hook<KnockbackDelegate>? knockbackHook;

    // Status blocking: hook StatusManager.Update + status-list packet processing.
    // Rewritten to mirror DailyRoutines' AutoBlockStatus (zero the whole entry, not RemainingTime).
    private unsafe delegate void StatusManagerUpdateDelegate(StatusManager* manager);
    private Hook<StatusManagerUpdateDelegate>? statusManagerHook;
    private StatusManager* cachedLocalManager; // captured from hook, used by per-frame scrub

    // DR parity: StatusManager.OnLoseStatus (call target of sig below) + ConditionFlags clearing.
    private delegate void OnLoseStatusDelegate(nint manager, ushort statusId, ushort statusParam, ulong sourceId, ushort stackCount);
    private OnLoseStatusDelegate? onLoseStatus;
    private const string OnLoseStatusSig = "E8 ?? ?? ?? ?? FF C6 48 83 C3 10 83 FE 3C";
    private static readonly ConditionFlag[] StuckConditionFlags =
    {
        ConditionFlag.Emoting,                  // 3  - 魅惑/强制表情（跳舞）
        (ConditionFlag)28,                      // SufferingStatusAffliction
        (ConditionFlag)70,                      // BeingMoved（强制移动）
    };

    // No fall damage: filter the 0x700 fall-damage flags in the position packet.
    private unsafe delegate long FallCheckDelegate(long arg1, uint flags);
    private Hook<FallCheckDelegate>? fallCheckHook;

    // Ignore charm/fear forced actions: swallow the forced-move call.
    private unsafe delegate nint ForcedActionDelegate(GameObject* gameObject, float x, float y, float z, int arg5, nint arg6);
    private Hook<ForcedActionDelegate>? forcedActionHook;

    // v1.0.9 optional tuning hooks (ported from FFxivFuckGreenPlayer / Siren_Lite, signatures are legacy).
    private delegate float SpeedDelegate(nint actor);
    private Hook<SpeedDelegate>? speedHook;

    private delegate float ActionRangeDelegate(uint actionId);
    private Hook<ActionRangeDelegate>? actionRangeHook;

    private delegate float ActorRadiusDelegate(nint actor, byte a2);
    private Hook<ActorRadiusDelegate>? actorRadiusHook;

    // v1.1.2: server-driven action-effect lock override (mirrors DailyRoutines AutoAdjustAnimationLock).
    private unsafe delegate void ReceiveActionEffectDelegate(uint sourceID, Character* casterPtr, Vector3* targetPos, nint a4, nint a5, nint a6);
    private Hook<ReceiveActionEffectDelegate>? receiveActionEffectHook;

    private const string KnockbackSignature = "48 8B C4 57 48 81 EC ?? ?? ?? ?? 0F 29 70 ?? 0F 28 C1";
    private const string StatusManagerSignature =
        "4C 8B DC 55 49 8D AB ?? ?? ?? ?? 48 81 EC ?? ?? ?? ?? 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 85 ?? ?? ?? ?? 49 89 73";
    private const string NoFallSignature = "E8 ?? ?? ?? ?? 85 ?? 78 ?? 48 ?? ?? ?? ?? ?? ?? 4C ?? ?? ?? ?? ?? ?? 44";
    private const string ForcedActionSignature = "E8 ?? ?? ?? ?? B0 ?? C7 43 ?? ?? ?? ?? ?? EB ??";

    // Legacy AOB signatures from FFxivFuckGreenPlayer (gui/hacks.py). NOT verified on CN 7.59.
    // Must be re-scanned against the running ffxiv_dx11.exe before enabling.
    private const string SpeedSignature =
        "40 ?? 48 ?? ?? ?? 48 ?? ?? 48 ?? ?? ?? 48 ?? ?? FF 90 ?? ?? ?? ?? 48 ?? ?? 75 ?? F3 ?? ?? ?? ?? ?? ?? ??";
    private const string ActorRadiusCallSignature =
        "E8 ?? ?? ?? ?? F3 ?? ?? ?? ?? ?? ?? ?? F3 ?? ?? ?? F3 ?? ?? ?? 0F ?? ?? F3 0F 11 83 ?? ?? ?? ??";

    private bool lastInPvp;
    private long lastCastCheckMs;
    private long lastSelectCheckMs;
    private long lastPurifyMs;
    private long lastShieldMs;
    private long lastKuzushiSeenMs;
    private long lastHealMs;
    private static readonly uint[] PurifiableStatusIds = { 1343, 1344, 1345, 1347, 3219, 3085 };

    public unsafe Plugin()
    {
        Configuration = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        Configuration.Initialize(PluginInterface);
        Configuration.EnsureBlockedIds();

        ConfigWindow = new ConfigWindow(this);
        nativeMapOverlay = new NativeMapOverlay(this);
        IndicatorWindow = new IndicatorWindow(this);
        WindowSystem.AddWindow(ConfigWindow);
        WindowSystem.AddWindow(IndicatorWindow);

        CommandManager.AddHandler(CommandName, new Dalamud.Game.Command.CommandInfo(OnCommand)
        {
            HelpMessage = "",
            ShowInHelp = false,
        });

        PluginInterface.UiBuilder.Draw += WindowSystem.Draw;
        PluginInterface.UiBuilder.Draw += DrawDitianMarkers;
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
            var call = SigScanner.ScanText(OnLoseStatusSig);
            var target = call + 5 + Marshal.ReadInt32(call + 1);
            onLoseStatus = Marshal.GetDelegateForFunctionPointer<OnLoseStatusDelegate>(target);
            Log.Info("OnLoseStatus resolved @ 0x" + target.ToString("X"));
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "OnLoseStatus unavailable; status removal notification disabled.");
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

        // --- v1.0.9 optional tuning hooks: independently guarded, never break existing protection ---
        try
        {
            speedHook = Interop.HookFromAddress<SpeedDelegate>(SigScanner.ScanText(SpeedSignature), SpeedDetour);
            speedHook.Enable();
            SpeedHookReady = true;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Speed hook unavailable (legacy signature needs CN client re-scan).");
        }

        try
        {
            actionRangeHook = Interop.HookFromAddress<ActionRangeDelegate>(
                (nint)ActionManager.MemberFunctionPointers.GetActionRange, ActionRangeDetour);
            actionRangeHook.Enable();
            ActionRangeHookReady = true;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "ActionRange hook unavailable (legacy signature needs CN client re-scan).");
        }

        try
        {
            var callSite = SigScanner.ScanText(ActorRadiusCallSignature);
            var rel = Marshal.ReadInt32(callSite + 1);
            var target = callSite + 5 + rel;
            actorRadiusHook = Interop.HookFromAddress<ActorRadiusDelegate>(target, ActorRadiusDetour);
            actorRadiusHook.Enable();
            ActorRadiusHookReady = true;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "ActorRadius hook unavailable (legacy signature needs CN client re-scan).");
        }

        try
        {
            receiveActionEffectHook = Interop.HookFromAddress<ReceiveActionEffectDelegate>(
                (nint)ActionEffectHandler.Addresses.Receive.Value, ReceiveActionEffectDetour);
            receiveActionEffectHook.Enable();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "ReceiveActionEffect hook unavailable; LB animation-lock override disabled.");
        }

        Framework.Update += OnFrameworkUpdate;
        try { cameraZoom = new CameraZoom(); }
        catch (Exception ex) { Log.Warning(ex, "CameraZoom init failed."); }
    }

    private byte KnockbackDetour(IntPtr actor, uint angle, uint distance, uint knockTime, uint a5, uint a6)
    {
        if (Configuration.AntiKnockback && ShouldProtect())
            return 0;
        return knockbackHook!.Original(actor, angle, distance, knockTime, a5, a6);
    }

    private unsafe void ClearStuckConditions()
    {
        try
        {
            var addr = Condition.Address;
            if (addr == nint.Zero) return;
            foreach (var flag in StuckConditionFlags)
                *(byte*)(addr + (int)flag) = 0;
        }
        catch (Exception ex) { Log.Debug(ex, "ClearStuckConditions skipped."); }
    }

    private unsafe void NotifyStatusLost(StatusManager* manager, Status lost)
    {
        try
        {
            ulong src;
            var tmp = lost;
            src = *(ulong*)((byte*)&tmp + 8); // Status: StatusId(0), Param(2), RemainingTime(4), SourceObject(8)
            onLoseStatus?.Invoke((nint)manager, lost.StatusId, lost.Param, src, 0);
        }
        catch (Exception ex) { Log.Debug(ex, "NotifyStatusLost skipped."); }
    }

    /// <summary>DR AutoBlockStatus parity: zero matching status entries, notify game via OnLoseStatus, clear stuck condition flags.</summary>
    private unsafe bool ScrubBlockedStatuses(StatusManager* manager)
    {
        var removed = false;
        foreach (ref var status in manager->Status)
        {
            if (status.StatusId != 0 && Configuration.BlockedStatusIds.Contains(status.StatusId))
            {
                var lost = status;
                status = default;
                NotifyStatusLost(manager, lost);
                removed = true;
            }
        }
        if (removed) ClearStuckConditions();
        return removed;
    }

    private unsafe void StatusManagerUpdateDetour(StatusManager* manager)
    {
        if (Configuration.AntiStatus && ShouldProtect() && manager != null &&
            manager->Owner != null && ObjectTable.LocalPlayer != null &&
            manager->Owner->EntityId == ObjectTable.LocalPlayer.EntityId)
        {
            cachedLocalManager = manager;
            ScrubBlockedStatuses(manager);
        }
        statusManagerHook!.Original(manager);
    }

    private unsafe nint ForcedActionDetour(GameObject* gameObject, float x, float y, float z, int arg5, nint arg6)
    {
        var local = ObjectTable.LocalPlayer;
        if (Configuration.IgnoreCharmFear && local != null && gameObject != null &&
            gameObject->EntityId == local.EntityId)
        {
            ClearStuckConditions();
            return nint.Zero;
        }
        return forcedActionHook!.Original(gameObject, x, y, z, arg5, arg6);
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

    private float SpeedDetour(nint actor)
    {
        var original = speedHook!.Original(actor);
        if (!Configuration.SpeedAdjust || Configuration.SpeedAdd <= 0f || !ShouldProtect())
            return original;
        return original + Configuration.SpeedAdd;
    }

    private float ActionRangeDetour(uint actionId)
    {
        var original = actionRangeHook!.Original(actionId);
        if (!Configuration.ActionRangeExtend || Configuration.ActionRangeAdd <= 0f || !ShouldProtect())
            return original;
        return original + Configuration.ActionRangeAdd;
    }

    private float ActorRadiusDetour(nint actor, byte a2)
    {
        var original = actorRadiusHook!.Original(actor, a2);
        if (!Configuration.ActorRadiusExtend || Configuration.ActorRadiusAdd <= 0f || !ShouldProtect())
            return original;
        return MathF.Max(original + Configuration.ActorRadiusAdd, 0f);
    }

    private unsafe void ReceiveActionEffectDetour(uint sourceID, Character* casterPtr, Vector3* targetPos, nint a4, nint a5, nint a6)
    {
        receiveActionEffectHook!.Original(sourceID, casterPtr, targetPos, a4, a5, a6);
        if (++receiveActionEffectHits % 100 == 0)
            Log.Debug("ReceiveActionEffect hits=" + receiveActionEffectHits);
        if ((!Configuration.NoBackswing && !Configuration.TripleWeave) || !ShouldProtect() ||
            ObjectTable.LocalPlayer is not { } local || casterPtr == null || casterPtr->EntityId != local.EntityId)
            return;
        try
        {
            var am = ActionManager.Instance();
            if (am == null) return;
            if (Configuration.NoBackswing)
                am->AnimationLock = 0f; // full clear including LB cast-lock
            else if (Configuration.TripleWeave && am->AnimationLock > 0.15f)
                am->AnimationLock = 0.15f;
        }
        catch (Exception ex) { Log.Debug(ex, "ReceiveActionEffect lock override skipped."); }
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
        ApplyZoomHotkey();
        if (Configuration.CameraZoomEnabled && cameraZoom != null)
            cameraZoom.Apply(Configuration.CameraZoomValue, Configuration.CameraFovValue);
        if (ShouldProtect())
        {
            RunCombatEnhancements();
            RunAutoPurify();
            RunAutoHeal();
            RunAntiSamurai();
        }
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
            ScrubBlockedStatuses(manager);
            // Clear forced-movement direction used by charm/fear/forced-march statuses.
            if (Configuration.IgnoreCharmFear)
                manager->SpecialStatusTimerOrDirection = 0f;
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Frame status scrub skipped.");
        }
    }

    private void ApplyZoomHotkey()
    {
        var plus = (GetAsyncKeyState(0x6B) & 0x8000) != 0;  // NumPad +
        var minus = (GetAsyncKeyState(0x6D) & 0x8000) != 0; // NumPad -
        var now = Environment.TickCount64;
        if ((plus && !lastNumPlus || minus && !lastNumMinus) && now - lastZoomKeyMs >= 100)
        {
            lastZoomKeyMs = now;
            var delta = plus ? 1f : -1f;
            Configuration.CameraZoomValue = Math.Clamp(Configuration.CameraZoomValue + delta, 0.5f, 100f);
            Configuration.CameraZoomEnabled = true;
            cameraZoom?.Apply(Configuration.CameraZoomValue, Configuration.CameraFovValue, true);
            Configuration.Save();
        }
        lastNumPlus = plus;
        lastNumMinus = minus;
    }

    private unsafe void RunCombatEnhancements()
    {
        var now = Environment.TickCount64;

        // 1. Auto-cancel cast when target dies / disappears (skip mount & event items).
        if (Configuration.AutoCancelCast && now - lastCastCheckMs >= 200)
        {
            lastCastCheckMs = now;
            try
            {
                var am = ActionManager.Instance();
                if (am != null && am->CastTimeTotal > 0f && am->CastTimeElapsed < am->CastTimeTotal &&
                    am->CastActionType != ActionType.Mount && am->CastActionType != ActionType.EventItem)
                {
                    var tid = am->CastTargetId.Id;
                    bool deadOrGone = tid is not (0 or 0xE0000000);
                    if (deadOrGone)
                    {
                        var target = tid <= uint.MaxValue ? ObjectTable.SearchByEntityId((uint)tid) : null;
                        deadOrGone = target is not IBattleChara bc || bc.CurrentHp <= 0;
                    }
                    if (deadOrGone)
                    {
                        if (am->ActionQueued) am->ActionQueued = false;
                        var ui = UIState.Instance();
                        if (ui != null) ui->Hotbar.CancelCast();
                    }
                }
            }
            catch (Exception ex) { Log.Debug(ex, "Auto-cancel cast skipped."); }
        }

        // 2 / 3. Remove backswing (AnimationLock=0, includes LB) or clamp to 0.15s for triple weave.
        if (Configuration.NoBackswing || Configuration.TripleWeave)
        {
            try
            {
                var am = ActionManager.Instance();
                if (am != null && am->AnimationLock > 0f)
                {
                    if (Configuration.NoBackswing)
                        am->AnimationLock = 0f; // full clear including LB cast-lock
                    else if (Configuration.TripleWeave && am->AnimationLock > 0.15f)
                        am->AnimationLock = 0.15f;
                }
            }
            catch (Exception ex) { Log.Debug(ex, "AnimationLock tweak skipped."); }
        }

        // 4. Auto-select lowest-HP% hostile player (skip protected / dead / out of range).
        if (Configuration.AutoSelectLowHp && now - lastSelectCheckMs >= 100 && ObjectTable.LocalPlayer is { } local)
        {
            lastSelectCheckMs = now;
            try
            {
                IBattleChara? best = null;
                var bestPct = Configuration.AutoSelectHpThreshold;
                foreach (var obj in ObjectTable)
                {
                    if (obj is not IBattleChara bc || obj.EntityId == local.EntityId) continue;
                    if (bc.CurrentHp <= 0 || bc.MaxHp <= 0) continue; // never pick empty/dead
                    if (bc.StatusList.Any(st => st.StatusId is 1301 or 1302 or 3039)) continue;
                    if (Configuration.AntiSamurai && Configuration.BlockTargetDitian &&
                        local.ClassJob.RowId is not (28 or 40) &&
                        bc.StatusList.Any(st => st.StatusId == 1240)) continue;
                    var go = (Character*)bc.Address;
                    if (go == null) continue;
                    if (go->IsPartyMember || go->IsAllianceMember || go->IsFriend) continue; // no allies
                    if (!go->IsHostile) continue; // hostile only
                    if (Vector3.Distance(local.Position, bc.Position) > Configuration.AutoSelectRange) continue;
                    var pct = (float)bc.CurrentHp / bc.MaxHp;
                    if (pct < bestPct) { bestPct = pct; best = bc; }
                }
                if (best != null && TargetManager.Target?.EntityId != best.EntityId)
                    TargetManager.Target = best;
            }
            catch (Exception ex) { Log.Debug(ex, "Auto-select low HP skipped."); }
        }
    }

    private void OnCommand(string command, string args)
    {
        var parts = args.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) { OpenConfig(); return; }

        switch (parts[0].ToLowerInvariant())
        {
            case "on":
                Configuration.AntiKnockback = true;
                Configuration.AntiStatus = true;
                Configuration.Save();
                return;
            case "off":
                Configuration.AntiKnockback = false;
                Configuration.AntiStatus = false;
                Configuration.Save();
                return;
            case "enh-off":
                Configuration.AutoCancelCast = false;
                Configuration.NoBackswing = false;
                Configuration.TripleWeave = false;
                Configuration.AutoSelectLowHp = false;
                Configuration.SpeedAdjust = false;
                Configuration.SpeedAdd = 0f;
                Configuration.ActionRangeExtend = false;
                Configuration.ActionRangeAdd = 0f;
                Configuration.ActorRadiusExtend = false;
                Configuration.ActorRadiusAdd = 0f;
                Configuration.Save();
                return;
            case "cast":
                Configuration.AutoCancelCast = !Configuration.AutoCancelCast;
                Configuration.Save();
                return;
            case "backswing":
                Configuration.NoBackswing = !Configuration.NoBackswing;
                Configuration.Save();
                return;
            case "triple":
                Configuration.TripleWeave = !Configuration.TripleWeave;
                Configuration.Save();
                return;
            case "select":
                Configuration.AutoSelectLowHp = !Configuration.AutoSelectLowHp;
                Configuration.Save();
                return;
            case "speed":
            case "range":
            case "radius":
                if (parts.Length >= 2 && float.TryParse(parts[1], out var v) && v >= 0f)
                {
                    var clamped = MathF.Min(v, parts[0].ToLowerInvariant() == "radius" ? 5f : 20f);
                    switch (parts[0].ToLowerInvariant())
                    {
                        case "speed":
                            Configuration.SpeedAdd = clamped;
                            Configuration.SpeedAdjust = clamped > 0f;
                            break;
                        case "range":
                            Configuration.ActionRangeAdd = clamped;
                            Configuration.ActionRangeExtend = clamped > 0f;
                            break;
                        case "radius":
                            Configuration.ActorRadiusAdd = clamped;
                            Configuration.ActorRadiusExtend = clamped > 0f;
                            break;
                    }
                    Configuration.Save();
                }
                return;
        }
        OpenConfig();
    }


    // ---- v1.1.12: standalone auto-purify + one-click anti-samurai ----
    private unsafe bool TryUsePvpAction(uint actionId)
    {
        var am = ActionManager.Instance();
        var local = ObjectTable.LocalPlayer;
        if (am == null || local == null) return false;
        if (am->GetActionStatus(ActionType.Action, actionId) != 0) return false;
        // Self-only: always target own entity ID, never party/alliance members.
        am->UseAction(ActionType.Action, actionId, local.EntityId);
        return true;
    }

    private bool HasAnyStatus(uint[] ids)
    {
        var local = ObjectTable.LocalPlayer;
        if (local?.StatusList == null) return false;
        foreach (var st in local.StatusList)
            if (st != null && ids.Contains(st.StatusId)) return true;
        return false;
    }

    private void RunAutoPurify()
    {
        if (!Configuration.AutoPurify) return;
        var now = Environment.TickCount64;
        if (now - lastPurifyMs < 250) return;
        // Guard / Resilience / Weakened Guard already cover these; do not waste MP.
        if (HasAnyStatus(new uint[] { 3054, 3248, 3673 })) return;
        if (!HasAnyStatus(PurifiableStatusIds)) return;
        if (TryUsePvpAction(29056)) lastPurifyMs = now; // Purify
    }

    private void RunAutoHeal()
    {
        if (!Configuration.AutoHeal) return;
        var now = Environment.TickCount64;
        if (now - lastHealMs < 500) return;
        var local = ObjectTable.LocalPlayer;
        if (local == null || local.MaxHp <= 0) return;
        var pct = (float)local.CurrentHp / local.MaxHp * 100f;
        if (pct >= Configuration.AutoHealThreshold) return;
        if (!string.IsNullOrWhiteSpace(Configuration.HealActionIds))
        {
            foreach (var part in Configuration.HealActionIds.Split(new[] { ',', ' ', ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (!uint.TryParse(part.Trim(), out var id) || id == 0) continue;
                if (TryUsePvpAction(id)) { lastHealMs = now; return; }
            }
        }
        // PvP common recovery: Recuperate (29711) only; never Standard-issue Elixir.
        if (TryUsePvpAction(29711)) lastHealMs = now;
    }

    private void RunAntiSamurai()
    {
        if (!Configuration.AntiSamurai) return;
        var now = Environment.TickCount64;
        // Keep Chiten samurai untargetable so no attack can trigger Kuzushi.
        // SCH (28) / SGE (40) rely on DoT damage; keep Chiten samurai targetable for them.
        var local = ObjectTable.LocalPlayer;
        if (local == null) return;
        var isDotJob = local.ClassJob.RowId is 28 or 40;
        if (!isDotJob && Configuration.BlockTargetDitian && TargetManager.Target is IBattleChara cur)
        {
            if (cur.StatusList?.Any(st => st != null && st.StatusId == 1240) ?? false)
                TargetManager.Target = null;
        }
        if (now - lastShieldMs < 120) return;
        var hasKuzushi = (local.StatusList?.Any(st => st != null && st.StatusId == 3202) ?? false)
                         || (now - lastKuzushiSeenMs < 600);
        if (!hasKuzushi) return;
        // Option: auto Guard (29054), mutually exclusive with shield actions.
        if (Configuration.AutoGuardSamurai)
        {
            if (!HasAnyStatus(new uint[] { 3054, 3673 }) && TryUsePvpAction(29054))
                lastShieldMs = now;
            return;
        }
        // Default: instantly apply a user-configured shield/barrier action on Kuzushi.
        if (string.IsNullOrWhiteSpace(Configuration.ShieldActionIds)) return;
        foreach (var part in Configuration.ShieldActionIds.Split(new[] { ',', ' ', ';' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (!uint.TryParse(part.Trim(), out var id) || id == 0) continue;
            if (TryUsePvpAction(id)) { lastShieldMs = now; return; }
        }
    }

    private void DrawDitianMarkers()
    {
        if (!Configuration.AntiSamurai || !Configuration.MarkDitian) return;
        try
        {
            var c = Configuration.DitianMarkColor;
            if (c == null || c.Length < 4) c = new float[] { 1f, 0.42f, 0.08f, 1f };
            uint color = ImGui.GetColorU32(new Vector4(c[0], c[1], c[2], c[3]));
            var dl = ImGui.GetForegroundDrawList();
            foreach (var obj in ObjectTable)
            {
                if (obj is not IBattleChara bc) continue;
                unsafe
                {
                    var ch = (Character*)bc.Address;
                    if (ch == null || !ch->IsHostile) continue;
                    bool hasDitian = false;
                    if (bc.StatusList != null)
                        foreach (var st in bc.StatusList)
                            if (st != null && st.StatusId == 1240) { hasDitian = true; break; }
                    if (!hasDitian) continue;
                }
                if (!GameGui.WorldToScreen(bc.Position + new Vector3(0f, 2.2f, 0f), out var sp)) continue;
                dl.AddCircle(new Vector2(sp.X, sp.Y), 22f, color, 0, 3f);
                dl.AddText(new Vector2(sp.X - 14f, sp.Y - 38f), color, "地天");
            }
        }
        catch { }
    }

    private void OpenConfig() => ConfigWindow.IsOpen = true;

    public void Dispose()
    {
        Framework.Update -= OnFrameworkUpdate;
        PluginInterface.UiBuilder.Draw -= WindowSystem.Draw;
        PluginInterface.UiBuilder.Draw -= DrawDitianMarkers;
        PluginInterface.UiBuilder.OpenConfigUi -= OpenConfig;
        PluginInterface.UiBuilder.OpenMainUi -= OpenConfig;
        CommandManager.RemoveHandler(CommandName);
        knockbackHook?.Dispose();
        statusManagerHook?.Dispose();
        fallCheckHook?.Dispose();
        forcedActionHook?.Dispose();
        speedHook?.Dispose();
        actionRangeHook?.Dispose();
        actorRadiusHook?.Dispose();
        receiveActionEffectHook?.Dispose();
        cameraZoom?.Dispose();
        nativeMapOverlay?.Dispose();
        WindowSystem.RemoveAllWindows();
    }
}
