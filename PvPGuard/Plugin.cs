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
    private EnemyMarkerOverlay? nativeMapOverlay;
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

    // Knockback hook (DR AutoAntiKnockback parity; verified on CN client 0x908fc0 prologue):
    // byte Knockback(GameObject* gameObj, float rotation, float distance, float duration, byte a5, int rowData)
    private unsafe delegate byte KnockbackDelegate(GameObject* gameObj, float rotation, float distance, float duration, byte a5, int rowData);
    private Hook<KnockbackDelegate>? knockbackHook;

    // Status blocking: hook StatusManager.Update + status-list packet processing.
    // Rewritten to mirror DailyRoutines' AutoBlockStatus (zero the whole entry, not RemainingTime).
    private unsafe delegate void StatusManagerUpdateDelegate(StatusManager* manager);
    private Hook<StatusManagerUpdateDelegate>? statusManagerHook;
    private StatusManager* cachedLocalManager; // captured from hook, used by per-frame scrub

    // v1.1.26: pre-block statuses at StatusManager.SetStatus (what the status-list packet handler calls
    // for each of the 30 slots) so blocked debuffs never enter the list (DR packet-hook parity).
    // bool SetStatus(StatusManager* this, int statusIndex, ushort statusId, float remaining, ushort param, GameObjectId sourceObject, bool refreshFlags)
    private unsafe delegate bool SetStatusDelegate(StatusManager* manager, int statusIndex, ushort statusId, float remaining, ushort param, ulong sourceObject, bool refreshFlags);
    private Hook<SetStatusDelegate>? setStatusHook;
    private const string SetStatusCallSignature = "E8 ?? ?? ?? ?? 40 0A F0 48 8D 5B";

    // v1.1.48: DR-parity manual-selection guard. Hooks the game's ExecuteCommand via the official
    // FFXIVClientStructs MemberFunctionPointers (no hand-written sig - the v1.1.46 hand-written sig matched
    // a wrong address and crashed). When the game tries to target a guarded entity (reject list: ditian/
    // protected/invuln/nebula), param1 is rewritten to the 0xE0000000 sentinel so the selection silently fails.
    [return: MarshalAs(UnmanagedType.U1)]
    private delegate bool ExecuteCommandDelegate(uint command, uint param1, uint param2, uint param3, uint param4);
    private Hook<ExecuteCommandDelegate>? executeCommandHook;
    private const uint ExecuteCommandFlagTarget = 3; // ExecuteCommandFlag.Target (DR-parity value)
    private const uint InvalidTargetSentinel = 0xE0000000u; // 3758096384, DR AutoBlockTargetInPVP parity
    private long diagExecCmdBlocked;

    // v1.1.29: DR Runtime "Removed Limit Break position lock" parity.
    // The hooked function applies the LB position lock as a side effect (tail call); replacing it with a
    // plain return keeps you free to move while casting LB. (CN 7.59: two matches, ScanText uses the first.)
    private delegate nint LimitBreakLockDelegate(nint input);
    private Hook<LimitBreakLockDelegate>? limitBreakLockHook;
    private const string LimitBreakLockSignature = "48 ?? ?? ?? 48 ?? ?? ?? 45 ?? ?? 33 ?? E8 ?? ?? ?? ?? 84 ?? 74";
    private long diagLbLockBlocked;

    // DR parity: StatusManager.OnLoseStatus (call target of sig below) + ConditionFlags clearing.
    private delegate void OnLoseStatusDelegate(nint manager, ushort statusId, ushort statusParam, ulong sourceId, ushort stackCount);
    private OnLoseStatusDelegate? onLoseStatus;
    private const string OnLoseStatusSig = "E8 ?? ?? ?? ?? FF C6 48 83 C3 10 83 FE 3C";
    private static readonly ConditionFlag[] StuckConditionFlags =
    {
        ConditionFlag.Emoting,                  // 3  - 魅惑/强制表情（跳舞）
        (ConditionFlag)28,                      // SufferingStatusAffliction
        (ConditionFlag)29,                      // SufferingStatusAffliction2
        (ConditionFlag)63,                      // SufferingStatusAffliction63
        (ConditionFlag)70,                      // BeingMoved（强制移动）
        (ConditionFlag)72,                      // SufferingStatusAffliction72
        (ConditionFlag)73,                      // SufferingStatusAffliction73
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

    // v1.1.2 / v1.1.27: server-driven action-effect lock override.
    // DR AutoRemoveAnimationLockPunishment parity: clear Header.ForceAnimationLock (Flags bit 1) before Original,
    // then clamp ActionManager.AnimationLock after Original when caster is local.
    private unsafe delegate void ReceiveActionEffectDelegate(uint sourceID, Character* casterPtr, Vector3* targetPos, ActionEffectHandler.Header* header, nint a5, nint a6);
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

    // ---- v1.1.24 diagnostics (all output prefixed with [DIAG], controlled by Configuration.DiagnosticLog) ----
    private const string PluginVersion = "1.1.51.0";

    private sealed class DiagStatusInfo
    {
        public uint Id;
        public string Name = "?";
        public bool Blocked;
        public long FirstMs;
        public long LastMs;
        public long Count;
    }

    private readonly Dictionary<uint, DiagStatusInfo> diagStatuses = new();
    private readonly Dictionary<uint, long> diagRemoveLogMs = new();
    private readonly Dictionary<uint, string> diagNameCache = new();
    private readonly List<uint> diagLiveNow = new();
    private readonly uint[] diagLivePrev = new uint[64];
    private int diagLivePrevCount;
    private HashSet<uint>? blockedSet;
    private int blockedSetCount = -1;
    private long diagSmgrCalls, diagSmgrLocal, diagSmgrSkipDisabled, diagSmgrSkipProtect, diagSmgrSkipNull, diagSmgrSkipMismatch;
    private long diagFrameScrubRuns, diagFrameScrubSkipsNull, diagFrameScrubSkipsOwner;
    private long diagRemovals, diagOnLoseOk, diagOnLoseErr, diagPreBlocked, diagLastPreBlockLogMs;
    private long diagLockClamps, diagFrameLockZeroed, diagMchGuard, diagSafetyClears, diagLastMchLogMs;
    private long lastMchGuardMs;
    private long diagForcedHits, diagForcedSwallowed, diagForcedOther;
    private long diagKnockHits, diagKnockBlocked;
    private long diagLastSummaryMs, diagLastKnockLogMs, diagLastForcedLogMs, diagLastCondClearLogMs, diagLastCondPollMs, diagLastLiveStatusMs;
    private readonly bool[] diagCondState = new bool[112];
    private bool diagCondReady;

    public unsafe Plugin()
    {
        Configuration = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        Configuration.Initialize(PluginInterface);
        Configuration.EnsureBlockedIds();

        ConfigWindow = new ConfigWindow(this);
        nativeMapOverlay = new EnemyMarkerOverlay(this);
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
            var knockAddr = SigScanner.ScanText(KnockbackSignature);
            knockbackHook = Interop.HookFromAddress<KnockbackDelegate>(knockAddr, KnockbackDetour);
            knockbackHook.Enable();
            Log.Info("[DIAG] hook Knockback @ 0x" + knockAddr.ToString("X"));
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Anti-knockback hook unavailable.");
        }

        // Rewritten anti-status: two-layer hook (manager + packet), zero entire entries.
        try
        {
            var statusMgrAddr = SigScanner.ScanText(StatusManagerSignature);
            statusManagerHook = Interop.HookFromAddress<StatusManagerUpdateDelegate>(statusMgrAddr, StatusManagerUpdateDetour);
            statusManagerHook.Enable();
            Log.Info("[DIAG] hook StatusManager.Update @ 0x" + statusMgrAddr.ToString("X"));
        }
        catch (Exception ex)
        {
            Log.Error(ex, "StatusManager hook unavailable.");
        }
        try
        {
            var setStatusAddr = SigScanner.ScanText(SetStatusCallSignature);
            setStatusHook = Interop.HookFromAddress<SetStatusDelegate>(setStatusAddr, SetStatusDetour);
            setStatusHook.Enable();
            Log.Info("[DIAG] hook StatusManager.SetStatus @ 0x" + setStatusAddr.ToString("X"));
        }
        catch (Exception ex)
        {
            Log.Error(ex, "SetStatus hook unavailable.");
        }
        try
        {
            var lbAddr = SigScanner.ScanText(LimitBreakLockSignature);
            limitBreakLockHook = Interop.HookFromAddress<LimitBreakLockDelegate>(lbAddr, LimitBreakLockDetour);
            limitBreakLockHook.Enable();
            Log.Info("[DIAG] hook LimitBreak position-lock @ 0x" + lbAddr.ToString("X"));
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "LimitBreak position-lock hook unavailable; LB move-lock stays vanilla.");
        }
        try
        {
            // 注意: Dalamud 的 ScanText 命中 E8 开头的签名时会自动解析 rel32 并返回 call 目标,
            // 这里不能再手动 +5+ReadInt32 (v1.1.22 的崩溃原因: 解析出野地址, 调用即崩)
            var target = SigScanner.ScanText(OnLoseStatusSig);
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
            var forcedAddr = SigScanner.ScanText(ForcedActionSignature);
            forcedActionHook = Interop.HookFromAddress<ForcedActionDelegate>(forcedAddr, ForcedActionDetour);
            forcedActionHook.Enable();
            Log.Info("[DIAG] hook ForcedAction(ForceMarch) @ 0x" + forcedAddr.ToString("X"));
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Forced-action hook unavailable.");
        }
        try
        {
            var execAddr = GameMain.Addresses.ExecuteCommand.Value;
            if (execAddr == 0) throw new InvalidOperationException("CS ExecuteCommand address not resolved.");
            executeCommandHook = Interop.HookFromAddress<ExecuteCommandDelegate>(execAddr, ExecuteCommandDetour);
            executeCommandHook.Enable();
            Log.Info("[DIAG] hook ExecuteCommand @ 0x" + execAddr.ToString("X"));
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "ExecuteCommand hook unavailable; manual selection guard stays off.");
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
            // ScanText 已自动解析 E8 的 call 目标, 不再二次 +5+rel
            var target = SigScanner.ScanText(ActorRadiusCallSignature);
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

        Log.Info("[DIAG] init v" + PluginVersion +
                 " antiStatus=" + Configuration.AntiStatus +
                 " antiKnockback=" + Configuration.AntiKnockback +
                 " pvpOnly=" + Configuration.PvPOnly +
                 " ignoreCharm=" + Configuration.IgnoreCharmFear +
                 " mapOverlay=" + Configuration.NativeMapOverlayEnabled +
                 " antiSamurai=" + Configuration.AntiSamurai +
                 " diag=" + Configuration.DiagnosticLog +
                 " blocked=" + Configuration.BlockedStatusIds.Count);
        Log.Info("[DIAG] hooks statusMgr=" + (statusManagerHook != null) +
                 " execCmd=" + (executeCommandHook != null) +
                 " setStatus=" + (setStatusHook != null) +
                 " onLose=" + (onLoseStatus != null) +
                 " forced=" + (forcedActionHook != null) +
                 " knock=" + (knockbackHook != null) +
                 " fall=" + (fallCheckHook != null) +
                 " speed=" + (speedHook != null) +
                 " range=" + (actionRangeHook != null) +
                 " radius=" + (actorRadiusHook != null) +
                 " actionEffect=" + (receiveActionEffectHook != null));

        Framework.Update += OnFrameworkUpdate;
        try { cameraZoom = new CameraZoom(); }
        catch (Exception ex) { Log.Warning(ex, "CameraZoom init failed."); }
    }

    private unsafe byte KnockbackDetour(GameObject* gameObj, float rotation, float distance, float duration, byte a5, int rowData)
    {
        var protect = ShouldProtect();
        var block = Configuration.AntiKnockback && protect;
        if (Configuration.DiagnosticLog)
        {
            diagKnockHits++;
            if (block) diagKnockBlocked++;
            var now = Environment.TickCount64;
            if (now - diagLastKnockLogMs >= 300)
            {
                diagLastKnockLogMs = now;
                Log.Info("[DIAG] KNOCKBACK actor=0x" + (gameObj != null ? gameObj->EntityId : 0u).ToString("X") +
                         " rot=" + rotation.ToString("F2") + " dist=" + distance.ToString("F1") + " dur=" + duration.ToString("F2") +
                         " a5=" + a5 + " row=" + rowData +
                         " antiKnock=" + Configuration.AntiKnockback + " protect=" + protect +
                         " => " + (block ? "BLOCK" : "pass"));
            }
        }
        if (block)
            return 0;
        return knockbackHook!.Original(gameObj, rotation, distance, duration, a5, rowData);
    }

    private unsafe void ClearStuckConditions(string via = "")
    {
        try
        {
            var addr = Condition.Address;
            if (addr == nint.Zero) return;
            var mask = 0;
            foreach (var flag in StuckConditionFlags)
            {
                var p = (byte*)(addr + (int)flag);
                if (*p != 0)
                {
                    mask |= 1 << (int)flag;
                    *p = 0;
                }
            }
            if (mask != 0 && Configuration.DiagnosticLog)
            {
                var now = Environment.TickCount64;
                if (now - diagLastCondClearLogMs >= 200)
                {
                    diagLastCondClearLogMs = now;
                    Log.Info("[DIAG] COND-CLEAR via=" + via + " bits=0x" + mask.ToString("X"));
                }
            }
        }
        catch (Exception ex) { Log.Debug(ex, "ClearStuckConditions skipped."); }
    }

    private unsafe void NotifyStatusLost(StatusManager* manager, Status lost, string via)
    {
        try
        {
            var tmp = lost;
            var src = *(ulong*)((byte*)&tmp + 8);
            diagRemovals++;
            if (onLoseStatus != null)
            {
                onLoseStatus((nint)manager, lost.StatusId, lost.Param, src, 0);
                diagOnLoseOk++;
            }
            else diagOnLoseErr++;
            if (Configuration.DiagnosticLog)
            {
                var now = Environment.TickCount64;
                if (!diagRemoveLogMs.TryGetValue(lost.StatusId, out var last) || now - last >= 300)
                {
                    diagRemoveLogMs[lost.StatusId] = now;
                    Log.Info("[DIAG] STATUS-REMOVE id=" + lost.StatusId + " name=\"" + StatusNameOf(lost.StatusId) + "\" via=" + via +
                             " remain=" + lost.RemainingTime.ToString("F2") + " param=" + lost.Param +
                             " src=0x" + src.ToString("X") + " onLoseOk=" + diagOnLoseOk + " onLoseErr=" + diagOnLoseErr);
                }
            }
        }
        catch (Exception ex)
        {
            diagOnLoseErr++;
            Log.Warning(ex, "[DIAG] NotifyStatusLost failed id=" + (uint)lost.StatusId);
        }
    }

    /// <summary>DR AutoBlockStatus parity: zero matching status entries, notify game via OnLoseStatus, clear stuck condition flags.</summary>
    private unsafe bool ScrubBlockedStatuses(StatusManager* manager, string via)
    {
        var removed = false;
        var blocked = GetBlockedSet();
        foreach (ref var status in manager->Status)
        {
            if (status.StatusId == 0) continue;
            DiagObserveStatus(status, via);
            if (!blocked.Contains(status.StatusId)) continue;
            var lost = status;
            status = default;
            NotifyStatusLost(manager, lost, via);
            removed = true;
        }
        if (removed) ClearStuckConditions(via);
        return removed;
    }

    private bool ExecuteCommandDetour(uint command, uint param1, uint param2, uint param3, uint param4)
    {
        try
        {
            var localJobNow = ObjectTable.LocalPlayer?.ClassJob.RowId ?? 0;
            var jobWhitelisted = localJobNow is 24 or 28 or 40; // v1.1.51: WHM/SCH/SGE skip ditian block
            if (!jobWhitelisted && command == ExecuteCommandFlagTarget && param1 != InvalidTargetSentinel &&
                Configuration.BlockTargetDitian && Configuration.AntiSamurai &&
                ditianBlockIds.Contains(param1))
            {
                // Managed-only guard: pure id lookup against the DITIAN-ONLY set, no native dereference.
                // (v1.1.51: only true ditian samurai are blocked here; guarding/invuln targets stay selectable.)
                diagExecCmdBlocked++;
                if (Configuration.DiagnosticLog && diagExecCmdBlocked % 20 == 1)
                    Log.Info("[DIAG] EXEC-CMD-BLOCK target eid=0x" + param1.ToString("X") + " total=" + diagExecCmdBlocked);
                param1 = InvalidTargetSentinel; // selection silently fails (DR parity)
            }
            else if (command == ExecuteCommandFlagTarget && param1 != 0 && param1 != InvalidTargetSentinel &&
                     !suppressManualCapture)
            {
                // v1.1.49: player hand-picked this target (click/Tab). Hand selection beats all auto logic.
                manualTargetEntityId = param1;
                if (Configuration.DiagnosticLog) diagManualTargets++;
            }
        }
        catch (Exception ex) { Log.Debug(ex, "ExecuteCommand detour check skipped."); }
        return executeCommandHook!.Original(command, param1, param2, param3, param4);
    }

    private nint LimitBreakLockDetour(nint input)
    {
        if (Configuration.DiagnosticLog) diagLbLockBlocked++;
        return input; // DR KeepInput: skip the lock side effect entirely
    }

    private unsafe bool IsLocalStatusManager(StatusManager* manager)
    {
        if (manager == null) return false;
        if (manager->Owner != null) return manager->Owner->EntityId == GetLocalEntityId();
        return manager == cachedLocalManager;
    }

    private unsafe bool SetStatusDetour(StatusManager* manager, int statusIndex, ushort statusId, float remaining, ushort param, ulong sourceObject, bool refreshFlags)
    {
        if (statusId != 0 && Configuration.AntiStatus && ShouldProtect() && IsLocalStatusManager(manager) &&
            GetBlockedSet().Contains(statusId))
        {
            if (Configuration.DiagnosticLog)
            {
                diagPreBlocked++;
                var now = Environment.TickCount64;
                if (now - diagLastPreBlockLogMs >= 300)
                {
                    diagLastPreBlockLogMs = now;
                    Log.Info("[DIAG] STATUS-PREBLOCK id=" + statusId + " name=\"" + StatusNameOf(statusId) + "\" idx=" + statusIndex +
                             " remain=" + remaining.ToString("F2") + " param=" + param + " src=0x" + sourceObject.ToString("X") +
                             " total=" + diagPreBlocked);
                }
            }
            // Zero the slot exactly like DR zeroes the packet entry (handler then calls SetStatus with StatusId=0).
            return setStatusHook!.Original(manager, statusIndex, 0, 0f, 0, sourceObject, refreshFlags);
        }
        return setStatusHook!.Original(manager, statusIndex, statusId, remaining, param, sourceObject, refreshFlags);
    }

    private unsafe void StatusManagerUpdateDetour(StatusManager* manager)
    {
        var lid = GetLocalEntityId();
        if (Configuration.DiagnosticLog) diagSmgrCalls++;
        if (Configuration.AntiStatus && ShouldProtect() && manager != null && manager->Owner != null && lid != 0 &&
            manager->Owner->EntityId == lid)
        {
            if (Configuration.DiagnosticLog) diagSmgrLocal++;
            cachedLocalManager = manager;
            ScrubBlockedStatuses(manager, "smgr");
        }
        else if (Configuration.DiagnosticLog)
        {
            if (!Configuration.AntiStatus) diagSmgrSkipDisabled++;
            else if (!ShouldProtect()) diagSmgrSkipProtect++;
            else if (manager == null || manager->Owner == null || lid == 0) diagSmgrSkipNull++;
            else diagSmgrSkipMismatch++;
        }
        statusManagerHook!.Original(manager);
    }

    private unsafe nint ForcedActionDetour(GameObject* gameObject, float x, float y, float z, int arg5, nint arg6)
    {
        var lid = GetLocalEntityId();
        var isLocal = lid != 0 && gameObject != null && gameObject->EntityId == lid;
        if (Configuration.DiagnosticLog)
        {
            if (isLocal) diagForcedHits++; else diagForcedOther++;
        }
        if (isLocal && Configuration.IgnoreCharmFear)
        {
            if (Configuration.DiagnosticLog)
            {
                diagForcedSwallowed++;
                var now = Environment.TickCount64;
                if (now - diagLastForcedLogMs >= 300)
                {
                    diagLastForcedLogMs = now;
                    Log.Info("[DIAG] FORCED-ACTION swallow local=0x" + gameObject->EntityId.ToString("X") +
                             " dest=(" + x.ToString("F2") + "," + y.ToString("F2") + "," + z.ToString("F2") + ") arg5=" + arg5);
                }
            }
            ClearStuckConditions("forced");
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

    private unsafe void ReceiveActionEffectDetour(uint sourceID, Character* casterPtr, Vector3* targetPos, ActionEffectHandler.Header* header, nint a5, nint a6)
    {
        receiveActionEffectHits++;
        var local = ObjectTable.LocalPlayer;
        var isLocal = local != null && sourceID == local.EntityId;
        var overrideOn = (Configuration.NoBackswing || Configuration.TripleWeave) && ShouldProtect();
        var origFlags = (byte)0;
        var hdrLock = 0f;
        var actionId = 0u;
        if (header != null)
        {
            origFlags = header->Flags;
            hdrLock = header->AnimationLock;
            actionId = header->ActionId;
            if (overrideOn)
                header->Flags = (byte)(origFlags & ~0x2); // clear ForceAnimationLock before the game processes the effect
        }
        if (Configuration.DiagnosticLog && (receiveActionEffectHits <= 6 || receiveActionEffectHits % 200 == 0))
            Log.Info("[DIAG] ACTIONEFFECT hits=" + receiveActionEffectHits + " src=0x" + sourceID.ToString("X") + " isLocal=" + isLocal +
                     " override=" + overrideOn + " actionId=" + actionId + " flags=0x" + origFlags.ToString("X2") +
                     " hdrLock=" + hdrLock.ToString("F2") + " header=" + (header != null));
        // v1.1.51: Zantetsuken (29537) broadcast - WHM tries Miracle of Nature before the effect is applied.
        if (actionId == 29537u && !isLocal && Configuration.AntiSamurai && Configuration.AutoMiracleSamurai)
        {
            try
            {
                var lp = ObjectTable.LocalPlayer;
                if (lp != null && lp.ClassJob.RowId == 24)
                {
                    var src = ObjectTable.SearchByEntityId(sourceID);
                    if (src is IBattleChara sbc && sbc.EntityId != lp.EntityId && sbc.CurrentHp > 0 &&
                        sbc.ClassJob.RowId == 34u && // SAM
                        Vector3.Distance(lp.Position, sbc.Position) <= 10.5f)
                    {
                        var n2 = Environment.TickCount64;
                        if (n2 - lastMiracleMs >= 400) { lastMiracleMs = n2; TryMiracleSamurai(sbc); }
                    }
                }
            }
            catch (Exception ex) { Log.Debug(ex, "Miracle counter skipped."); }
        }
        receiveActionEffectHook!.Original(sourceID, casterPtr, targetPos, header, a5, a6);
        if (!overrideOn || header == null || !isLocal) return;
        try
        {
            var am = ActionManager.Instance();
            if (am == null)
            {
                if (Configuration.DiagnosticLog && receiveActionEffectHits % 200 == 0) Log.Info("[DIAG] ACTIONEFFECT ActionManager.Instance()=null");
                return;
            }
            var limit = Configuration.NoBackswing ? 0f : 0.15f;
            var cur = am->AnimationLock;
            if (cur > limit)
            {
                am->AnimationLock = limit;
                diagLockClamps++;
                if (Configuration.DiagnosticLog && (diagLockClamps <= 5 || diagLockClamps % 100 == 0))
                    Log.Info("[DIAG] LOCK-CLAMP afterEffect actionId=" + actionId + " hdrLock=" + hdrLock.ToString("F2") +
                             " amLock=" + cur.ToString("F2") + " set=" + limit.ToString("F2") + " total=" + diagLockClamps);
            }
        }
        catch (Exception ex) { Log.Debug(ex, "ReceiveActionEffect lock override skipped."); }
    }

    // v1.1.39: one shared 100ms pointer-scan replaces three separate Dalamud object-table walks.
    internal readonly record struct ScanEnemy(Vector3 Pos, uint Job, uint EntityId, float HpPct);

    // v1.1.40: auto-target priority layers (first non-empty wins) + permanent reject list.
    private static readonly HashSet<uint> RangedJobIds = new() { 23, 31, 38, 25, 27, 35, 42 }; // BRD MCH DNC BLM SMN RDM PCT
    private static readonly HashSet<uint> DraganDancer = new() { 22, 38 };
    private readonly HashSet<uint> rejectedAutoTargetIds = new();  // ever seen 防御/地天/被保护 -> never auto-targeted
    // v1.1.51: the ExecuteCommand(Target) block is now DITIAN-ONLY (v1.1.48 blocked every reject-listed
    // target, so clicking anyone who had ever guarded failed to select -> melee "can't use skills" in crowds).
    private readonly HashSet<uint> ditianBlockIds = new();
    private long lastAutoTargetSwitchMs;

    // v1.1.49: manual selection outranks EVERY automatic targeting action.
    // A hand-picked target (click/Tab -> ExecuteCommand(Target, eid)) locks auto-select and auto-clear
    // until that target is no longer the current target (dead / cleared / switched by hand again).
    private uint manualTargetEntityId;
    private bool suppressManualCapture; // true only while our own auto-select writes TargetManager.Target
    private long diagManualHold;
    private long diagManualTargets;
    // v1.1.50: action-usage tracking so target switching never interrupts the player's inputs.
    private ushort lastActionSeqSeen;
    private long lastActionSeqAtMs;
    private long diagAutoSkip;

    internal readonly List<ScanEnemy> markerEnemies = new();   // enemy DRG/DNC for screen markers
    internal readonly List<Vector3> ditianCache = new();       // enemy samurai with 地天 1240
    internal uint scanBestEnemyId;                             // lowest-HP valid auto-target
    internal float scanBestEnemyPct = 1f;
    private IBattleChara? cachedBest;
    private long lastSharedScanMs;

    private unsafe void SharedScanPvP()
    {
        var now = Environment.TickCount64;
        if (now - lastSharedScanMs < 100) return;
        lastSharedScanMs = now;
        try
        {
            markerEnemies.Clear();
            ditianCache.Clear();

            var local = ObjectTable.LocalPlayer;
            if (local == null) return;
            var localId = local.EntityId;
            var localCh = (Character*)local.Address;
            var localBat = localCh != null ? localCh->CharacterData.Battalion : (byte)0;
            var localJob = local.ClassJob.RowId;
            // v1.1.51: ditian whitelist - WHM(24) joins SCH(28)/SGE(40): they may play with ditian samurai.
            var ditianWhitelist = localJob is 24 or 28 or 40;
            var range = Configuration.AutoSelectRange;
            var wantMarkers = Configuration.NativeMapOverlayEnabled && ClientState.IsPvP;

            // v1.1.40: if the CURRENT target has become marked (guard / chiten / protected),
            // permanently reject it and let the layered pick switch to the next candidate.
            if (TargetManager.Target is IBattleChara cur)
            {
                var curCh = (Character*)cur.Address;
                if (curCh != null && cur.StatusList != null)
                    foreach (var st in cur.StatusList)
                    {
                        if (st == null) continue;
                        if (st.StatusId == 1240u)
                        {
                            if (!ditianWhitelist)
                            {
                                rejectedAutoTargetIds.Add(cur.EntityId);
                                ditianBlockIds.Add(cur.EntityId);
                            }
                            break;
                        }
                        if (st.StatusId is 1301u or 3054u or 394u or 895u or 3039u or 3051u)
                        { rejectedAutoTargetIds.Add(cur.EntityId); break; }
                    }
            }

            var jobs = Configuration.AutoTargetJobIds;
            IBattleChara? bestL1 = null; var l1Pct = 1f;    // user-selected jobs, lowest HP%
            IBattleChara? bestL2 = null; var l2Pct = 1f;    // unprotected DRG/DNC (highest priority enemies)
            IBattleChara? bestL3 = null; var l3Pct = 1f;    // unprotected ranged jobs
            IBattleChara? bestL4 = null; var l4Dist = float.MaxValue; // nearest fallback
            foreach (var obj in ObjectTable)
            {
                if (obj is not IBattleChara bc || bc.EntityId == localId) continue;
                if ((int)obj.ObjectKind != 1) continue;                    // players only
                if (bc.CurrentHp <= 0 || bc.MaxHp <= 0) continue;
                if (rejectedAutoTargetIds.Contains(bc.EntityId)) continue;
                var ch = (Character*)bc.Address;
                if (ch == null) continue;
                if (ch->IsPartyMember || ch->IsAllianceMember || ch->IsFriend) continue;
                var job = bc.ClassJob.RowId;
                bool hasDitian = false, isProtected = false, hasInvuln = false, hasNebula = false;
                if (bc.StatusList != null)
                    foreach (var st in bc.StatusList)
                    {
                        if (st == null) continue;
                        var sid = st.StatusId;
                        if (sid == 1240) hasDitian = true;
                        else if (sid is 1301u or 3054u) isProtected = true;
                        else if (sid is 394u or 895u or 3039u) hasInvuln = true; // 骑士LB神圣领域10s(394) / 出生点(895) / 黑骑LB不死救赎(3039, 免死+吸血)
                        else if (sid == 3051u) hasNebula = true;                 // 绝枪星云反伤，打它反死自己
                        if (hasDitian && isProtected && hasInvuln) break;
                    }
                var enemy = ch->IsHostile && !ch->IsFriend || ch->CharacterData.Battalion != localBat;
                if (!enemy) continue;

                // Any candidate currently carrying a mark is permanently rejected for auto-targeting.
                // v1.1.43-45: true invuln/immortal (394/895/3039) + Nebula reflect (3051) rejected.
                // v1.1.51: ditian only rejects non-whitelist jobs; whitelist keeps it targetable + marked.
                if (hasDitian)
                {
                    if (!ditianWhitelist)
                    {
                        ditianBlockIds.Add(bc.EntityId);
                        rejectedAutoTargetIds.Add(bc.EntityId);
                    }
                    if (Configuration.MarkDitian) ditianCache.Add(bc.Position);
                }
                if (isProtected || hasInvuln || hasNebula) rejectedAutoTargetIds.Add(bc.EntityId);
                if (wantMarkers && job is 22u or 38u)
                    markerEnemies.Add(new ScanEnemy(bc.Position, job, bc.EntityId, (float)bc.CurrentHp / bc.MaxHp));

                if (Configuration.AutoSelectLowHp)
                {
                    var dist = Vector3.Distance(local.Position, bc.Position);
                    var inRange = dist <= range;
                    var pct = (float)bc.CurrentHp / bc.MaxHp;
                    var hpOk = pct <= Configuration.AutoSelectHpThreshold;
                    if (inRange)
                    {
                        if (hpOk && jobs.Contains(job) && pct < l1Pct) { l1Pct = pct; bestL1 = bc; }
                        if (hpOk && !isProtected && DraganDancer.Contains(job) && pct < l2Pct) { l2Pct = pct; bestL2 = bc; }
                        if (hpOk && !isProtected && RangedJobIds.Contains(job) && pct < l3Pct) { l3Pct = pct; bestL3 = bc; }
                        if (dist < l4Dist) { l4Dist = dist; bestL4 = bc; }
                    }
                }
            }

            // Layered pick: L1 selected-jobs > L2 DRG/DNC > L3 ranged > L4 nearest fallback.
            IBattleChara? picked =
                bestL1 ?? bestL2 ?? bestL3 ?? bestL4;
            scanBestEnemyId = picked?.EntityId ?? 0;
            cachedBest = picked;
        }
        catch (Exception ex) { Log.Debug(ex, "Shared scan skipped."); }
    }

    // v1.1.35: cache the local player's EntityId so hot hooks avoid Dalamud wrapper traffic.
    private uint cachedLocalEntityId;
    private long lastLocalIdMs;

    // v1.1.36: humanize automated actions - server can measure the delay between a status
    // landing on us and our defensive/heal action (machine reaction <200ms is a giveaway).
    private static readonly Random ActRand = new();
    private long kuzushiPendingUntil, mchPendingUntil, purifyPendingUntil, healPendingUntil;

    private uint GetLocalEntityId()
    {
        var now = Environment.TickCount64;
        if (cachedLocalEntityId != 0 && now - lastLocalIdMs < 1000) return cachedLocalEntityId;
        lastLocalIdMs = now;
        var e = ObjectTable.LocalPlayer?.EntityId ?? 0u;
        cachedLocalEntityId = e;
        return e;
    }

    // v1.1.33: targets carrying these are "protected / in guard" and excluded from auto-select.
    private static readonly System.Collections.Generic.HashSet<uint> ProtectedStatusIds = new()
    {
        1301, // 被保护
        3054, // 防御（PvP Guard）
    };

    private bool ShouldProtect()
    {
        if (!Configuration.PvPOnly)
            return true;
        return ClientState.IsPvP || lastInPvp;
    }

    private unsafe void OnFrameworkUpdate(IFramework framework)
    {
        lastInPvp = ClientState.IsPvP;
        if (ClientState.IsPvP && !lastInPvp) { rejectedAutoTargetIds.Clear(); ditianBlockIds.Clear(); }
        SharedScanPvP();
        ApplyZoomHotkey();
        if (Configuration.CameraZoomEnabled && cameraZoom != null)
            cameraZoom.Apply(Configuration.CameraZoomValue, Configuration.CameraFovValue);
        if (ShouldProtect())
        {
            RunCombatEnhancements();
            RunAutoPurify();
            RunAutoHeal();
            RunAntiSamurai();
            RunMachinistGuard();
            RunMiracleCounter(Environment.TickCount64);
        }
        if (ClientState.IsPvP && Configuration.AntiStatus) SafetyNetClearConditions();
        DiagTrackConditions();
        DiagTrackLiveStatuses();
        DiagSummaryTick();

        if (Configuration.AntiStatus && ShouldProtect())
        {
            if (Configuration.DiagnosticLog) diagFrameScrubRuns++;
            try
            {
                var manager = cachedLocalManager;
                var local = ObjectTable.LocalPlayer;
                if (manager == null)
                {
                    if (Configuration.DiagnosticLog) diagFrameScrubSkipsNull++;
                }
                else if (local == null || (manager->Owner != null && manager->Owner->EntityId != local.EntityId))
                {
                    if (Configuration.DiagnosticLog) diagFrameScrubSkipsOwner++;
                    cachedLocalManager = null;
                }
                else
                {
                    ScrubBlockedStatuses(manager, "frame");
                    // Clear forced-movement direction used by charm/fear/forced-march statuses.
                    if (Configuration.IgnoreCharmFear)
                        manager->SpecialStatusTimerOrDirection = 0f;
                }
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "Frame status scrub skipped.");
            }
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
            // v1.1.31: base on the camera's CURRENT distance so zoom hotkeys continue from
            // wherever the mouse wheel left the camera (previously jumped back to the stored value).
            var cur = cameraZoom?.GetDistance() ?? 0f;
            if (cur <= 0.01f) cur = Configuration.CameraZoomValue;
            var nv = Math.Clamp(cur + delta, 0.5f, 9999f);
            Configuration.CameraZoomValue = nv;
            Configuration.CameraZoomEnabled = true;
            cameraZoom?.Apply(nv, Configuration.CameraFovValue, true);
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
                    // v1.1.51: cancel ONLY when the cast target is a battle char that actually died.
                    // Untargeted / self / ground casts (CastTargetId not an enemy) are never cancelled -
                    // v1.1.50 and earlier cancelled them whenever the id was unresolvable, eating skills.
                    var tid = am->CastTargetId.Id;
                    var deadTarget = false;
                    if (tid is not (0 or 0xE0000000) && tid <= uint.MaxValue)
                    {
                        var target = ObjectTable.SearchByEntityId((uint)tid);
                        if (target is IBattleChara tbc && tbc.CurrentHp <= 0 &&
                            tbc.EntityId != (ObjectTable.LocalPlayer?.EntityId ?? 0))
                            deadTarget = true;
                    }
                    if (deadTarget)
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
                    diagFrameLockZeroed++;
                    if (Configuration.NoBackswing)
                        am->AnimationLock = 0f; // full clear including LB cast-lock
                    else if (Configuration.TripleWeave && am->AnimationLock > 0.15f)
                        am->AnimationLock = 0.15f;
                }
            }
            catch (Exception ex) { Log.Debug(ex, "AnimationLock tweak skipped."); }
        }

        // 4. Auto-select lowest-HP% hostile player from the shared 100ms pointer scan (v1.1.39).
        // v1.1.49: hand-picked target is king.
        // v1.1.50: never fight the player's hands. Auto-select only FILLS an empty/dead target; a living
        // selectable target is never re-set, and no switch happens while the player is mid-action
        // (any action used recently / casting / queued / animation lock) - so skills are never interrupted.
        if (Configuration.AutoSelectLowHp && now - lastSelectCheckMs >= 100)
        {
            lastSelectCheckMs = now;
            try
            {
                var am = ActionManager.Instance();
                if (am != null)
                {
                    var seq = am->LastUsedActionSequence;
                    if (seq != lastActionSeqSeen) { lastActionSeqSeen = seq; lastActionSeqAtMs = now; }
                }
            }
            catch { }
            var cur = TargetManager.Target;
            var curValid = cur is IBattleChara cbc && cbc.CurrentHp > 0 && cbc.IsTargetable;
            var wantsSwitch = cachedBest != null && cur?.EntityId != cachedBest.EntityId;
            var holdingManual = manualTargetEntityId != 0 && cur?.EntityId == manualTargetEntityId;
            if (holdingManual)
            {
                if (wantsSwitch) diagManualHold++;
            }
            else if (wantsSwitch && !curValid && now - lastAutoTargetSwitchMs >= 800 && !IsBusyForTargetSwitch(now))
            {
                try
                {
                    suppressManualCapture = true;
                    TargetManager.Target = cachedBest;
                    lastAutoTargetSwitchMs = now;
                }
                catch (Exception ex) { Log.Debug(ex, "Auto-select low HP skipped."); }
                finally { suppressManualCapture = false; }
            }
            else if (wantsSwitch && (curValid || IsBusyForTargetSwitch(now)))
            {
                diagAutoSkip++;
            }
        }
    }

    /// <summary>v1.1.50: true while the player is mid-action so an auto target switch can never eat an input.</summary>
    private unsafe bool IsBusyForTargetSwitch(long now)
    {
        try
        {
            if (lastActionSeqAtMs != 0 && now - lastActionSeqAtMs < 600) return true; // any action used in the last 600ms
            var am = ActionManager.Instance();
            if (am != null)
            {
                if (am->AnimationLock > 0.05f) return true;
                if (am->ActionQueued) return true;
                if (am->CastTimeTotal > 0f && am->CastTimeElapsed < am->CastTimeTotal) return true;
            }
            var local = ObjectTable.LocalPlayer;
            if (local != null && local.IsCasting) return true;
        }
        catch { }
        return false;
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
            case "diag":
                Configuration.DiagnosticLog = !Configuration.DiagnosticLog;
                Configuration.Save();
                Log.Info("[DIAG] DiagnosticLog=" + Configuration.DiagnosticLog);
                return;
            case "diag-dump":
                DumpDiagNow();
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
        if (!HasAnyStatus(PurifiableStatusIds)) { purifyPendingUntil = 0; return; }
        // v1.1.36: humanized reaction delay.
        if (purifyPendingUntil == 0)
            purifyPendingUntil = now + ActRand.Next(150, 400);
        if (now < purifyPendingUntil) return;
        if (TryUsePvpAction(29056)) { lastPurifyMs = now; purifyPendingUntil = 0; } // Purify
    }

    private void RunAutoHeal()
    {
        if (!Configuration.AutoHeal) return;
        var now = Environment.TickCount64;
        if (now - lastHealMs < 500) return;
        var local = ObjectTable.LocalPlayer;
        if (local == null || local.MaxHp <= 0) return;
        var pct = (float)local.CurrentHp / local.MaxHp * 100f;
        if (pct >= Configuration.AutoHealThreshold) { healPendingUntil = 0; return; }
        // v1.1.36: humanized reaction delay (200-450ms, still inside a save-your-life window).
        if (healPendingUntil == 0)
            healPendingUntil = now + ActRand.Next(200, 450);
        if (now < healPendingUntil) return;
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
        var ditianWhitelist = local.ClassJob.RowId is 24 or 28 or 40; // v1.1.51: WHM joins SCH/SGE
        if (!ditianWhitelist && Configuration.BlockTargetDitian && TargetManager.Target is IBattleChara cur)
        {
            if ((cur.StatusList?.Any(st => st != null && st.StatusId == 1240) ?? false)
                && cur.EntityId != manualTargetEntityId) // v1.1.49: never auto-clear a hand-picked target
                TargetManager.Target = null;
        }
        if (now - lastShieldMs < 120) return;
        var hasKuzushi = (local.StatusList?.Any(st => st != null && st.StatusId == 3202) ?? false)
                         || (now - lastKuzushiSeenMs < 600);
        if (!hasKuzushi) { kuzushiPendingUntil = 0; return; }
        // v1.1.36: wait a human-plausible 400-900ms after Kuzushi lands before reacting.
        if (kuzushiPendingUntil == 0)
            kuzushiPendingUntil = now + ActRand.Next(400, 900);
        if (now < kuzushiPendingUntil) return;
        // v1.1.32: guard (29054) removed per user test - it does NOT stop Kuzushi burst.
        // Only job shield/barrier actions apply.
        if (string.IsNullOrWhiteSpace(Configuration.ShieldActionIds)) return;
        foreach (var part in Configuration.ShieldActionIds.Split(new[] { ',', ' ', ';' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (!uint.TryParse(part.Trim(), out var id) || id == 0) continue;
            if (TryUsePvpAction(id)) { lastShieldMs = now; kuzushiPendingUntil = 0; return; }
        }
    }

    // v1.1.51: WHM-only counterplay - when an enemy SAM starts Zantetsuken (PvP LB, 29537), transfigure
    // him with Miracle of Nature (29228) so the LB is lost. WHM (24) is in the ditian whitelist and can
    // play with samurai; SCH/SGE share the whitelist. Original implementation, IDs verified via xivapi.
    private long lastMiracleMs;
    private long diagMiracleHits;

    private unsafe bool TryMiracleSamurai(IBattleChara sam)
    {
        var am = ActionManager.Instance();
        if (am == null) return false;
        if (am->GetActionStatus(ActionType.Action, 29228) != 0) return false;
        am->UseAction(ActionType.Action, 29228, sam.EntityId);
        diagMiracleHits++;
        if (Configuration.DiagnosticLog)
            Log.Info("[DIAG] MIRACLE>samurai eid=0x" + sam.EntityId.ToString("X") + " total=" + diagMiracleHits);
        return true;
    }

    private void RunMiracleCounter(long now)
    {
        if (!Configuration.AntiSamurai || !Configuration.AutoMiracleSamurai) return;
        var local = ObjectTable.LocalPlayer;
        if (local == null || local.ClassJob.RowId != 24) return; // WHM only
        if (now - lastMiracleMs < 400) return;
        foreach (var obj in ObjectTable)
        {
            if (obj is not IBattleChara bc || bc.EntityId == local.EntityId) continue;
            if ((int)obj.ObjectKind != 1 || bc.CurrentHp <= 0) continue;
            if (!bc.IsCasting || bc.CastActionId != 29537u) continue; // Zantetsuken (PvP)
            if (Vector3.Distance(local.Position, bc.Position) > 10.5f) continue;
            lastMiracleMs = now;
            TryMiracleSamurai(bc);
            return;
        }
    }

    /// <summary>v1.1.32: auto Guard when an enemy Machinist aims Marksman's Spite (29415) at us.</summary>
    private void RunMachinistGuard()
    {
        if (!Configuration.AutoGuardMachinist) return;
        var local = ObjectTable.LocalPlayer;
        if (local == null || local.IsDead) return;
        var now = Environment.TickCount64;
        foreach (var obj in ObjectTable)
        {
            if (obj is not IBattleChara bc) continue;
            var job = bc.ClassJob.RowId;
            if (job != 31u) continue;                       // Machinist
            if (!bc.IsCasting || bc.CastActionId != 29415u) continue;  // Marksman's Spite
            if (bc.CastTargetObjectId != local.EntityId) continue;
            if (now - lastMchGuardMs < 120) return;
            // v1.1.36: humanized reaction delay inside the LB cast window.
            if (mchPendingUntil == 0)
                mchPendingUntil = now + ActRand.Next(300, 700);
            if (now < mchPendingUntil) return;
            if (TryUsePvpAction(29054))
            {
                lastMchGuardMs = now;
                mchPendingUntil = 0;
                diagMchGuard++;
                if (Configuration.DiagnosticLog && now - diagLastMchLogMs >= 300)
                {
                    diagLastMchLogMs = now;
                    Log.Info("[DIAG] MCH-GUARD caster=0x" + bc.EntityId.ToString("X") +
                             " hp=" + bc.CurrentHp + "/" + bc.MaxHp + " total=" + diagMchGuard);
                }
            }
            return;
        }
    }

    /// <summary>
    /// v1.1.32 "hard safety net" (user request: kill stuck-in-place controls the way the LB
    /// position-lock was killed). Even when a control status is already scrubbed, leftover
    /// condition bits can keep the body locked; clear them unconditionally while in PvP.
    /// </summary>
    private unsafe void SafetyNetClearConditions()
    {
        try
        {
            var addr = Condition.Address;
            if (addr == nint.Zero) return;
            var cleared = 0;
            foreach (var flag in StuckConditionFlags)
            {
                var p = (byte*)(addr + (int)flag);
                if (*p != 0) { *p = 0; cleared++; }
            }
            if (cleared != 0)
            {
                diagSafetyClears += cleared;
                if (Configuration.DiagnosticLog)
                {
                    var now = Environment.TickCount64;
                    if (now - diagLastCondClearLogMs >= 200)
                    {
                        diagLastCondClearLogMs = now;
                        Log.Info("[DIAG] SAFETYNET cleared=" + cleared + " total=" + diagSafetyClears);
                    }
                }
            }
        }
        catch { }
    }

    private void DrawDitianMarkers()
    {
        if (!Configuration.AntiSamurai || !Configuration.MarkDitian) return;
        try
        {
            if (ditianCache.Count == 0) return;
            var c = Configuration.DitianMarkColor;
            if (c == null || c.Length < 4) c = new float[] { 1f, 0.42f, 0.08f, 1f };
            uint color = ImGui.GetColorU32(new Vector4(c[0], c[1], c[2], c[3]));
            var dl = ImGui.GetForegroundDrawList();
            foreach (var pos in ditianCache)
            {
                if (!GameGui.WorldToScreen(pos + new Vector3(0f, 2.2f, 0f), out var sp)) continue;
                dl.AddCircle(new Vector2(sp.X, sp.Y), 22f, color, 0, 3f);
                dl.AddText(new Vector2(sp.X - 14f, sp.Y - 38f), color, "地天");
            }
        }
        catch { }
    }

    internal static void LogDiag(string msg)
    {
        try { Log.Info(msg); } catch { }
    }

    private HashSet<uint> GetBlockedSet()
    {
        var list = Configuration.BlockedStatusIds;
        if (blockedSet == null || blockedSetCount != list.Count)
        {
            blockedSet = new HashSet<uint>(list);
            blockedSetCount = list.Count;
        }
        return blockedSet;
    }

    private string StatusNameOf(uint id)
    {
        if (diagNameCache.TryGetValue(id, out var cached)) return cached;
        var name = "?";
        try
        {
            var sheet = DataManager.GetExcelSheet<Lumina.Excel.Sheets.Status>();
            if (sheet != null)
            {
                var s = sheet.GetRow(id).Name.ToString();
                if (!string.IsNullOrEmpty(s)) name = s;
            }
        }
        catch { }
        diagNameCache[id] = name;
        return name;
    }

    private unsafe void DiagObserveStatus(Status status, string via)
    {
        if (!Configuration.DiagnosticLog || status.StatusId == 0) return;
        var id = (uint)status.StatusId;
        var blocked = GetBlockedSet().Contains(id);
        var now = Environment.TickCount64;
        if (!diagStatuses.TryGetValue(id, out var info))
        {
            info = new DiagStatusInfo { Id = id, Name = StatusNameOf(id), Blocked = blocked, FirstMs = now };
            diagStatuses[id] = info;
            Log.Info("[DIAG] STATUS-FIRST id=" + id + " name=\"" + info.Name + "\" blocked=" + blocked +
                     (blocked ? "" : "  <== NOT IN BLOCK LIST") +
                     " param=" + status.Param + " remain=" + status.RemainingTime.ToString("F1") + " via=" + via);
        }
        info.LastMs = now;
        info.Count++;
    }

    private unsafe void DiagTrackConditions()
    {
        if (!Configuration.DiagnosticLog) return;
        var now = Environment.TickCount64;
        if (now - diagLastCondPollMs < 200) return;
        diagLastCondPollMs = now;
        var addr = Condition.Address;
        if (addr == nint.Zero) return;
        if (!diagCondReady)
        {
            for (var i = 0; i < diagCondState.Length; i++) diagCondState[i] = *(byte*)(addr + i) != 0;
            diagCondReady = true;
            return;
        }
        for (var i = 0; i < diagCondState.Length; i++)
        {
            var v = *(byte*)(addr + i) != 0;
            if (v == diagCondState[i]) continue;
            diagCondState[i] = v;
            var nm = Enum.GetName(typeof(ConditionFlag), i) ?? ("#" + i);
            Log.Info("[DIAG] COND " + i + " " + nm + " -> " + v + " pvp=" + ClientState.IsPvP);
            if (v && (i is 2 or 3 or 28 or 29 or 63 or 70 or 72 or 73))
            {
                var blocked = GetBlockedSet();
                var live = diagLiveNow.Count == 0 ? "none" : string.Join(",", diagLiveNow.Select(id => id + (blocked.Contains(id) ? "!" : "") + ":" + StatusNameOf(id)));
                Log.Info("[DIAG] COND-HIT flag=" + i + " live=[" + live + "]");
            }
        }
    }

    private void DiagTrackLiveStatuses()
    {
        if (!Configuration.DiagnosticLog) return;
        var now = Environment.TickCount64;
        if (now - diagLastLiveStatusMs < 200) return;
        diagLastLiveStatusMs = now;
        var local = ObjectTable.LocalPlayer;
        var list = local?.StatusList;
        if (list == null) return;
        diagLiveNow.Clear();
        foreach (var st in list)
        {
            if (st == null || st.StatusId == 0) continue;
            diagLiveNow.Add(st.StatusId);
            if (diagLiveNow.Count >= 60) break;
        }
        var blocked = GetBlockedSet();
        foreach (var id in diagLiveNow)
        {
            if (Array.IndexOf(diagLivePrev, id, 0, diagLivePrevCount) >= 0) continue;
            Log.Info("[DIAG] LIVE-ADD id=" + id + " name=\"" + StatusNameOf(id) + "\" blocked=" + blocked.Contains(id) + " liveCount=" + diagLiveNow.Count);
        }
        for (var i = 0; i < diagLivePrevCount; i++)
        {
            var id = diagLivePrev[i];
            if (diagLiveNow.Contains(id)) continue;
            Log.Info("[DIAG] LIVE-DEL id=" + id + " name=\"" + StatusNameOf(id) + "\" blocked=" + blocked.Contains(id) + " liveCount=" + diagLiveNow.Count);
        }
        diagLivePrevCount = Math.Min(diagLiveNow.Count, diagLivePrev.Length);
        for (var i = 0; i < diagLivePrevCount; i++) diagLivePrev[i] = diagLiveNow[i];
    }

    private unsafe void DiagSummaryTick()
    {
        if (!Configuration.DiagnosticLog) return;
        var now = Environment.TickCount64;
        if (now - diagLastSummaryMs < 5000) return;
        diagLastSummaryMs = now;
        var local = ObjectTable.LocalPlayer;
        var eid = local?.EntityId ?? 0u;
        var addr = Condition.Address;
        var bits = "";
        if (addr != nint.Zero)
        {
            foreach (var f in StuckConditionFlags)
                bits += *(byte*)(addr + (int)f) != 0 ? "1" : "0";
        }
        var notBlocked = new List<string>();
        foreach (var kv in diagStatuses)
            if (!kv.Value.Blocked) notBlocked.Add(kv.Key + ":" + kv.Value.Name + "x" + kv.Value.Count);
        Log.Info("[DIAG] SUMMARY v=" + PluginVersion +
                 " pvp=" + ClientState.IsPvP + " lastPvp=" + lastInPvp + " terr=" + ClientState.TerritoryType +
                 " local=0x" + eid.ToString("X") + " hp=" + (local != null ? local.CurrentHp + "/" + local.MaxHp : "?") +
                 " cond=" + bits +
                 " smgr[calls=" + diagSmgrCalls + ",local=" + diagSmgrLocal +
                 ",skipDis=" + diagSmgrSkipDisabled + ",skipProt=" + diagSmgrSkipProtect +
                 ",skipNull=" + diagSmgrSkipNull + ",skipMis=" + diagSmgrSkipMismatch + "]" +
                 " frame[run=" + diagFrameScrubRuns + ",skipNull=" + diagFrameScrubSkipsNull + ",skipOwner=" + diagFrameScrubSkipsOwner + "]" +
                 " preBlocked=" + diagPreBlocked + " removals=" + diagRemovals + " onLose[ok=" + diagOnLoseOk + ",err=" + diagOnLoseErr + "]" +
                 " forced[local=" + diagForcedHits + ",swallow=" + diagForcedSwallowed + ",other=" + diagForcedOther + "]" +
                 " knock[hits=" + diagKnockHits + ",blocked=" + diagKnockBlocked + "]" +
                 " mchGuard=" + diagMchGuard + " safetyNet=" + diagSafetyClears +
                 " execBlock=" + diagExecCmdBlocked + " miracle=" + diagMiracleHits +
                 " manualHold=" + diagManualHold + " manualPick=" + diagManualTargets + " autoSkip=" + diagAutoSkip +
                 " lock[clamp=" + diagLockClamps + ",frameZero=" + diagFrameLockZeroed + "]" +
                 " lbLock=" + diagLbLockBlocked +
                 " seen=" + diagStatuses.Count + " notBlocked=[" + string.Join(",", notBlocked) + "]");
    }

    private void DumpDiagNow()
    {
        diagLastSummaryMs = 0;
        DiagSummaryTick();
        var sb = new System.Text.StringBuilder();
        foreach (var kv in diagStatuses)
            sb.Append(kv.Key).Append(':').Append(kv.Value.Name).Append("(blocked=").Append(kv.Value.Blocked).Append(",n=").Append(kv.Value.Count).Append(") ");
        Log.Info("[DIAG] DUMP statuses: " + sb);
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
        setStatusHook?.Dispose();
        fallCheckHook?.Dispose();
        forcedActionHook?.Dispose();
        speedHook?.Dispose();
        actionRangeHook?.Dispose();
        actorRadiusHook?.Dispose();
        receiveActionEffectHook?.Dispose();
        limitBreakLockHook?.Dispose();
        executeCommandHook?.Dispose();
        cameraZoom?.Dispose();
        nativeMapOverlay?.Dispose();
        WindowSystem.RemoveAllWindows();
    }
}
