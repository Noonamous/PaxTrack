using System.Runtime;

namespace PaxTrack;

internal sealed partial class Desk
{
    // Restrict the runtime hint to continuous playback. Leave a host's explicit
    // non-interactive policy alone. No forced collections, no no-GC region,
    // no effects on other processes, services, power policy or device settings.
    bool normalLatencyWasChanged;

    void EnterPlaybackLatency()
    {
        if(normalLatencyWasChanged || GCSettings.LatencyMode!=GCLatencyMode.Interactive)return;
        try {
            GCSettings.LatencyMode=GCLatencyMode.SustainedLowLatency;
            normalLatencyWasChanged=GCSettings.LatencyMode==GCLatencyMode.SustainedLowLatency;
        }
        catch(InvalidOperationException){ /* This runtime does not permit changing modes. */ }
    }

    void LeavePlaybackLatency()
    {
        if(!normalLatencyWasChanged)return;
        try {
            if(GCSettings.LatencyMode==GCLatencyMode.SustainedLowLatency)
                GCSettings.LatencyMode=GCLatencyMode.Interactive;
        }
        catch(InvalidOperationException){ }
        finally{normalLatencyWasChanged=false;}
    }
}
