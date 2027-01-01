using NotesOtuTom.Core.Plugins;
using Windows.Networking.Connectivity;

namespace NotesOtuTom.App.Services;

/// <summary>Smí teď server publikací pracovat? Podmínky zvolené v doplňku: neměřené připojení a napájení ze sítě (stolní počítač ho má vždy).</summary>
internal static class PublicationsWhen
{
    public static bool Ready(JwServer.Config c)
    {
        if (c.Charging && System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Offline) return false;
        ConnectionProfile? p = NetworkInformation.GetInternetConnectionProfile();
        return p != null && (!c.Wifi || p.GetConnectionCost().NetworkCostType == NetworkCostType.Unrestricted);
    }
}
