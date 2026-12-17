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

    public const string MountSetSlewRate = "mount_set_slew_rate";
    public const string MountGetAllSettings = "mount_get_all_settings";
    public const string MountSetAllSettings = "mount_set_all_settings";

    public const string AlignSolve = "align_solve";
    public const string AlignStop = "align_stop";
    public const string AlignSetAllSettings = "align_set_all_settings";
    public const string AlignGetAllSettings = "align_get_all_settings";
    public const string NewAlignState = "new_align_state";

    public const string FocusStart = "focus_start";
    public const string FocusStop = "focus_stop";
    public const string FocusLoop = "focus_loop";
    public const string FocusCapture = "focus_capture";
    public const string FocusReset = "focus_reset";
    public const string FocusIn = "focus_in";
    public const string FocusOut = "focus_out";
    public const string FocusSetAllSettings = "focus_set_all_settings";
    public const string FocusGetAllSettings = "focus_get_all_settings";
    public const string NewFocusState = "new_focus_state";

    public const string GuideStart = "guide_start";
    public const string GuideStop = "guide_stop";
    public const string GuideClear = "guide_clear";
    public const string GuideSetAllSettings = "guide_set_all_settings";
    public const string GuideGetAllSettings = "guide_get_all_settings";
    public const string NewGuideState = "new_guide_state";

    public const string CaptureGetSequences = "capture_get_sequences";
    public const string SchedulerStartJob = "scheduler_start_job";
    public const string NewSchedulerState = "new_scheduler_state";

    public const string OptionSet = "option_set";
    public const string OptionGet = "option_get";
    public const string InvokeMethod = "invoke_method";

    public const string ProfileStart = "profile_start";
    public const string ProfileStop = "profile_stop";
    public const string GetDevicesProperties = "get_devices_properties";

    public const string LivestackerInitialize = "livestacker_initialize";
    public const string LivestackerClose = "livestacker_close";
    public const string LivestackerStart = "livestacker_start";
    public const string LivestackerStop = "livestacker_stop";
    public const string LivestackerGetAllSettings = "livestacker_get_all_settings";
    public const string LivestackerSetAllSettings = "livestacker_set_all_settings";
    public const string NewLivestackerState = "new_livestacker_state";
    public const string FileDirectoryOperation = "file_directory_operation";
}
