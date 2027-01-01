using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Extensions;
using MegaCrit.Sts2.Core.Factories;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Random;
using MegaCrit.Sts2.Core.Runs;

namespace CardBlacklist2;

// PoolPatch lässt pro Seltenheit ein paar gesperrte Karten als Reserve im Pool.
// Hier, wo der genaue Bedarf bekannt ist, gilt diese Reihenfolge:
//   1. aktive Karten, die zur Vorgabe passen (Typ, Seltenheit, Pool)
//   2. andere aktive Karten, auch wenn sie nicht zur Vorgabe passen
//   3. gesperrte Karten, nur wenn sonst nichts übrig ist
static class Strict
{
    public static bool Rollable(CardModel c) =>
        c.Rarity is CardRarity.Common or CardRarity.Uncommon or CardRarity.Rare;

    // null = für diesen Spieler ist nichts gesperrt
    public static HashSet<string>? Blocked(Player player) =>
        Mod.BlockedFor(player) is { } blocked && blocked.Any(Items.IsCard) ? blocked : null;

    public static List<CardModel> Active(IEnumerable<CardModel> cards, HashSet<string> blocked) =>
        cards.Where(c => Rollable(c) && !blocked.Contains(c.Id.Entry)).Distinct().ToList();

    // Aktive Karten aus den genannten Pools, sonst aus dem Pool des eigenen Charakters
    public static List<CardModel> Substitutes(Player player, HashSet<string> blocked,
        IEnumerable<CardPoolModel> pools, Func<CardModel, bool> allowed)
    {
        List<CardModel> From(IEnumerable<CardPoolModel> source) => Active(source.SelectMany(p =>
            p.GetUnlockedCards(player.UnlockState, player.RunState.CardMultiplayerConstraint)), blocked)
            .Where(allowed).ToList();
        var found = From(pools);
        return found.Count > 0 ? found : From(new[] { player.Character.CardPool });
    }
}

// Kartenbelohnungen: wird für jede einzelne Karte der Belohnung aufgerufen
[HarmonyPatch]
static class RewardPatch
{
    // Karten, die in dieser Belohnung schon liegen; null = gerade keine Belohnung
    public static List<CardModel>? Picked;

    static MethodBase TargetMethod() => AccessTools.Method(typeof(CardFactory), "CreateForReward",
        new[] { typeof(Player), typeof(IEnumerable<CardModel>), typeof(CardCreationOptions) });

    static void Prefix(IEnumerable<CardModel> __1, out List<CardModel>? __state)
    {
        __state = Picked;
        Picked = __1.ToList();
    }

    static void Finalizer(List<CardModel>? __state) => Picked = __state;
}

[HarmonyPatch(typeof(CardCreationOptions), nameof(CardCreationOptions.GetPossibleCards))]
static class PossibleCardsPatch
{
    static void Postfix(CardCreationOptions __instance, Player __0, ref IEnumerable<CardModel> __result)
    {
        if (RewardPatch.Picked is not { } picked || Strict.Blocked(__0) is not { } blocked) return;
        var all = __result.ToList();
        __result = all;
        // Vorgaben wie "nur Flüche" oder "nur antike Karten" nicht anfassen
        if (all.Count > 0 && !all.Any(Strict.Rollable)) return;

        var active = Strict.Active(all, blocked).Except(picked).ToList();
        if (active.Count == 0)
            active = Strict.Substitutes(__0, blocked, __instance.CardPools, c => !picked.Contains(c));
        if (active.Count > 0) __result = active;
    }
}

// Händler: merkt sich, was im Laden schon ausliegt, damit Ersatzkarten nicht doppelt vorkommen
[HarmonyPatch(typeof(MerchantCardEntry), nameof(MerchantCardEntry.Populate))]
static class MerchantPopulatePatch
{
    public static HashSet<CardModel> Offered = new();

    static void Prefix(MerchantInventory? ____inventory) =>
        Offered = ____inventory?.CardEntries.Select(e => e.CreationResult?.Card.CanonicalInstance)
            .OfType<CardModel>().ToHashSet() ?? new();

    static void Finalizer() => Offered = new();

    // Liefert null, wenn die Vorgabe erfüllbar ist oder gar keine aktive Karte übrig ist
    public static CardModel? Substitute(Player player, ref IEnumerable<CardModel> cards, Func<CardModel, bool> fits)
    {
        if (Strict.Blocked(player) is not { } blocked) return null;
        var all = cards.ToList();
        cards = all;
        var active = Strict.Active(all, blocked);
        if (active.Any(fits))
        {
            cards = active;
            return null;
        }
        if (active.Count == 0)
        {
            var offered = Offered;
            active = Strict.Substitutes(player, blocked, Array.Empty<CardPoolModel>(), c => !offered.Contains(c));
        }
        if (active.Count == 0) return null;
        cards = active;
        return player.PlayerRng.Shops.NextItem(active);
    }
}

