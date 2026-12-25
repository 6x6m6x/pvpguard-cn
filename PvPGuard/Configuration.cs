using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Configuration;
using Dalamud.Plugin;

namespace PvPGuard;

[Serializable]
public class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;

    /// <summary>Block knockback / pull effects (DK PRimal Rend, Warrior's Furitude, etc.).</summary>
    public bool AntiKnockback { get; set; } = true;

    /// <summary>Block common PvP debuffs (stun, bind, heavy, sleep, silence, paralysis).</summary>
    public bool AntiStatus { get; set; } = true;

    /// <summary>Only apply protections inside PvP zones.</summary>
    public bool PvPOnly { get; set; } = true;

    /// <summary>Prevent fall damage by filtering fall flags in position packets.</summary>
    public bool NoFallDamage { get; set; } = false; // disabled: current signature hits wrong function on CN client

    /// <summary>Swallow charm/fear forced-move actions.</summary>
    public bool IgnoreCharmFear { get; set; } = true;

    /// <summary>Show a small on-screen indicator when a protection is active.</summary>
    public bool ShowIndicator { get; set; } = false;

    // ---- v1.0.9: optional movement / action-range tuning (all OFF by default) ----
    /// <summary>Add a flat offset to the movement-speed getter.</summary>
    public bool SpeedAdjust { get; set; } = false;
    public float SpeedAdd { get; set; } = 0f;

    /// <summary>Add a flat offset to the action-range getter ("长臂猿").</summary>
    public bool ActionRangeExtend { get; set; } = false;
    public float ActionRangeAdd { get; set; } = 0f;

    /// <summary>Add a flat offset to the actor hit-radius getter.</summary>
    public bool ActorRadiusExtend { get; set; } = false;
    public float ActorRadiusAdd { get; set; } = 0f;

    // ---- v1.1.0: combat QoL (all OFF by default) ----
    /// <summary>Cancel current cast when its target dies or disappears.</summary>
    public bool AutoCancelCast { get; set; } = false;
    /// <summary>Zero ActionManager.AnimationLock (removes post-skill backswing, includes LB).</summary>
    public bool NoBackswing { get; set; } = false;
    /// <summary>Clamp AnimationLock to 0.15s for triple weaving.</summary>
    public bool TripleWeave { get; set; } = false;
    /// <summary>Auto-target the lowest-HP-percentage enemy in range.</summary>
    public bool AutoSelectLowHp { get; set; } = false;
    public float AutoSelectHpThreshold { get; set; } = 0.5f;
    public float AutoSelectRange { get; set; } = 20f;

    // ---- v1.1.4: Frontline enemy minimap (all OFF by default) ----
    public bool FrontlineRadarEnabled { get; set; } = false;
    public bool FrontlineShowJob { get; set; } = true;
    public bool FrontlineJobFilterEnabled { get; set; } = false;
    public bool FrontlineShowCompanyTag { get; set; } = false;
    public List<int> FrontlineFilteredJobs { get; set; } = new();
    public float FrontlineRadarRange { get; set; } = 40f;

    // ---- v1.1.5: camera zoom / FOV (OFF by default) ----
    public bool CameraZoomEnabled { get; set; } = false;
    public float CameraZoomValue { get; set; } = 20f;
    public float CameraFovValue { get; set; } = 0.78f;

    /// <summary>Debuff status IDs to suppress when AntiStatus is enabled.</summary>
    public List<uint> BlockedStatusIds { get; set; } = new()
    {
        // Common PvP/PvE debuffs
        2, 3, 4, 5, 7, 13, 1343,
        // CN client verified control/debuff IDs (from KeitaToolbox / DailyRoutines)
        142, 149, 604, 905, 911, 1257, 1293, 1294, 1295, 1296,
        1422, 1579, 1580, 1681, 1958, 1959, 1960, 1961, 2161, 2162,
        2163, 2164, 2381, 2382, 2383, 2384, 2538, 2539, 2540, 2541,
        2936, 3629, 3694, 3698, 3699, 3700, 3701, 3715, 3716, 3717,
        3718, 3719, 3737, 3909,
    };

    [NonSerialized] private IDalamudPluginInterface? pluginInterface;

    public void Initialize(IDalamudPluginInterface pluginInterface) => this.pluginInterface = pluginInterface;

    /// <summary>De-duplicate, merge built-ins, and drop known bad IDs (obsolete/buff).</summary>
    public void EnsureBlockedIds()
    {
        BlockedStatusIds ??= new List<uint>();
        var builtin = new List<uint> { 2,3,4,5,7,13,1343,142,149,604,905,911,1257,1293,1294,1295,1296,
            1422,1579,1580,1681,1958,1959,1960,1961,2161,2162,2163,2164,2381,2382,2383,2384,2538,2539,2540,2541,
            2936,3202,3629,3694,3698,3699,3700,3701,3715,3716,3717,3718,3719,3737,3909 };
        // 20 = TP Bleed (obsolete mechanic), 21 = HP Boost (a buff, not a debuff).
        var removed = new List<uint> { 20, 21 };
        var merged = new List<uint>();
        foreach (var id in BlockedStatusIds)
            if (!removed.Contains(id) && !merged.Contains(id)) merged.Add(id);
        foreach (var id in builtin)
            if (!merged.Contains(id)) merged.Add(id);
        if (!merged.SequenceEqual(BlockedStatusIds))
        {
            BlockedStatusIds = merged;
            Save();
        }
    }

    public void Save() => pluginInterface?.SavePluginConfig(this);
}
