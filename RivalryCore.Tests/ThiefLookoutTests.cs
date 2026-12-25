using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using SimWorld = Meitou.Simulation.World;

namespace Rivalry.Tests;

/// <summary>
/// Who watches a burgling squad and how they spot a thief (<see cref="ThiefLookout"/>).
/// </summary>
public class ThiefLookoutTests
{
    /// <summary>
    /// The player's faction, the thieves (hostile to the player), a faction at war with the thieves and one neutral to them.
    /// </summary>
    static PopulationData Data()
    {
        var file = new FcsFile();
        file.Records.AddRange([
            Rec("204-gamedata.base", "Nameless"), Rec("70-a", "Thieves"), Rec("71-a", "Watch"), Rec("72-a", "Traders")]);
        var db = new GameDatabase();
        db.Apply(file, "test.mod");
        var data = PopulationData.Create(db, []);
        int p = data.FactionIndex("204-gamedata.base"), t = data.FactionIndex("70-a"), w = data.FactionIndex("71-a"), n = data.FactionIndex("72-a");
        data.Relations.Set(t, p, -90);
        data.Relations.Set(t, w, -90);
        data.Relations.Set(t, n, 0);
        return data;
    }

    static FcsRecord Rec(string id, string name) => new() { StringId = id, Flags = 0x10, Name = name, RecordType = FcsRecordType.Faction };

    static (SimWorld World, PopulationData Data) Make()
    {
        var data = Data();
        var walk = new OpenGroundWalkability((_, _) => 150);
        var world = new SimWorld(new WorldSettings { Seed = 3, Threads = 1, PublishSnapshots = false, MinPartitionSize = 1 }, walk);
        world.Player.Faction = data.FactionIndex("204-gamedata.base");
        world.GameHours = 12;
        return (world, data);
    }

    /// <summary>
    /// A character with the stealth and perception skills given, facing +Z (yaw 0).
    /// </summary>
    static int Spawn(SimWorld world, int faction, Vector3 at, float stealth = 0, float perception = 0, bool sneaks = false)
    {
        var stats = new CharacterStats();
        stats[StatsEnumerated.Stealth] = stealth;
        stats[StatsEnumerated.Perception] = perception;
        var cold = new CharacterCold
        {
            Name = $"c{world.Characters.HighWater}",
            Faction = faction,
            IsPlayer = faction == world.Player.Faction,
            Stats = stats,
            RecordId = "r",
        };
        if (sneaks) cold.Orders |= CharacterOrders.Sneak;
        var id = world.Characters.Spawn(new CharacterHot { Alive = true, Position = at }, cold, world.Tick);
        return id.Slot;
    }

    [Fact]
    public void Watchers_are_the_player_their_hired_hands_and_the_thieves_enemies()
    {
        var (world, data) = Make();
        int thieves = data.FactionIndex("70-a");
        var relations = data.Relations;
        CharacterCold Cold(int faction) => world.Characters.Cold(Spawn(world, faction, new Vector3(0, 150, 0)))!;

        Assert.True(ThiefLookout.Watches(world, relations, Cold(world.Player.Faction), thieves));
        Assert.True(ThiefLookout.Watches(world, relations, Cold(data.FactionIndex("71-a")), thieves));
        Assert.False(ThiefLookout.Watches(world, relations, Cold(data.FactionIndex("72-a")), thieves));
        Assert.False(ThiefLookout.Watches(world, relations, Cold(thieves), thieves));
    }

    [Fact]
    public void A_players_perception_comes_off_the_thiefs_stealth_and_an_npcs_does_not()
    {
        var (world, data) = Make();
        var thief = world.Characters.Cold(Spawn(world, data.FactionIndex("70-a"), default, stealth: 50))!;
        var sharp = world.Characters.Cold(Spawn(world, world.Player.Faction, default, perception: 30))!;
        var keen = world.Characters.Cold(Spawn(world, world.Player.Faction, default, perception: 80))!;
        var guard = world.Characters.Cold(Spawn(world, data.FactionIndex("71-a"), default, perception: 30))!;

        Assert.Equal(Orders.Stealth(thief) - ThiefLookout.Perception(sharp), ThiefLookout.Stealth(sharp, thief), 5);
        Assert.Equal(0, ThiefLookout.Stealth(keen, thief));
        Assert.Equal(Orders.Stealth(thief), ThiefLookout.Stealth(guard, thief));
        Assert.Equal(StatGetter.Get(sharp, StatsEnumerated.Perception, unmodified: false) / 100, ThiefLookout.Perception(sharp), 5);
    }

    [Fact]
    public void A_full_meter_empties_in_the_games_260_seconds_and_a_sleeper_fills_none()
    {
        Assert.Equal(0, ThiefLookout.Emptied(1, ThiefLookout.EmptySeconds), 5);
        Assert.Equal(0.25f, ThiefLookout.Filled(0.25f, 1, 0.5f, 0, 10));
        Assert.True(ThiefLookout.Filled(0, 1, 0.5f, 1, 1) > 0);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void A_player_character_spots_a_thief_ahead_but_not_one_behind(bool ahead, bool spotted)
    {
        var (world, data) = Make();
        int faction = data.FactionIndex("70-a");
        Spawn(world, world.Player.Faction, new Vector3(2000, 150, 2000), perception: 20);
        int thief = Spawn(world, faction, new Vector3(2000, 150, ahead ? 2150 : 1850), stealth: 40, sneaks: true);
        var lookout = new ThiefLookout(ownMeters: true);

        int spotter = -1;
        for (int k = 0; k < 120 && spotter < 0; k++)
        {
            world.RunTicks(1);
            spotter = lookout.Step(world, faction, [thief], world.TickSeconds);
        }

        Assert.Equal(spotted, spotter >= 0);
    }

    [Fact]
    public void A_keener_eye_spots_a_thief_sooner()
    {
        Assert.True(TicksToSpot(perception: 60) < TicksToSpot(perception: 0));
    }

    /// <summary>
    /// The ticks a player character with the perception given takes to spot a stealth 50 thief sneaking 400 ahead of it (a large number for never).
    /// </summary>
    static int TicksToSpot(float perception)
    {
        var (world, data) = Make();
        int faction = data.FactionIndex("70-a");
        Spawn(world, world.Player.Faction, new Vector3(2000, 150, 2000), perception: perception);
        int thief = Spawn(world, faction, new Vector3(2000, 150, 2400), stealth: 50, sneaks: true);
        var lookout = new ThiefLookout(ownMeters: true);
        for (int k = 0; k < 3000; k++)
        {
            world.RunTicks(1);
            if (lookout.Step(world, faction, [thief], world.TickSeconds) >= 0) return k;
        }

        return int.MaxValue;
    }

    [Fact]
    public void Marking_is_safe_on_any_engine()
    {
        var (world, data) = Make();
        int thief = Spawn(world, data.FactionIndex("70-a"), default, stealth: 50, sneaks: true);
        var id = world.Characters.IdOf(thief);

        ThiefLookout.Mark(world, [id], true);
        ThiefLookout.Mark(world, [id], false);
    }
}
