using NINA.Equipment.Interfaces;
using NINA.Equipment.Interfaces.Mediator;
using NINA.Plugin.Interfaces;
using NINA.Profile.Interfaces;
using NINA.Sequencer.Interfaces.Mediator;
using NINA.WPF.Base.Interfaces;
using NINA.WPF.Base.Interfaces.Mediator;
using NINA.PlateSolving.Interfaces;

namespace EkosLive.Plugin;

/// <summary>The NINA services the plugin uses, as NINA hands them to plugins.</summary>
public sealed record NinaServices(
    IProfileService Profile,
    ITelescopeMediator Telescope,
    ICameraMediator Camera,
    IFilterWheelMediator FilterWheel,
    IFocuserMediator Focuser,
    IGuiderMediator Guider,
    IRotatorMediator Rotator,
    IDomeMediator Dome,
    IFlatDeviceMediator FlatDevice,
    IWeatherDataMediator Weather,
    ISafetyMonitorMediator SafetyMonitor,
    ISwitchMediator Switch,
    IImagingMediator Imaging,
    IImageSaveMediator ImageSave,
    ISequenceMediator Sequence,
    IPlateSolverFactory PlateSolverFactory,
    IAutoFocusVMFactory AutoFocusFactory,
    IDomeFollower DomeFollower,
    IMessageBroker MessageBroker);
