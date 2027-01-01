using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Random;
using MegaCrit.Sts2.Core.Runs;

namespace CardBlacklist2;

// Die Relikte, die Neow und die anderen Ahnen anbieten
static class Ancients
{
    static List<(AncientEventModel Ancient, RelicModel Relic)>? _all;

    // Steht ein Relikt bei mehreren Ahnen, zählt der erste
    static List<(AncientEventModel Ancient, RelicModel Relic)> All() => _all ??= ModelDb.AllAncients.SelectMany(a =>
    {
        try { return a.AllPossibleOptions.Select(o => o.Relic?.CanonicalInstance).OfType<RelicModel>().Select(r => (Ancient: a, Relic: r)).ToList(); }
        catch (Exception e) { GD.PrintErr($"[CardBlacklist2] {a.Id.Entry}: {e}"); return new List<(AncientEventModel Ancient, RelicModel Relic)>(); }
    }).DistinctBy(x => x.Relic.Id).ToList();

    public static IEnumerable<RelicModel> Relics() => All().Select(x => x.Relic);

    public static IEnumerable<Item> ToItems() => ModelDb.AllAncients.SelectMany(a => All().Where(x => x.Ancient == a)
        .Select(x => new Item(Kind.Ancient, Items.Key(x.Relic), x.Relic.Title.GetFormattedText(), true,
            () => x.Relic.DynamicDescription.GetFormattedText(), null, () => x.Relic.Icon, () => x.Relic.HoverTips, Heading(a)))
        .OrderBy(i => i.Title, StringComparer.CurrentCultureIgnoreCase));

    static string Heading(AncientEventModel a)
    {
        var acts = ModelDb.Acts.Where(x => x.AllAncients.Contains(a)).Select(x => x.Index).Distinct().OrderBy(i => i).Select(Events.Act);
        return string.Join(" · ", new[] { string.Join(", ", acts), a.Title.GetFormattedText() }.Where(t => t != ""));
    }

    static readonly MethodInfo Generate = AccessTools.Method(typeof(EventModel), "GenerateInitialOptions");
    static readonly MethodInfo SetRng = AccessTools.PropertySetter(typeof(EventModel), nameof(EventModel.Rng));
    static readonly MethodInfo SetState = AccessTools.Method(typeof(EventModel), "SetEventState");
    static readonly FieldInfo Offered = AccessTools.Field(typeof(AncientEventModel), "_generatedOptions");

    static bool Custom(EventOption o) => o.Relic?.Id.Entry.StartsWith("CUSTOM_RELIC") == true;

    // Lässt den Ahnen so lange neu würfeln, bis nichts Gesperrtes dabei ist. So gelten seine eigenen
    // Regeln weiter. Gibt es zu wenig Aktives, bietet er weniger an, aber nie gar nichts.
    public static bool Filter(AncientEventModel ancient, List<EventOption> options)
    {
        if (ancient.Owner is not { RunState: RunState run } player || Mod.BlockedFor(player) is not { Count: > 0 } blocked) return false;
        bool Bad(EventOption o) => o.Relic != null && blocked.Contains(Items.Key(o.Relic));
        if (!options.Any(Bad)) return false;

        var keep = options.Select((o, i) => (Option: o, Place: i)).Where(x => Custom(x.Option) && !Bad(x.Option)).ToList();
        var samples = new List<List<EventOption>>();
        List<EventOption>? result = null;
        // Eigener Zufall, damit alles andere im Run bleibt, wie es ohne Sperre wäre
        var before = ancient.Rng;
        try
        {
            SetRng.Invoke(ancient, new object[] { new Rng(run.Rng.Seed + (ulong)run.GetPlayerSlotIndex(player), "blacklist_" + ancient.Id.Entry) });
            for (var i = 0; i < 150 && result == null; i++)
            {
                var sample = ((IEnumerable<EventOption?>)Generate.Invoke(ancient, null)!).OfType<EventOption>().ToList();
                if (sample.Count > 0 && !sample.Any(Bad)) result = sample;
                samples.Add(sample);
            }
        }
        finally { SetRng.Invoke(ancient, new object[] { before }); }

        if (result == null)
        {
            // Kein Wurf ganz ohne Gesperrtes: den besten nehmen und aus den anderen auffüllen
            result = samples.OrderByDescending(s => s.Count(o => !Bad(o))).First().Where(o => !Bad(o)).ToList();
            foreach (var option in samples.SelectMany(s => s).Where(o => o.Relic != null && !Bad(o)))
                if (result.Count < options.Count && result.All(o => o.Relic?.Id != option.Relic!.Id)) result.Add(option);
        }
        foreach (var (option, place) in keep)
            if (place < result.Count) result[place] = option; else result.Add(option);
        if (result.Count == 0) return false;
        options.Clear();
        options.AddRange(result);
        return true;
    }

    // Neow bietet schon an, während die Blacklist noch gewählt wird. Danach wird das Angebot berichtigt.
    public static void Recheck()
    {
        foreach (var ancient in RunManager.Instance.EventSynchronizer?.Events.OfType<AncientEventModel>().ToList() ?? new())
            try
            {
                if (ancient.IsFinished || Offered.GetValue(ancient) is not List<EventOption> options
                    || options.Any(o => o.WasChosen) || !ancient.CurrentOptions.SequenceEqual(options)) continue;
                if (Filter(ancient, options)) SetState.Invoke(ancient, new object?[] { ancient.Description, options.ToList() });
            }
            catch (Exception e) { GD.PrintErr("[CardBlacklist2] " + e); }
    }
}

// Vor dem Card Creator, der danach eigene Relikte unter die Angebote mischt
[HarmonyPatch(typeof(AncientEventModel), "GenerateInitialOptionsWrapper")]
static class AncientPatch
{
    [HarmonyPriority(Priority.First)]
    static void Postfix(AncientEventModel __instance, IReadOnlyList<EventOption> __result)
    {
        try { if (__result is List<EventOption> options) Ancients.Filter(__instance, options); }
        catch (Exception e) { GD.PrintErr("[CardBlacklist2] " + e); }
    }
}

// Neows Knochen verteilen zufällige Neow-Relikte
[HarmonyPatch(typeof(NeowsBones), "GetValidRelics")]
static class NeowsBonesPatch
{
    static void Postfix(Player __0, ref IEnumerable<RelicModel> __result)
    {
        if (Mod.BlockedFor(__0) is not { Count: > 0 } blocked) return;
        var all = __result.ToList();
        var active = all.Where(r => !blocked.Contains(Items.Key(r))).ToList();
        __result = active.Count >= 2 ? active : all;
    }
}
