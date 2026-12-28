using System;
using System.Collections.Generic;
using System.Linq;
using YolanLive.Core.Interface;
using YolanLive.Core.Models;

namespace YolanLive.WinUI.Helper;

internal enum DiscoveryOrder { Shuffle, Popular, Smaller }

// The filter applies to every new pick, including speculative picks, in a single session.
internal sealed record DiscoveryOptions(DiscoveryOrder Order = DiscoveryOrder.Shuffle, ILiveSite Platform = null)
{
    internal LiveRoomItem[] Select(IEnumerable<LiveRoomItem> rooms)
    {
        var candidates = rooms.ToArray();
        if (Order == DiscoveryOrder.Shuffle) return candidates;
        // Platforms use different popularity scales. Rank only within this platform's current batch.
        var ranked = candidates.Where(r => r.Online > 0).OrderBy(r => r.Online).ToArray();
        if (ranked.Length == 0) return ranked;
        var n = (ranked.Length + 2) / 3;
        int boundary = Order == DiscoveryOrder.Popular ? ranked[^n].Online : ranked[n-1].Online;
        return ranked.Where(r => Order == DiscoveryOrder.Popular ? r.Online >= boundary : r.Online <= boundary).ToArray();
    }
}
