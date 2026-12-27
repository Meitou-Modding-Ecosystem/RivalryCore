using System.Reflection;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Simulation;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Player;

namespace Rivalry;

/// <summary>
/// Who watches a burgling squad and whether one of them has spotted a thief (docs/rivalry-core.md "Spotting thieves"). A watcher is any awake
/// character hostile to the thieves: the player's characters, those on a contract for one (hired or base-defence mercenaries), and any faction
/// hostile to the thieves'. Each spots a sneaking thief as an NPC spots the player's sneaker: the view cone, the light, the thief's stealth and
/// posture, the watcher's task; a player's character tests the thief's stealth less its own Perception. With the engine's contested sneaking
/// (<c>CharacterCold.ContestedSneak</c>, found by reflection) the game's own spot meters decide for every watcher; without it, the player's
/// characters (who see all round in the game) use this lookout's meter and the rest the game's. Not saved: after a load the meters start empty.
/// </summary>
/// <param name="ownMeters">Whether the player's characters use this lookout's meters: by default only on an engine without contested sneaking.</param>
internal sealed class ThiefLookout(bool? ownMeters = null)
{
    #region State

    /// <summary>
    /// The seconds a full meter takes to empty once the watcher no longer sees the thief (the game's 260).
    /// </summary>
    public const float EmptySeconds = 260;

    /// <summary>
    /// How full a meter must already be for its thief to be seen (the game's 1).
    /// </summary>
    public const float Full = 1;

    /// <summary>
    /// How far from every thief a character is too far to watch: twice the game's outdoor sight, past any race's range.
    /// </summary>
    public const float Reach = 2 * AggroSystem.OutdoorSight;

    /// <summary>
    /// The engine's <c>CharacterCold.ContestedSneak</c> setter, or null on an engine without it.
    /// </summary>
    static readonly Action<CharacterCold, bool>? Contest = ContestSetter();

    /// <summary>
    /// Each watcher's meter on each thief, for the player's characters while the engine has no contested sneaking.
    /// </summary>
    readonly Dictionary<(CharacterId Watcher, CharacterId Thief), float> _meters = [];

    /// <summary>
    /// Whether the player's characters use this lookout's meters rather than the game's.
    /// </summary>
    readonly bool _ownMeters = ownMeters ?? !EngineContests;

    /// <summary>
    /// Whether the engine spots marked sneakers itself (<c>CharacterCold.ContestedSneak</c>).
    /// </summary>
    public static bool EngineContests => Contest is not null;

    /// <summary>
    /// The meter a watcher has on a thief in this lookout (0: none).
    /// </summary>
    public float Meter(CharacterId watcher, CharacterId thief) => _meters.GetValueOrDefault((watcher, thief));

    /// <summary>
    /// Finds the engine's setter once.
    /// </summary>
    static Action<CharacterCold, bool>? ContestSetter()
    {
        var property = typeof(CharacterCold).GetProperty("ContestedSneak", BindingFlags.Public | BindingFlags.Instance);
        if (property is not { CanWrite: true } || property.PropertyType != typeof(bool)) return null;

        return property.SetMethod!.CreateDelegate<Action<CharacterCold, bool>>();
    }

    #endregion

    #region Marking

    /// <summary>
    /// Marks the characters as contested sneakers for the engine, or clears the mark; nothing on an engine without it. The mark is not saved, so a
    /// run sets it again on every step while its squad sneaks.
    /// </summary>
    public static void Mark(World world, IEnumerable<CharacterId> members, bool on)
    {
        if (Contest is null) return;

        foreach (var id in members)
        {
            if (world.Characters.TryResolveNext(id, out int slot) && world.Characters.Cold(slot) is { } c) Contest(c, on);
        }
    }

    #endregion

    #region Looking

