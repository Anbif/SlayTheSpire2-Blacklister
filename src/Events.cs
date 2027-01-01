using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Events;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

namespace CardBlacklist2;

// Die Ereignisse der Fragezeichen-Felder
static class Events
{
    // Der Kriegshistoriker kommt nie zufällig, sondern nur über seine Questkarte
    public static IEnumerable<EventModel> All() => ModelDb.AllEvents.Where(e => e is not WarHistorianRepy);

    static Item ToItem(EventModel e, string section) => new(Kind.Event, Items.Key(e), e.Title.GetFormattedText(), true,
        () => Intro(e) + "\n" + Options(e), null, () => Picture(e), () => Tips(e), section);

    // Nach Akten geordnet. Was in mehreren Gebieten vorkommt, steht dort gemeinsam, was überall vorkommt, am Ende.
    public static IEnumerable<Item> ToItems() => All()
        .Select(e => (Event: e, Acts: ActsOf(e)))
        .OrderBy(x => x.Acts.Count == 0 ? int.MaxValue : x.Acts[0].Index).ThenBy(x => x.Acts.Count)
        .ThenBy(x => x.Acts.Count == 0 ? 0 : ActList.IndexOf(x.Acts[0]))
        .ThenBy(x => x.Event.Title.GetFormattedText(), StringComparer.CurrentCultureIgnoreCase)
        .Select(x => ToItem(x.Event, x.Acts.Count == 0 ? Lang.T("Alle Akte", "All acts")
            : string.Join(", ", x.Acts.Select(a => a.Index).Distinct().Select(Act)) + " · " + string.Join(" & ", x.Acts.Select(a => a.Title.GetFormattedText()))));

    public static string Act(int index) => Lang.T("Akt ", "Act ") + (index + 1);
    static List<ActModel> ActList => ModelDb.Acts.ToList();
    static List<ActModel> ActsOf(EventModel e) => ModelDb.AllSharedEvents.Contains(e) ? new() : ActList.Where(a => a.AllEvents.Contains(e)).ToList();

    static string Where(EventModel e) => ModelDb.AllSharedEvents.Contains(e)
        ? Lang.T("In allen Akten möglich", "Can appear in every act")
        : Lang.T("Nur in: ", "Only in: ") + string.Join(", ", ModelDb.Acts.Where(a => a.AllEvents.Contains(e)).Select(a => a.Title.GetFormattedText()));

    static string Intro(EventModel e)
    {
        try
        {
            var text = e.InitialDescription;
            e.DynamicVars.AddTo(text);
            return text.GetFormattedText();
        }
        catch (Exception) { return ""; } // manche Werte stehen erst im laufenden Ereignis fest
    }

    // Die Wahlmöglichkeiten der ersten Seite, eine pro Zeile
    static string Options(EventModel e)
    {
        var options = new Dictionary<string, (string Title, string Text)>();
        IEnumerable<LocString> lines;
        try { lines = e.GameInfoOptions.ToList(); }
        catch (Exception) { return ""; } // Ereignis ohne die üblichen Wahlmöglichkeiten
        foreach (var line in lines)
        {
            var key = line.LocEntryKey;
            var dot = key.LastIndexOf('.');
            var name = key[..dot];
            if (name.Contains("LOCKED")) continue;
            string text;
            try { text = line.GetFormattedText(); }
            catch (Exception) { continue; }
            var old = options.GetValueOrDefault(name, ("", ""));
            options[name] = key.EndsWith(".title") ? (text, old.Item2) : key.EndsWith(".description") ? (old.Item1, text) : old;
        }
        return string.Join("\n", options.Values.Where(o => o.Title != "" || o.Text != "")
            .Select(o => $"[gold]{o.Title}[/gold]: {o.Text}"));
    }

    static IEnumerable<IHoverTip> Tips(EventModel e)
    {
        var options = Options(e);
        return new IHoverTip[] { new HoverTip(e.Title, Where(e) + (options == "" ? "" : "\n\n" + options)) };
    }

    static Texture2D Picture(EventModel e)
    {
        var path = "res://images/events/" + e.Id.Entry.ToLowerInvariant();
        foreach (var file in new[] { path + "_phobia_mode.png", path + ".png" })
        {
            if (!ResourceLoader.Exists(file) || ResourceLoader.Load<Texture2D>(file) is not { } texture) continue;
            // Rechts ist das Bild für den Text freigehalten, das Motiv liegt links
            var size = texture.GetSize();
            return new AtlasTexture { Atlas = texture, Region = new Rect2(size * new Vector2(0.03f, 0.1f), size * new Vector2(0.63f, 0.85f)) };
        }
        return ResourceLoader.Load<Texture2D>("res://images/atlases/ui_atlas.sprites/map/icons/map_unknown.tres");
    }
}

// Reihenfolge: aktive, noch nicht gesehene Ereignisse, dann aktive erneut.
// Hat der Akt gar kein passendes aktives Ereignis, entscheidet das Spiel wie sonst.
[HarmonyPatch(typeof(RoomSet), nameof(RoomSet.EnsureNextEventIsValid))]
static class EventPatch
{
    static bool Prefix(RoomSet __instance, RunState __0)
    {
        var blocked = __0.Players.SelectMany(p => Mod.BlockedFor(p) ?? new()).ToHashSet();
        var events = __instance.events;
        if (events.Count == 0 || !events.Any(e => blocked.Contains(Items.Key(e)))) return true;

        var active = Enumerable.Range(__instance.eventsVisited, events.Count).Where(i =>
        {
            var e = events[i % events.Count];
            return !blocked.Contains(Items.Key(e)) && e.IsAllowed(__0);
        }).ToList();
        if (active.Count == 0) return true;
        var fresh = active.Where(i => !__0.VisitedEventIds.Contains(events[i % events.Count].Id)).ToList();
        __instance.eventsVisited = fresh.Count > 0 ? fresh[0] : active[0];
        return false;
    }
}
