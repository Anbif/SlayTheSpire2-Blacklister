using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Unlocks;

namespace CardBlacklist2;

[ModInitializer(nameof(Init))]
public static class Mod
{
    // Spieler-ID -> gesperrte Karten, so wie der Spieler sie gewählt hat und so, wie sie im Run heißen
    static Dictionary<ulong, HashSet<string>> _chosen = new(), _lists = new();
    static string _seed = "";
    static bool _decided; // haben alle gewählt? Vorher gilt im Mehrspieler noch keine Liste
    static bool _inRoom;  // der erste Raum ist überall fertig aufgebaut
    public static bool Fresh; // neuer Run, nichts Gemerktes verwenden
    static Dictionary<ulong, HashSet<string>> _fromHost = new(), _fromOthers = new();
    static string _sharedSeed = "";

    static string StatePath => ProjectSettings.GlobalizePath("user://card_blacklist_run.json");

    public class State
    {
        public string Seed { get; set; } = "";
        public Dictionary<ulong, HashSet<string>> Lists { get; set; } = new();
        public List<State>? Older { get; set; } // frühere Runs, falls man zwischendurch etwas anderes spielt
    }

    public static SceneTree Tree => (SceneTree)Engine.GetMainLoop();

    public static void Init()
    {
        new Harmony("cardblacklist2").PatchAll(typeof(Mod).Assembly);
        Tree.ProcessFrame += () => { if (SyncRun()) Decide(); };
    }

    static bool Multi(RunState run) => run.Players.Count > 1;
    static ulong Me => RunManager.Instance.NetService.NetId;

    public static bool SyncRun()
    {
        var run = RunManager.Instance?.DebugOnlyGetState();
        if (run == null)
        {
            if (_seed != "") { _seed = ""; _run = null; Ui.Close(); }
            return false;
        }
        if (ReferenceEquals(run, _run)) return true;

        _run = run;
        _seed = run.Rng.StringSeed;
        (_chosen, _lists, _decided, _inRoom) = (new(), new(), false, false);
        var fresh = Fresh;
        Fresh = false;
        if (!fresh)
        {
            // Im Mehrspieler zählt nur, was in der Lobby abgeglichen wurde. Der Host hat das letzte Wort.
            if (!Multi(run)) _chosen = Saved(_seed);
            else if (_sharedSeed == _seed)
                foreach (var (id, list) in _fromHost.Concat(_fromOthers)) _chosen.TryAdd(id, list);
            foreach (var id in _chosen.Keys.Except(run.Players.Select(p => p.NetId)).ToList()) _chosen.Remove(id);
        }
        foreach (var (id, list) in _chosen) _lists[id] = Translate(id, list);
        if (run.Players.All(p => _lists.ContainsKey(p.NetId)))
        {
            _decided = true;
            // Gespeichert wird vor dem ersten Raum, also womöglich noch mit vollem Startdeck
            if (run.TotalFloor == 0)
                foreach (var player in run.Players) TrimStartingDeck(player.NetId);
            return true;
        }
        if (!_lists.ContainsKey(Me)) Ui.Choose(ChoosePreset);
        return true;
    }
    static RunState? _run;

    // Auswahl des lokalen Spielers: merken und an alle anderen schicken
    static void ChoosePreset(IEnumerable<string> cards)
    {
        if (!SyncRun()) return;
        var net = RunManager.Instance.NetService;
        var msg = new BlacklistMessage { PlayerId = net.NetId, Cards = string.Join(";", cards), Seed = "" };
        Apply(msg);
        if (net.Type != NetGameType.Singleplayer) net.SendMessage(msg);
    }

    public static void OnMessage(INetGameService net, BlacklistMessage msg, ulong sender)
    {
        var fromHost = net is NetClientGameService client && sender == client.HostNetId;
        if (msg.Seed == "")
        {
            if (msg.PlayerId == sender && SyncRun() && !_decided) Apply(msg);
            return;
        }
        if (msg.PlayerId != sender && !fromHost) return;
        Shared(msg.Seed);
        (fromHost ? _fromHost : _fromOthers)[msg.PlayerId] = Split(msg.Cards);
    }

