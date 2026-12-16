namespace EkosLive.Core;

/// <summary>
/// The EkosLive message types this plugin uses. The values come from the
/// shared command list in StellarMateShared (shared/commands/index.js), which
/// KStars mirrors in kstars/ekos/ekoslive/commands.h.
/// </summary>
public static class Commands
{
    public const string GetConnection = "get_connection";
    public const string GetProfiles = "get_profiles";
    public const string GetDrivers = "get_drivers";
    public const string GetScopes = "get_scopes";
    public const string GetStates = "get_states";
    public const string GetDevices = "get_devices";
    public const string SetBlobs = "set_blobs";
    public const string SetClientState = "set_client_state";
    public const string Logout = "logout";
    public const string SessionExpired = "session_expired";

    public const string NewConnectionState = "new_connection_state";
    public const string NewMountState = "new_mount_state";
    public const string NewCaptureState = "new_capture_state";
    public const string NewNotification = "new_notification";

    public const string DeviceGet = "device_get";
    public const string DevicePropertyGet = "device_property_get";
    public const string DevicePropertySet = "device_property_set";
    public const string DevicePropertySubscribe = "device_property_subscribe";
    public const string DevicePropertyUnsubscribe = "device_property_unsubscribe";

    public const string TrainGetAll = "train_get_all";
    public const string TrainGetProfiles = "train_get_profiles";

    public const string MountGotoRaDe = "mount_goto_rade";
    public const string MountSyncRaDe = "mount_sync_rade";
    public const string MountGotoTarget = "mount_goto_target";
    public const string MountSyncTarget = "mount_sync_target";
    public const string MountPark = "mount_park";
    public const string MountUnpark = "mount_unpark";
    public const string MountAbort = "mount_abort";
    public const string MountSetTracking = "mount_set_tracking";
    public const string MountSetMotion = "mount_set_motion";

    public const string CaptureSetAllSettings = "capture_set_all_settings";
    public const string CaptureGetAllSettings = "capture_get_all_settings";
    public const string CapturePreview = "capture_preview";
    public const string CaptureLoop = "capture_loop";
    public const string CaptureStart = "capture_start";
    public const string CaptureStop = "capture_stop";
}