    /// <summary>
    /// One look by every watcher at the sneaking thieves of faction <paramref name="faction"/>, <paramref name="seconds"/> after the last: the slot
    /// of the first watcher (lowest slot) that has spotted one, or -1.
    /// </summary>
    public int Step(World world, int faction, IReadOnlyList<int> thieves, float seconds)
    {
        var table = world.Characters;
        var aggro = world.SystemOf<AggroSystem>();
        var looked = new HashSet<(CharacterId, CharacterId)>();
        int spotter = -1;
        for (int slot = 0; slot < table.HighWater; slot++)
        {
            if (!table.Next[slot].Alive || !Near(world, slot, thieves)) continue;
            if (table.Cold(slot) is not { } c || !Watches(world, aggro?.Relations, c, faction)) continue;

            foreach (int thief in thieves)
            {
                if (Spots(world, aggro, (slot, c), thief, seconds, looked) && spotter < 0) spotter = slot;
            }
        }

        Fade(looked, seconds);
        return spotter;
    }

    /// <summary>
    /// Whether the character in <paramref name="slot"/> stands within <see cref="Reach"/> of a thief.
    /// </summary>
    static bool Near(World world, int slot, IReadOnlyList<int> thieves)
    {
        var at = world.Characters.Next[slot].Position;
        foreach (int thief in thieves)
        {
            if (System.Numerics.Vector3.DistanceSquared(at, world.Characters.Next[thief].Position) <= Reach * Reach) return true;
        }

        return false;
    }

    /// <summary>
    /// Whether the watcher has spotted the thief: the game's meter, or for a player's character on an engine without contested sneaking this
    /// lookout's, filled by this look.
    /// </summary>
    bool Spots(World world, AggroSystem? aggro, (int Slot, CharacterCold Cold) watcher, int thief, float seconds,
        HashSet<(CharacterId, CharacterId)> looked)
    {
        var table = world.Characters;
        if (table.Cold(thief) is not { } target) return false;
        if (!_ownMeters || !watcher.Cold.IsPlayer) return aggro?.Spotted(watcher.Slot, table.IdOf(thief)) == true;

        var key = (table.IdOf(watcher.Slot), table.IdOf(thief));
        float stealth = Stealth(watcher.Cold, target);
        float v = View(world, watcher.Slot, watcher.Cold, thief, target, stealth);
        if (v <= 0) return false;

        looked.Add(key);
        float before = _meters.GetValueOrDefault(key);
        _meters[key] = Filled(before, v, stealth, Orders.Alertness(watcher.Cold), seconds);
        return before > Full;
    }

    /// <summary>
    /// Every meter of a pair not in view empties; an empty one is dropped.
    /// </summary>
    void Fade(HashSet<(CharacterId, CharacterId)> looked, float seconds)
    {
        foreach (var key in _meters.Keys.Where(k => !looked.Contains(k)).ToList())
        {
            float left = Emptied(_meters[key], seconds);
            if (left <= 0) _meters.Remove(key);
            else _meters[key] = left;
        }
    }

    #endregion

    #region Rules

    /// <summary>
    /// Whether <paramref name="c"/> watches for thieves of faction <paramref name="faction"/>: awake, of another faction, and one of the player's
    /// characters (unless allied with the thieves), on a contract for one, or of a faction at enmity with the thieves either way
    /// (<see cref="AggroSystem.IsEnemy"/>: hostile and not coexisting). A wild animal does not watch.
    /// </summary>
    public static bool Watches(World world, FactionRelations? relations, CharacterCold c, int faction)
    {
        if (c.Faction == faction || c.Medical is { Incapacitated: true }) return false;
        if (c.IsPlayer) return relations is null || !relations.IsAlly(c.Faction, faction);
        if (c.Animal is not null) return false;
        if (HiredByPlayer(world, c)) return true;

        return relations is not null && (AggroSystem.IsEnemy(relations, c.Faction, faction) || AggroSystem.IsEnemy(relations, faction, c.Faction));
    }