    static void Shared(string seed)
    {
        if (_sharedSeed == seed) return;
        _sharedSeed = seed;
        _fromHost.Clear();
        _fromOthers.Clear();
    }

    // Der Host schickt alles, was er zu diesem Run gemerkt hat, die anderen ihre eigene Auswahl
    public static void ShareSaved(INetGameService net, string seed)
    {
        if (seed == "" || net.Type is not (NetGameType.Host or NetGameType.Client)) return;
        Shared(seed);
        foreach (var (id, list) in Saved(seed))
        {
            if (net.Type != NetGameType.Host && id != net.NetId) continue;
            (net.Type == NetGameType.Host ? _fromHost : _fromOthers)[id] = list;
            net.SendMessage(new BlacklistMessage { PlayerId = id, Cards = string.Join(";", list), Seed = seed });
        }
    }

    static HashSet<string> Split(string cards) => cards.Split(';', StringSplitOptions.RemoveEmptyEntries).ToHashSet();

    static void Apply(BlacklistMessage msg)
    {
        _chosen[msg.PlayerId] = Split(msg.Cards);
        _lists[msg.PlayerId] = Translate(msg.PlayerId, _chosen[msg.PlayerId]);
        Save();
        Decide();
    }

    // Jeder kennt die eigenen Karten unter eigenen Nummern, im Mehrspieler-Run haben sie gemeinsame (Card Creator)
    static HashSet<string> Translate(ulong player, HashSet<string> keys) =>
        CreatorKey.Value is { } translate ? keys.Select(k => translate(player, k)).ToHashSet() : keys;
    static readonly Lazy<Func<ulong, string, string>?> CreatorKey = new(() =>
        AccessTools.TypeByName("CardCreator.Session") is { } type && AccessTools.Method(type, "Translate") is { } method
            ? method.CreateDelegate<Func<ulong, string, string>>() : null);

    // Die Listen gelten ab einem Zeitpunkt, der bei allen Spielern derselbe ist: alle haben gewählt,
    // und der erste Raum steht. Sonst würfeln die Spiele mit verschiedenen Vorräten und laufen auseinander.
    static void Decide()
    {
        if (_decided || _run is not { } run) return;
        if (Multi(run))
        {
            var here = RunManager.Instance.RunLobby?.PlayerIds.ToHashSet();
            var missing = run.Players.Where(p => !_lists.ContainsKey(p.NetId) && (here == null || here.Contains(p.NetId))).ToList();
            if (_lists.ContainsKey(Me) && missing.Count > 0) Ui.Wait(missing.Count);
            if (missing.Count > 0 || !_inRoom && run.CurrentRoom is not MapRoom) return;
            foreach (var player in run.Players) _lists.TryAdd(player.NetId, new()); // wer weg ist, sperrt nichts
            Ui.StopWaiting();
        }
        else if (!_lists.ContainsKey(run.Players[0].NetId)) return;
        _decided = true;
        Ancients.Recheck(); // Neow hat ihr Angebot schon gemacht
        // Nur ganz am Anfang, nie mitten in einem laufenden Run
        if (run.TotalFloor <= 1) foreach (var player in run.Players) TrimStartingDeck(player.NetId);
    }

    public static void RoomReady()
    {
        if (!SyncRun() || _run?.CurrentRoom == null) return;
        _inRoom = true;
        Decide();
    }

    static State? Read()
    {
        try { return File.Exists(StatePath) ? JsonSerializer.Deserialize<State>(File.ReadAllText(StatePath)) : null; }
        catch (Exception e) { GD.PrintErr("[CardBlacklist2] " + e); return null; }
    }

    static IEnumerable<State> All(State? state) => state == null ? Array.Empty<State>() : new[] { state }.Concat(state.Older ?? new());

    static Dictionary<ulong, HashSet<string>> Saved(string seed) => All(Read()).FirstOrDefault(s => s.Seed == seed)?.Lists ?? new();

    static void Save()
    {
        try
        {
            var older = All(Read()).Where(s => s.Seed != _seed).Take(20).ToList();
            foreach (var state in older) state.Older = null;
            File.WriteAllText(StatePath, JsonSerializer.Serialize(new State { Seed = _seed, Lists = _chosen, Older = older }));
        }
        catch (Exception e) { GD.PrintErr("[CardBlacklist2] " + e); }
    }

