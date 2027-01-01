using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Potions;
using MegaCrit.Sts2.Core.Entities.Relics;
using MegaCrit.Sts2.Core.Events.Custom.CrystalSphereEvent.CrystalSphereItems;
using MegaCrit.Sts2.Core.Factories;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.PotionPools;
using MegaCrit.Sts2.Core.Models.RelicPools;
using MegaCrit.Sts2.Core.Random;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Unlocks;

namespace CardBlacklist2;

enum Kind { Card, Relic, Potion, Event, Ancient }

// Ein Eintrag der Auswahl: Karte, Relikt, Trank, Ereignis oder Ahnen-Angebot. Section ist die Zwischenüberschrift.
record Item(Kind Kind, string Id, string Title, bool Selectable, Func<string> Description, CardModel? Card = null,
    Func<Texture2D>? Icon = null, Func<IEnumerable<IHoverTip>>? Tips = null,
    string Section = "")
{
    string? _text;

    // Effekttext ohne Formatierung, wird erst bei der ersten Textsuche gebildet
    string Text
    {
        get
        {
            if (_text != null) return _text;
            try
            {
                // Symbole stehen als Bild im Text, für die Suche als Wort
                var text = Regex.Replace(Description(), @"\[img[^\]]*\](.*?)\[/img\]", m =>
                    m.Groups[1].Value.Contains("energy") ? Lang.T(" Energie ", " Energy ") :
                    m.Groups[1].Value.Contains("star") ? Lang.T(" Stern ", " Star ") : " ");
                _text = text.StripBbCode();
            }
            catch (Exception e)
            {
                GD.PrintErr($"[CardBlacklist2] {Id}: {e}");
                _text = "";
            }
            return _text;
        }
    }

    // Jedes Wort muss im Namen stehen. Ab einem "#" genügt auch der Effekttext.
    public bool Matches(string query)
    {
        var inText = false;
        foreach (var part in query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            inText |= part.StartsWith('#');
            var word = part.TrimStart('#');
            if (word == "" || Title.Contains(word, StringComparison.CurrentCultureIgnoreCase)) continue;
            if (!inText || !Text.Contains(word, StringComparison.CurrentCultureIgnoreCase)) return false;
        }
        return true;
    }
}

// Alles außer Karten steht mit Vorsilbe in den Presets, damit sie nie mit
// gleichnamigen Karten verwechselt werden. Karten behalten ihre alten Namen.
static class Items
{
    const string RelicPrefix = "RELIC.", PotionPrefix = "POTION.", EventPrefix = "EVENT.";

    public static string Key(RelicModel relic) => RelicPrefix + relic.Id.Entry;
    public static string Key(PotionModel potion) => PotionPrefix + potion.Id.Entry;
    public static string Key(EventModel e) => EventPrefix + e.Id.Entry;
    public static bool IsCard(string key) =>
        !key.StartsWith(RelicPrefix) && !key.StartsWith(PotionPrefix) && !key.StartsWith(EventPrefix);

    // Nur was das Spiel zufällig vergibt. Start-, Ahnen- und Ereignisrelikte sind fest vorgegeben.
    static bool Rollable(RelicModel r) =>
        r.Rarity is RelicRarity.Common or RelicRarity.Uncommon or RelicRarity.Rare or RelicRarity.Shop;
    public static bool Rollable(PotionModel p) =>
        p.Rarity is PotionRarity.Common or PotionRarity.Uncommon or PotionRarity.Rare;

    public static IEnumerable<RelicModel> Relics() => ModelDb.AllCharacters.Select(c => c.RelicPool)
        .Prepend(ModelDb.RelicPool<SharedRelicPool>()).SelectMany(p => p.AllRelics)
        .Where(Rollable).Concat(OwnRelics).Distinct();

    // Selbst gebaute Relikte aus dem Card Creator, falls der Mod da ist. Alle, auch Start- und
    // Ahnenrelikte: dort fragt der Card Creator vor dem Anbieten nach der Sperre.
    public static IEnumerable<RelicModel> OwnRelics => ModelDb.GetByIdOrNull<RelicPoolModel>(
            new ModelId(ModelDb.GetCategory(typeof(RelicPoolModel)), "CUSTOM_RELIC_POOL"))
        ?.GetUnlockedRelics(MegaCrit.Sts2.Core.Unlocks.UnlockState.all) ?? Enumerable.Empty<RelicModel>();

    public static IEnumerable<PotionModel> Potions() => ModelDb.AllCharacters.Select(c => c.PotionPool)
        .Prepend(ModelDb.PotionPool<SharedPotionPool>()).SelectMany(p => p.AllPotions).Where(Rollable).Distinct();
}

// Alle zufälligen Relikte (Kämpfe, Händler, Truhen, Ereignisse) kommen aus diesen Vorräten.
// Reihenfolge: aktive passender Seltenheit, dann andere aktive. Sind alle aktiven
// vergeben, liefert das Spiel von selbst sein Ersatzrelikt "Reif".
[HarmonyPatch]
static class RelicPatch
{
    static bool _retry;

    static IEnumerable<MethodBase> TargetMethods()
    {
        var types = new[] { typeof(RelicRarity), typeof(Func<RelicModel, bool>), typeof(IRunState) };
        yield return AccessTools.Method(typeof(RelicGrabBag), nameof(RelicGrabBag.PullFromFront), types);
        yield return AccessTools.Method(typeof(RelicGrabBag), nameof(RelicGrabBag.PullFromBack), types);
    }

