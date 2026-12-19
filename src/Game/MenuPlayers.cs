using System;
using System.Collections.Generic;
using BackstagePass.HighwayFocus.Model;
using RebirthClient.Common;
using LocalPlayer = RebirthClient.Common.Players.LocalPlayer;
using Player = RebirthClient.Common.Players.Player;
using Instrument = RebirthCommon.Info.Instrument;

namespace BackstagePass.HighwayFocus.Game;

/// <summary>The game's four player slots as seen from the menus (read only).</summary>
internal sealed class MenuPlayers
{
    public const int SlotCount = 4;

    public readonly List<SlotMapping.SlotInfo> Slots = new();
    public readonly List<string> Groups = new();
    readonly List<IntPtr> _ptrs = new();

    public static MenuPlayers Read()
    {
        var m = new MenuPlayers();
        var c = GlobalVariables.Players;
        for (int i = 0; i < SlotCount; i++)
        {
            Player p = null;
            try { p = c?.GetPlayer(i); } catch { }
            bool local = false, highway = false;
            string group = null;
            if (p != null)
            {
                try { local = p.TryCast<LocalPlayer>() != null; } catch { }
                try
                {
                    var ins = p.Profile.Instrument;
                    highway = ins != Instrument.Vocals && ins != Instrument.Harmony && ins != Instrument.Band;
                    group = LayoutApplier.GroupOf(ins);
                }
                catch { highway = true; }   // unknown instrument: assume a highway
            }
            m.Slots.Add(new SlotMapping.SlotInfo(p != null, local, highway));
            m.Groups.Add(group);
            m._ptrs.Add(p == null ? IntPtr.Zero : p.Pointer);
        }
        return m;
    }

    public int IndexOf(Player p)
    {
        if (p == null) return -1;
        return _ptrs.IndexOf(p.Pointer);
    }

    /// <summary>(local slot, instrument group) of every local highway player, in slot order.</summary>
    public IEnumerable<(int slot, string group)> LocalSlots()
    {
        for (int i = 0; i < Slots.Count; i++)
        {
            int s = SlotMapping.LocalSlotFor(i, Slots);
            if (s > 0) yield return (s, Groups[i]);
        }
    }
}