    // Die Auswahl kommt erst nach dem Start des Runs, darum gesperrte Startkarten nachträglich entfernen
    static void TrimStartingDeck(ulong playerId)
    {
        var player = RunManager.Instance.DebugOnlyGetState()?.Players.FirstOrDefault(p => p.NetId == playerId);
        if (player == null || !_lists.TryGetValue(playerId, out var blocked)) return;
        foreach (var relic in player.Relics.Where(r => blocked.Contains(Items.Key(r)) && r.Id.Entry.StartsWith("CUSTOM_RELIC")).ToList())
            player.RemoveRelicInternal(relic);
        // Der Fluch aus dem Aufstieg bleibt: nur Basiskarten und eigene Karten
        var remove = player.Deck.Cards.Where(c => blocked.Contains(c.Id.Entry)
            && (c.Rarity == CardRarity.Basic || Ui.CustomPool is { } custom && c.VisualCardPool == custom)).ToList();
        // Ohne eine einzige spielbare Karte wäre der Run sinnlos, dann bleibt das Startdeck
        if (!player.Deck.Cards.Except(remove).Any(c => c.Type is not (CardType.Curse or CardType.Status))) return;
        foreach (var card in remove) card.RemoveFromState();
    }

    public static HashSet<string>? BlockedFor(Player player) =>
        SyncRun() && _decided && _lists.TryGetValue(player.NetId, out var blocked) ? blocked : null;

    // Jeder Spieler hat einen eigenen UnlockState, daran erkennen wir ihn
    public static Player? PlayerOf(UnlockState unlock) => SyncRun()
        ? RunManager.Instance.DebugOnlyGetState()!.Players.FirstOrDefault(p => ReferenceEquals(p.UnlockState, unlock))
        : null;

    public static IEnumerable<CardModel> Filter(IEnumerable<CardModel> cards, UnlockState unlock)
    {
        if (!SyncRun()) return cards;
        var players = RunManager.Instance.DebugOnlyGetState()!.Players;
        // Jeder Spieler hat einen eigenen UnlockState, daran erkennen wir ihn
        var player = players.Count == 1
            ? players[0]
            : players.FirstOrDefault(p => ReferenceEquals(p.UnlockState, unlock));
        if (player == null || !_decided || !_lists.TryGetValue(player.NetId, out var blocked)) return cards;

        // Nie so viel entfernen, dass Belohnungen oder Händler leerlaufen
        var result = cards.ToList();
        foreach (var card in result.Where(c => blocked.Contains(c.Id.Entry)).ToList())
        {
            if (card.Rarity is CardRarity.Basic or CardRarity.Ancient or CardRarity.Status) continue;
            // Zufällige Flüche zieht das Spiel nur aus CanBeGeneratedByModifiers, davon müssen genug bleiben
            var same = result.Where(c => c.Rarity == card.Rarity
                && (card.Rarity != CardRarity.Curse || c.CanBeGeneratedByModifiers)).ToList();
            if (same.Count > 5 && same.Count(c => c.Type == card.Type) > 2) result.Remove(card);
        }
        return result;
    }
}

[HarmonyPatch(typeof(CardPoolModel), nameof(CardPoolModel.GetUnlockedCards))]
static class PoolPatch
{
    static void Postfix(UnlockState __0, ref IEnumerable<CardModel> __result) =>
        __result = Mod.Filter(__result, __0);
}

// Noch vor dem ersten Raum, damit beim Laden klar ist, ob der Run schon begonnen hat
[HarmonyPatch(typeof(RunManager), nameof(RunManager.Launch))]
static class LaunchPatch
{
    static void Postfix() => Mod.SyncRun();
}

// Der Raum steht, und gleich danach beginnt das Spiel, Nachrichten der anderen zu diesem Raum zu verarbeiten
[HarmonyPatch(typeof(RunManager), "AfterMapLocationChanged")]
static class RoomPatch
{
    static void Prefix() => Mod.RoomReady();
}
