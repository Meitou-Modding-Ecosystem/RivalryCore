# Service Record: API for other Meitou mods

[PZA's Service Record for Meitou](https://github.com/Meitou-Modding-Ecosystem/PZAMeitouServiceRecord) (from 0.1.9) keeps a combat record for
every fighter: what each one deals and takes, who they drop, the biggest hit, a rank, and an After-Action Report for each battle. It has a
small read-only class other mods can call, in the style of [The Wasteland Remembers' API](wasteland-remembers-api.md), so mods can use those
numbers without counting hits themselves and without depending on each other. Find it by reflection; if the mod isn't installed you get null
and carry on.

```csharp
static readonly Type? Sr = AppDomain.CurrentDomain.GetAssemblies()
    .FirstOrDefault(a => a.GetName().Name == "PZAServiceRecord.Meitou")
    ?.GetType("PZA.ServiceRecord.Meitou.ServiceRecordApi");

static object? Call(string name, params object[] args) => Sr?.GetMethod(name)?.Invoke(null, args);

// examples
var stats = Call("Stats", "Beep") as IReadOnlyDictionary<string, object>;   // empty when Service Record has no record for Beep
int kos = stats is not null && stats.TryGetValue("KnockoutsDealt", out var k) ? (int)k : 0;
var battles = Call("Battles", 0.0) as IReadOnlyList<IReadOnlyDictionary<string, object>>;
```

Assemblies load in any order, so look the type up on first use (in a tick), not in your mod's Initialize. Call from the game thread (a
system tick, a dialogue condition or effect). Nothing throws: before a game is loaded, or for a name it doesn't know, you get an empty
dictionary, an empty string or an empty list. Only plain types are used: strings, numbers, bools, lists of strings and string-keyed
dictionaries. Characters are named as the game shows them; when two share a name, the player's own comes first.

`Version` goes up when something is added. Nothing is removed and nothing changes meaning, so check `Version >= n` for what you need.

## Version 1

| Member | What it does |
|---|---|
| `int Version` (const) | 1 (Service Record for Meitou 0.1.9) |
| `bool Ready` | A game is loaded and Service Record is running |
| `IReadOnlyDictionary<string, object> Stats(string character)` | One character's combat record (keys below); empty when there is none |
| `string Rank(string character)` | The character's rank: `Recruit`, `Scrapper`, `Blade`, `Veteran`, `Blooded`, `Hardened`, `Champion` or `Legend`; empty when there is no record |
| `IReadOnlyList<IReadOnlyDictionary<string, object>> Battles(double since)` | This session's battle reports that began at or after `since` game hours (Meitou's clock, total game hours; 0 for all), oldest first, at most 500 (keys below) |

**`Stats` keys.** Counts are `int`, damage is `double`, never negative or NaN.

| Key | Meaning |
|---|---|
| `Name` | The name asked for |
| `Kills`, `KnockoutsDealt`, `LimbsTaken` | What this fighter did to others (a kill goes to the last hit before the death; a death more than 10 game minutes after the last hit is "died of wounds" and nobody's kill) |
| `KnockoutsSuffered`, `TimesKnockedOut`, `LimbsLost` | What was done to them (`KnockoutsSuffered`: knocked out by an enemy) |
| `DamageDealt`, `DamageTaken`, `BiggestHit` (`double`), `BiggestHitOn` (`string`) | Damage, and the single biggest blow and who took it |
| `OneHitKnockouts`, `OneHitKills` | Downed a fresh enemy with one blow |
| `Fights` | Battles this fighter was in (an After-Action Report was written) |
| `FriendlyFireHits`, `FriendlyFireKnockouts`, `FriendlyFireDamage` | Blows on their own side, counted apart and never as kills or knockouts |
| `Merit` (`double`), `Rank` (`string`), `RankIndex` (`int`, 0 to 7) | The rank and the merit it comes from: kills x 3 + knockouts x 2 + limbs x 2 + fights + damage dealt / 250 |

**`Battles` keys.**

| Key | Meaning |
|---|---|
| `Number` (`int`) | The report's number (it carries on across sessions in the player's report archive) |
| `StartHours`, `EndHours` (`double`) | When it began and ended, in game hours; -1 when unknown |
| `Day` (`int`) | The day it began, as the report's title shows it; -1 when unknown |
| `Side`, `Enemy` | The player's faction, and the enemy as the report names them (e.g. `Dust Bandits`); empty when unnamed |
| `Place`, `PlaceOwner` | The town it was fought in and whose it is; empty in the open |
| `Outcome` | `broken` (the enemy broke), `beaten-off`, `hard-win`, `overrun` (the player's side lost), `unclear` |
| `Raid` (`bool`) | They came to the player (a raid) rather than the other way round |
| `EnemyCount`, `EnemyDown`, `OursCount`, `OursDown`, `OursDownByUs` (`int`) | How many fought on each side, how many went down, and how many of the player's went down to their own side |
| `Ours`, `Enemies` (`IReadOnlyList<string>`) | Who fought, by name |
| `Title`, `Text` (`string`) | The report itself, in English, without colour codes |

The reports are those written this session: older ones live in the player's report archive (one text file per faction), not in the API.

## Reading The Wasteland Remembers

Service Record reads TWR's `Titles(character)` ([WastelandApi version 5](wasteland-remembers-api.md)) and shows each fighter's titles on
its Fighter page, under the name: deeds and titles stay TWR's, Service Record only shows them. It looks `WastelandApi` up by reflection from
the tick, checks `Version >= 5` before calling `Titles`, and reads the answer defensively (at most 12 titles of up to 60 characters). Without
TWR, or with an older TWR, the page simply has no titles line: Service Record never needs TWR. Players can switch the line off
(Settings > Mods: "Show The Wasteland Remembers' titles", on by default).

## Ideas it's meant for

- A squad record or a story mod: show Service Record's numbers instead of counting kills separately, so the player sees one kill total.
- Town talk, a history or a recap: `Battles(since)` gives each fight's enemy, place, outcome and who fought ("the squad that broke a Dust
  Bandit raid at Stack"), with the full report text when you want it.
- A rival, a bounty or a war mod: who on the player's squad is most dangerous (`Stats`, `Rank`) before choosing whom to go after.

Questions or requests for more: [RivalryCore#140](https://github.com/Meitou-Modding-Ecosystem/RivalryCore/issues/140), or an issue on
[PZAMeitouServiceRecord](https://github.com/Meitou-Modding-Ecosystem/PZAMeitouServiceRecord).
