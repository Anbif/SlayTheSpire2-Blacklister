using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Game.Lobby;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Multiplayer.Transport;
using MegaCrit.Sts2.Core.Nodes;

namespace CardBlacklist2;

public struct BlacklistMessage : INetMessage
{
    public ulong PlayerId;
    public string Cards;
    public string Seed; // leer: Auswahl im laufenden Run, sonst für den geladenen Run mit diesem Seed

    public bool ShouldBroadcast => true;
    public bool ShouldBuffer => Seed == "";
    public NetTransferMode Mode => NetTransferMode.Reliable;
    public LogLevel LogLevel => LogLevel.Debug;

    public void Serialize(PacketWriter writer)
    {
        writer.WriteULong(PlayerId);
        writer.WriteString(Cards);
        writer.WriteString(Seed);
    }

    public void Deserialize(PacketReader reader)
    {
        PlayerId = reader.ReadULong();
        Cards = reader.ReadString();
        Seed = reader.ReadString();
    }
}

// Von der ersten Sekunde der Verbindung an zuhören
[HarmonyPatch]
static class ListenPatch
{
    static IEnumerable<MethodBase> TargetMethods() => new MethodBase[]
    {
        AccessTools.Constructor(typeof(NetHostGameService), new[] { typeof(PeerVersionInfo) }),
        AccessTools.Constructor(typeof(NetClientGameService), new[] { typeof(PeerVersionInfo) })
    };
    static void Postfix(INetGameService __instance) => __instance.RegisterMessageHandler<BlacklistMessage>((m, sender) => Mod.OnMessage(__instance, m, sender));
}

// Geladener Run: vor "Bereit" gleicht jeder ab, was für diesen Run gewählt war
[HarmonyPatch(typeof(LoadRunLobby), nameof(LoadRunLobby.SetReady))]
static class LoadPatch
{
    static void Prefix(LoadRunLobby __instance, bool __0)
    {
        if (__0) Mod.ShareSaved(__instance.NetService, __instance.Run.SerializableRng.Seed ?? "");
    }
}

// Bei einem neuen Run gilt keine gemerkte Auswahl, auch wenn der Seed derselbe ist
[HarmonyPatch]
static class NewRunPatch
{
    static IEnumerable<MethodBase> TargetMethods() => new MethodBase[]
    {
        AccessTools.Method(typeof(NGame), nameof(NGame.StartNewSingleplayerRun)),
        AccessTools.Method(typeof(NGame), nameof(NGame.StartNewMultiplayerRun))
    };
    static void Prefix() => Mod.Fresh = true;
}
