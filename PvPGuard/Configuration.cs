using System;
using System.Collections.Generic;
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
    public bool NoFallDamage { get; set; } = true;

    /// <summary>Swallow charm/fear forced-move actions.</summary>
    public bool IgnoreCharmFear { get; set; } = true;

    /// <summary>Show a small on-screen indicator when a protection is active.</summary>
    public bool ShowIndicator { get; set; } = false;

    /// <summary>Debuff status IDs to suppress when AntiStatus is enabled.</summary>
    public List<uint> BlockedStatusIds { get; set; } = new()
    {
        2,    // Stun
        3,    // Sleep
        4,    // Bind
        5,    // Heavy
        7,    // Silence
        13,   // Paralysis (old)
        20,   // Paralysis
        21,   // Slow
        1343, // Paralysis (PvP)
    };

    [NonSerialized] private IDalamudPluginInterface? pluginInterface;

    public void Initialize(IDalamudPluginInterface pluginInterface) => this.pluginInterface = pluginInterface;

    public void Save() => pluginInterface?.SavePluginConfig(this);
}
