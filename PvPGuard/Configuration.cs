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
        var builtin = new List<uint> {
            1,2,3,4,5,6,7,9,13,17,66,142,
            149,193,201,216,227,280,292,296,401,423,442,457,
            463,482,487,504,510,561,564,604,606,609,610,620,
            625,626,634,667,668,674,711,770,774,783,800,822,
            823,896,901,905,911,926,930,939,961,986,988,990,
            991,996,997,1010,1055,1060,1092,1113,1150,1153,1254,1257,
            1258,1284,1287,1293,1294,1295,1296,1343,1345,1346,1347,1348,
            1363,1389,1391,1399,1400,1422,1460,1462,1477,1497,1509,1510,
            1511,1513,1521,1522,1579,1580,1596,1614,1681,1726,1731,1757,
            1758,1762,1785,1849,1908,1947,1950,1953,1958,1959,1960,1961,
            1963,2109,2148,2150,2161,2162,2163,2164,2246,2251,2252,2266,
            2271,2285,2286,2381,2382,2383,2384,2407,2408,2518,2538,2539,
            2540,2541,2573,2656,2658,2824,2910,2936,2953,2961,2973,2974,
            2975,2983,3007,3021,3022,3023,3024,3055,3057,3134,3165,3202,
            3219,3249,3262,3278,3279,3283,3286,3287,3324,3363,3408,3421,
            3457,3463,3464,3465,3466,3476,3479,3480,3481,3501,3513,3519,
            3523,3538,3539,3540,3541,3547,3549,3552,3624,3625,3629,3694,
            3697,3698,3699,3700,3701,3702,3703,3713,3715,3716,3717,3718,
            3719,3730,3737,3744,3746,3749,3750,3755,3776,3782,3789,3809,
            3810,3811,3822,3908,3909,3942,3963,3980,3983,4065,4066,4132,
            4150,4163,4167,4210,4340,4350,4374,4377,4378,4433,4445,4470,
            4510,4578,4801,4802,4891,4894,5043,5047,5142,5143,5174,5177,
            5188,5192,5193,5194,5195,5347,5349,5382,5383,5388,5396,5407,
            5408,5411,5429,5455,5555,5710,5803,5804
        };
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