    /// <summary>
    /// Whether the squad of <paramref name="c"/> runs a contract for one of the player's characters (the squad AI's mission employer while it has a
    /// contract: hired mercenaries, base-defence mercenaries).
    /// </summary>
    public static bool HiredByPlayer(World world, CharacterCold c)
    {
        var board = c.Ai?.Squad.Ai ?? (c.SquadId >= 0 ? world.Squads.Find(c.SquadId)?.Ai : null);
        if (board is not { Contract: not null, MissionEmployer.IsNone: false }) return false;

        return world.Characters.TryResolveNext(board.MissionEmployer, out int slot) && world.Characters.Cold(slot) is { IsPlayer: true };
    }

    /// <summary>
    /// The stealth term a watcher tests a thief with: the thief's (<see cref="Orders.Stealth"/>, 0 to 1), less a player's character's Perception
    /// share (<see cref="Perception"/>), at least 0.
    /// </summary>
    public static float Stealth(CharacterCold watcher, CharacterCold thief)
    {
        float stealth = Orders.Stealth(thief);
        return watcher.IsPlayer ? MathF.Max(0, stealth - Perception(watcher)) : stealth;
    }

    /// <summary>
    /// A character's Perception as a share of 100, the crossbows' term: the skill with the worn gear's bonus, the light and the body
    /// (<see cref="StatGetter"/>), clamped to [0, 1].
    /// </summary>
    public static float Perception(CharacterCold c) => Math.Clamp(StatGetter.Get(c, StatsEnumerated.Perception, unmodified: false) * 0.01f, 0, 1);

    /// <summary>
    /// The view factor of a watcher on a sneaking thief as an NPC sees a sneaking player (<see cref="AggroSystem.SneakVisibility"/>): its facing,
    /// the range with the light of both (<see cref="SightMap.Range"/>), the stealth and a crawler's posture; 0 out of view, or when the game's senses
    /// find no line of sight. Without the game's sight the line is taken as clear.
    /// </summary>
    static float View(World world, int slot, CharacterCold watcher, int target, CharacterCold thief, float stealth)
    {
        var eye = world.Characters.Next[slot];
        var at = world.Characters.Next[target].Position;
        float range = world.Sight.Range(slot, target, AggroSystem.RangeOf(watcher, AggroSystem.OutdoorSight));
        float posture = thief.Medical is { Crawling: true } or { Prone: true } ? 0.5f : 1;
        float v = AggroSystem.SneakVisibility(eye.Position, eye.Yaw, at, range, stealth, posture);
        if (v <= 0) return 0;

        return InLine(world, slot, target) ? v : 0;
    }

    /// <summary>
    /// Whether the game's senses of the watcher saw the thief at their last look (in range, nothing in the way); true without the game's sight.
    /// Read from the entry, as <c>SenseBlock.Sees</c> is newer than the floor.
    /// </summary>
    static bool InLine(World world, int slot, int target)
    {
        if (world.SystemOf<AggroSystem>() is not { } sight) return true;

        return sight.SensesOf(slot) is { } senses && senses.TryGet(world.Characters.IdOf(target), out var entry) && entry.Seen;
    }

    /// <summary>
    /// A meter after <paramref name="seconds"/> in view at <paramref name="v"/>: it fills by the seconds over the game's spot time
    /// (<see cref="Orders.SpotSeconds"/>), with no cap; a watcher with no alertness (asleep) adds nothing.
    /// </summary>
    public static float Filled(float meter, float v, float stealth, float alertness, float seconds)
    {
        if (alertness <= 0) return meter;

        return meter + seconds / Orders.SpotSeconds(v, stealth, alertness);
    }

    /// <summary>
    /// A meter after <paramref name="seconds"/> out of view: it falls by the seconds over <see cref="EmptySeconds"/>.
    /// </summary>
    public static float Emptied(float meter, float seconds) => meter - seconds / EmptySeconds;

    #endregion
}