    // Der gemeinsame Vorrat (Truhen) beachtet die Sperren aller Spieler
    static HashSet<string> Blocked(RelicGrabBag bag, IRunState run)
    {
        var owner = run.Players.FirstOrDefault(p => ReferenceEquals(p.RelicGrabBag, bag));
        var players = owner != null ? new[] { owner } : run.Players.ToArray();
        return players.SelectMany(p => Mod.BlockedFor(p) ?? new()).Where(k => !Items.IsCard(k)).ToHashSet();
    }

    static void Prefix(RelicGrabBag __instance, ref Func<RelicModel, bool> __1, IRunState __2, out bool __state)
    {
        __state = false;
        if (_retry) return; // der Filter ist dann schon eingebaut
        var blocked = Blocked(__instance, __2);
        if (blocked.Count == 0) return;
        var allowed = __1;
        __1 = relic => !blocked.Contains(Items.Key(relic)) && allowed(relic);
        __state = true;
    }

    // Das Spiel weicht nur auf höhere Seltenheiten aus, hier folgen die übrigen
    static void Postfix(MethodBase __originalMethod, RelicGrabBag __instance,
        Func<RelicModel, bool> __1, IRunState __2, bool __state, ref RelicModel? __result)
    {
        if (!__state || __result != null) return;
        _retry = true;
        try
        {
            var front = __originalMethod.Name == nameof(RelicGrabBag.PullFromFront);
            foreach (var rarity in new[] { RelicRarity.Common, RelicRarity.Shop })
                __result ??= front ? __instance.PullFromFront(rarity, __1, __2) : __instance.PullFromBack(rarity, __1, __2);
        }
        finally { _retry = false; }
    }
}

// Entfernt gesperrte Tränke, auch für Ereignisse, die direkt aus den Vorräten ziehen
[HarmonyPatch]
static class PotionPoolPatch
{
    static IEnumerable<MethodBase> TargetMethods() => AccessTools.GetTypesFromAssembly(typeof(PotionPoolModel).Assembly)
        .Where(t => typeof(PotionPoolModel).IsAssignableFrom(t))
        .Select(t => AccessTools.DeclaredMethod(t, nameof(PotionPoolModel.GetUnlockedPotions), new[] { typeof(UnlockState) }))
        .Where(m => m != null && !m.IsAbstract);

    static bool _checking;

    static void Postfix(UnlockState __0, ref IEnumerable<PotionModel> __result)
    {
        if (_checking) return; // eigene Abfrage unten, ungefiltert
        var player = Mod.PlayerOf(__0);
        if (player == null || Mod.BlockedFor(player) is not { Count: > 0 } blocked) return;
        bool Active(PotionModel p) => !Items.Rollable(p) || !blocked.Contains(Items.Key(p));
        // Ganz ohne aktive Tränke würde das Spiel abstürzen, dann gilt die Sperre nicht
        // (gezählt werden nur freigeschaltete)
        _checking = true;
        try
        {
            if (!player.Character.PotionPool.GetUnlockedPotions(__0)
                .Concat(ModelDb.PotionPool<SharedPotionPool>().GetUnlockedPotions(__0))
                .ToList().Any(p => Items.Rollable(p) && Active(p))) return;
        }
        finally { _checking = false; }
        __result = __result.Where(Active).ToList();
    }
}

// Gleicher Ablauf wie im Spiel, aber wenn die gewürfelte Seltenheit fehlt, kommt ein
// anderer aktiver Trank. Sind alle aktiven schon vergeben, dürfen sie sich wiederholen.
[HarmonyPatch]
static class PotionPatch
{
    static List<PotionModel> _options = new();

    [HarmonyPatch(typeof(PotionFactory), nameof(PotionFactory.GetPotionOptions)), HarmonyPostfix]
    static void Options(ref IEnumerable<PotionModel> __result) => __result = _options = __result.ToList();

    [HarmonyPatch(typeof(PotionFactory), "CreateRandomPotions"), HarmonyPrefix]
    static bool Create(IEnumerable<PotionModel> __0, int __1, Rng __2, ref IEnumerable<PotionModel> __result)
    {
        var options = __0.ToList();
        if (options.Count == 0) options = _options.ToList();
        if (options.Count == 0) return true;
        var left = options.ToList();
        var result = new List<PotionModel>();
        for (var i = 0; i < __1; i++)
        {
            var roll = __2.NextFloat();
            var rarity = roll <= 0.1f ? PotionRarity.Rare : roll <= 0.35f ? PotionRarity.Uncommon : PotionRarity.Common;
            if (left.Count == 0) left = options.ToList();
            var potion = Pick(left, rarity, __2);
            result.Add(potion);
            left.Remove(potion);
        }
        __result = result;
        return false;
    }

    static PotionModel Pick(List<PotionModel> potions, PotionRarity rarity, Rng rng)
    {
        var fitting = potions.Where(p => p.Rarity == rarity).ToList();
        return rng.NextItem(fitting.Count > 0 ? fitting : potions)!;
    }

    // Die Kristallkugel verlangt eine feste Seltenheit und stürzt ohne Treffer ab
    [HarmonyPatch(typeof(CrystalSpherePotion), nameof(CrystalSpherePotion.ToReward)), HarmonyPrefix]
    static bool Crystal(PotionRarity ____rarity, Player __0, Rng __1, ref Reward __result)
    {
        var options = PotionFactory.GetPotionOptions(__0).ToList();
        if (options.Count == 0 || options.Any(p => p.Rarity == ____rarity)) return true;
        __result = new PotionReward(Pick(options, ____rarity, __1).ToMutable(), __0).SetRng(__1);
        return false;
    }
}