[HarmonyPatch(typeof(CardFactory), nameof(CardFactory.CreateForMerchant),
    typeof(Player), typeof(IEnumerable<CardModel>), typeof(CardType))]
static class MerchantTypePatch
{
    static void Prefix(Player __0, ref IEnumerable<CardModel> __1, ref CardType __2)
    {
        var type = __2;
        if (MerchantPopulatePatch.Substitute(__0, ref __1, c => c.Type == type) is { } card) __2 = card.Type;
    }
}

[HarmonyPatch(typeof(CardFactory), nameof(CardFactory.CreateForMerchant),
    typeof(Player), typeof(IEnumerable<CardModel>), typeof(CardRarity))]
static class MerchantRarityPatch
{
    static void Prefix(Player __0, ref IEnumerable<CardModel> __1, ref CardRarity __2)
    {
        var rarity = __2;
        if (MerchantPopulatePatch.Substitute(__0, ref __1, c => c.Rarity == rarity) is { } card) __2 = card.Rarity;
    }
}

// Im Kampf erzeugte Karten (Tränke, Entdeckung usw.), ohne Wiederholungen
[HarmonyPatch(typeof(CardFactory), nameof(CardFactory.GetDistinctForCombat))]
static class DistinctCombatPatch
{
    static void Prefix(Player __0, ref IEnumerable<CardModel> __1, int __2, Rng __3)
    {
        if (Strict.Blocked(__0) is not { } blocked) return;
        var all = CardFactory.FilterForCombat(__1).ToList();
        var chosen = Strict.Active(all, blocked);
        if (chosen.Count < __2)
            Fill(Strict.Substitutes(__0, blocked, Array.Empty<CardPoolModel>(), c => c.CanBeGeneratedInCombat));
        if (chosen.Count < __2) Fill(all);
        __1 = chosen;

        void Fill(List<CardModel> more) =>
            chosen.AddRange(more.Except(chosen).ToList().TakeRandom(__2 - chosen.Count, __3).ToList());
    }
}

// Wie oben, aber Wiederholungen sind erlaubt: eine aktive Karte genügt
[HarmonyPatch(typeof(CardFactory), nameof(CardFactory.GetForCombat))]
static class CombatPatch
{
    static void Prefix(Player __0, ref IEnumerable<CardModel> __1)
    {
        if (Strict.Blocked(__0) is not { } blocked) return;
        var all = CardFactory.FilterForCombat(__1).ToList();
        var active = Strict.Active(all, blocked);
        if (active.Count == 0)
            active = Strict.Substitutes(__0, blocked, Array.Empty<CardPoolModel>(), c => c.CanBeGeneratedInCombat);
        __1 = active.Count > 0 ? active : all;
    }
}

// Verwandeln
[HarmonyPatch(typeof(CardFactory), "GetFilteredTransformationOptions")]
static class TransformPatch
{
    static void Postfix(CardModel __0, bool __2, ref CardModel[] __result)
    {
        if (Strict.Blocked(__0.Owner) is not { } blocked) return;
        // Flüche und Statuskarten werden wieder zu Flüchen bzw. Statuskarten
        if (!__result.Any(Strict.Rollable))
        {
            var allowed = __result.Where(c => !blocked.Contains(c.Id.Entry)).ToArray();
            if (allowed.Length > 0) __result = allowed;
            return;
        }
        var active = Strict.Active(__result, blocked);
        if (active.Count == 0)
            active = Strict.Substitutes(__0.Owner, blocked, Array.Empty<CardPoolModel>(),
                c => c.Id != __0.Id && (!__2 || c.CanBeGeneratedInCombat));
        if (active.Count > 0) __result = active.ToArray();
    }
}

// Kartenpakete aus dem Relikt ScrollBoxes: gesperrte Karten gegen aktive tauschen
[HarmonyPatch(typeof(ScrollBoxes), nameof(ScrollBoxes.GenerateRandomBundles))]
static class BundlePatch
{
    static void Postfix(Player __0, List<IReadOnlyList<CardModel>> __result)
    {
        if (Strict.Blocked(__0) is not { } blocked) return;
        var used = __result.SelectMany(b => b).ToHashSet();
        for (var i = 0; i < __result.Count; i++)
        {
            var bundle = __result[i].ToList();
            for (var j = 0; j < bundle.Count; j++)
            {
                if (!blocked.Contains(bundle[j].Id.Entry)) continue;
                var options = Strict.Substitutes(__0, blocked, Array.Empty<CardPoolModel>(), c => !used.Contains(c));
                if (options.Count == 0) continue;
                bundle[j] = __0.PlayerRng.Rewards.NextItem(options)!;
                used.Add(bundle[j]);
            }
            __result[i] = bundle;
        }
    }
}
