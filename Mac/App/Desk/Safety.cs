namespace PaxTrack;

internal sealed partial class Desk
{
    // Cocoa.ObserveSession listens only to this login session. Never unlock a Mac or change
    // its power policy. All wake paths require a new arm.
    void SuspendRehearsal()
    {
        if(!booted||closing||shutdown||panic)return;
        if(host.Armed||mix.Playing||stageSharing||stageWindow!=null||busy||HasOverlay)
            EmergencyStop("The Mac session changed. Check your device and reset in Outputs.");
        else {selectedDevice=null;devices=null;}
    }
}
