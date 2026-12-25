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
    public float AutoSelectRange { get; set; } = 60f;
    public bool AutoSelectRangeMigrated60 { get; set; } = false;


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
            5408,5411,5429,5455,5555,5710,5803,5804,
            // v1.1.8: all PvP / common damage-taken-up & vulnerability debuffs (Status.csv cat=2)
            56,60,64,126,140,200,202,348,375,424,429,430,
            435,438,444,447,455,471,472,473,493,494,546,563,
            578,589,590,595,596,636,637,638,645,657,658,659,
            691,695,714,784,806,893,934,974,975,976,994,1005,
            1006,1038,1054,1059,1062,1065,1138,1159,1162,1208,1242,1256,
            1291,1309,1312,1313,1314,1371,1380,1381,1401,1402,1406,1408,
            1412,1421,1426,1434,1451,1478,1499,1500,1501,1502,1566,1597,
            1654,1655,1717,1721,1753,1789,1845,1977,1986,2014,2035,2066,
            2077,2078,2090,2091,2123,2128,2129,2156,2185,2192,2213,2238,
            2239,2249,2260,2261,2301,2302,2340,2347,2357,2424,2425,2441,
            2504,2535,2558,2559,2586,2603,2733,2763,2764,2767,2909,2912,
            2940,2941,3029,3053,3085,3113,3133,3154,3157,3183,3241,3242,
            3254,3361,3366,3410,3411,3414,3415,3427,3428,3516,3518,3536,
            3557,3562,3576,3577,3588,3594,3667,3849,3906,4099,4111,4122,
            4160,4161,4162,4264,4283,4303,4306,4375,4451,4452,4471,4472,
            4476,4512,4574,4724,4725,4773,4774,4775,4776,4777,4778,4779,
            4780,4781,4782,4783,4784,4785,4786,4787,4791,4966,4967,5180,
            5181,5322,5323,5324,5325,5352,5353,5536,5537,5541,5542,
            // v1.1.10: DoT / healing-down / hard-control debuffs (incl. stun variants)
            11,18,19,106,118,119,129,143,144,161,162,163,
            172,179,180,181,188,189,191,213,235,236,244,246,
            248,250,264,265,266,267,268,269,270,271,272,273,
            275,282,283,284,285,286,287,288,289,295,314,320,
            323,324,335,339,343,344,352,371,376,377,378,379,
            387,389,402,421,422,434,437,467,468,476,484,485,
            486,491,492,498,503,506,508,516,530,531,532,533,
            534,535,559,560,569,591,603,605,619,623,624,629,
            642,643,663,666,677,686,693,697,713,715,716,725,
            741,769,779,798,801,809,838,843,854,900,937,940,
            979,1004,1011,1046,1047,1069,1073,1074,1077,1098,1105,1114,
            1117,1119,1147,1160,1201,1210,1214,1215,1228,1271,1283,1306,
            1319,1321,1322,1324,1326,1327,1328,1329,1370,1372,1377,1379,
            1386,1409,1417,1423,1443,1458,1459,1466,1474,1479,1498,1507,
            1508,1519,1527,1533,1576,1577,1578,1604,1626,1696,1714,1723,
            1728,1736,1768,1779,1787,1788,1790,1813,1837,1838,1866,1871,
            1881,1895,1899,1907,1940,1941,2019,2029,2039,2041,2067,2075,
            2076,2079,2080,2081,2082,2083,2084,2085,2086,2087,2088,2089,
            2093,2102,2103,2104,2149,2151,2159,2165,2170,2194,2199,2200,
            2202,2206,2229,2270,2305,2310,2389,2399,2401,2414,2426,2427,
            2432,2440,2486,2499,2505,2520,2529,2542,2614,2615,2616,2636,
            2646,2650,2651,2719,2721,2726,2735,2737,2738,2774,2795,2821,
            2825,2849,2852,2880,2892,2896,2900,2901,2913,2914,2915,2916,
            2917,2918,2919,2920,2921,2922,2935,2942,2943,2944,2945,2946,
            2947,2948,2949,2950,2951,2963,2967,2968,2977,2978,2993,3000,
            3038,3056,3058,3059,3060,3061,3062,3063,3064,3065,3066,3067,
            3068,3069,3070,3071,3072,3073,3074,3075,3076,3077,3078,3079,
            3080,3081,3082,3089,3090,3091,3108,3120,3121,3122,3174,3184,
            3190,3218,3227,3231,3237,3238,3239,3251,3261,3266,3267,3284,
            3288,3294,3312,3316,3318,3340,3341,3342,3353,3354,3359,3362,
            3390,3399,3407,3412,3461,3462,3467,3521,3537,3548,3559,3570,
            3571,3587,3636,3643,3692,3705,3706,3712,3754,3761,3767,3777,
            3778,3779,3780,3797,3798,3826,3871,3872,3883,3897,3917,3918,
            3919,3920,3921,3923,3924,3925,3926,3932,3943,3948,3965,3966,
            3967,3976,3981,3982,4068,4112,4137,4138,4149,4181,4184,4185,
            4248,4250,4269,4319,4335,4379,4380,4449,4466,4467,4480,4482,
            4499,4500,4503,4504,4511,4515,4537,4559,4563,4566,4568,4622,
            4652,4757,4829,4831,4880,4882,4883,4884,5058,5140,5141,5144,
            5183,5341,5384,5387,5425,5442,5469,5495,5496,5497,5498,5499,
            5500,5501,5553,5554,
            // v1.1.10b: 圣刻 / 刻印 / 魔印 debuffs
            1135,1136,1143,1144,1793,2373,2483,2485,2530,2533,2534,2661,2768,2769,2770,2771,2772,2773,3025,3308,3309,3310,3311,3391,3392,3393,3394,3395,3396,3397,3398,3478,3578,3579,3580,3581,3582,3583,3584,3695,3732,4372,5398,5399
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
        if (!AutoSelectRangeMigrated60)
        {
            AutoSelectRange = 60f;
            AutoSelectRangeMigrated60 = true;
            Save();
        }
    }

    public void Save() => pluginInterface?.SavePluginConfig(this);
}
