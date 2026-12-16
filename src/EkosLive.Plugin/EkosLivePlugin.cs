using System.ComponentModel;
using System.ComponentModel.Composition;
using System.Runtime.CompilerServices;
using System.Windows.Controls;
using System.Windows.Input;
using EkosLive.Core;
using NINA.Equipment.Interfaces.Mediator;
using NINA.Plugin;
using NINA.Plugin.Interfaces;
using NINA.Profile.Interfaces;
using NINA.WPF.Base.Interfaces.Mediator;

namespace EkosLive.Plugin;

/// <summary>
/// The plugin. NINA reads its name, version and listing details from
/// Properties/AssemblyInfo.cs. An instance is the data context of the options
/// page in Options.xaml, where users sign in to EkosLive.
/// </summary>
[Export(typeof(IPluginManifest))]
public sealed class EkosLivePlugin : PluginBase, INotifyPropertyChanged
{
    private readonly IProfileService profileService;
    private readonly ITelescopeMediator telescope;
    private readonly ICameraMediator camera;
    private readonly IFilterWheelMediator filterWheel;
    private readonly IImagingMediator imaging;
    private readonly ILog log = new NinaLog();
    private readonly SemaphoreSlim switching = new(1, 1);
    private readonly PluginSettings settings;

    private NinaEquipment? equipment;
    private EkosLiveConnection? connection;
    private Bridge? bridge;
    private string status = "Not connected";
    private string enteredPassword = "";

    [ImportingConstructor]
    public EkosLivePlugin(IProfileService profileService, ITelescopeMediator telescope, ICameraMediator camera,
        IFilterWheelMediator filterWheel, IImagingMediator imaging)
    {
        this.profileService = profileService;
        this.telescope = telescope;
        this.camera = camera;
        this.filterWheel = filterWheel;
        this.imaging = imaging;
        settings = PluginSettings.Load();

        ConnectCommand = new DelegateCommand(parameter => _ = ConnectAsync(parameter as PasswordBox));
        DisconnectCommand = new DelegateCommand(_ => _ = DisconnectAsync());
    }

    public override async Task Initialize()
    {
        equipment ??= new NinaEquipment(profileService, telescope, camera, filterWheel, imaging, log);
        if (settings.AutoConnect && settings.HasPassword && !string.IsNullOrEmpty(settings.Username))
            await ConnectAsync(null);
    }

    public override async Task Teardown()
    {
        await DisconnectAsync();
        equipment?.Dispose();
        equipment = null;
        await base.Teardown();
    }

    // ------------------------------------------------------------------
    // The options page
    // ------------------------------------------------------------------

    public string Username
    {
        get => settings.Username;
        set
        {
            // EkosLive usernames are lowercase.
            settings.Username = (value ?? "").Trim().ToLowerInvariant();
            settings.Save();
            RaisePropertyChanged();
        }
    }

    public string Observatory
    {
        get => settings.Observatory;
        set
        {
            settings.Observatory = (value ?? "").Trim();
            settings.Save();
            RaisePropertyChanged();
        }
    }

    public string Server
    {
        get => settings.Server;
        set
        {
            settings.Server = string.IsNullOrWhiteSpace(value) ? "https://ekoslive.com" : value.Trim();
            settings.Save();
            RaisePropertyChanged();
        }
    }

    public bool AutoConnect
    {
        get => settings.AutoConnect;
        set
        {
            settings.AutoConnect = value;
            settings.Save();
            RaisePropertyChanged();
        }
    }

    public string PasswordHint => settings.HasPassword ? "Saved. Leave empty to keep it." : "";

    public string MachineId => settings.MachineId;

    public string Status
    {
        get => status;
        private set
        {
            status = value;
            RaisePropertyChanged();
        }
    }

    public bool IsConnected => connection != null;

    public ICommand ConnectCommand { get; }
    public ICommand DisconnectCommand { get; }

    // ------------------------------------------------------------------
    // Connecting
    // ------------------------------------------------------------------

    private async Task ConnectAsync(PasswordBox? passwordBox)
    {
        if (passwordBox != null)
        {
            enteredPassword = passwordBox.Password;
            passwordBox.Clear();
        }
        if (!string.IsNullOrEmpty(enteredPassword))
        {
            settings.SetPassword(enteredPassword);
            settings.Save();
            enteredPassword = "";
            RaisePropertyChanged(nameof(PasswordHint));
        }

        var password = settings.GetPassword();
        if (string.IsNullOrEmpty(settings.Username) || string.IsNullOrEmpty(password))
        {
            Status = "Enter your EkosLive username and password.";
            return;
        }

        await switching.WaitAsync();
        try
        {
            await StopLocked();
            equipment ??= new NinaEquipment(profileService, telescope, camera, filterWheel, imaging, log);
            connection = new EkosLiveConnection(new EkosLiveOptions
            {
                Server = settings.Server,
                Username = settings.Username,
                Password = password,
                MachineId = settings.MachineId,
                Observatory = settings.Observatory,
            }, log);
            connection.StatusChanged += OnStatusChanged;
            var current = connection;
            equipment.WantImages = () => current.ClientState;
            bridge = new Bridge(connection, equipment, log);
            bridge.Start();
            connection.Start();
            RaisePropertyChanged(nameof(IsConnected));
        }
        finally
        {
            switching.Release();
        }
    }

    private async Task DisconnectAsync()
    {
        await switching.WaitAsync();
        try
        {
            await StopLocked();
            Status = "Not connected";
        }
        finally
        {
            switching.Release();
        }
    }

    private async Task StopLocked()
    {
        bridge?.Dispose();
        bridge = null;
        if (connection != null)
        {
            connection.StatusChanged -= OnStatusChanged;
            await connection.DisposeAsync();
            connection = null;
        }
        if (equipment != null) equipment.WantImages = () => false;
        RaisePropertyChanged(nameof(IsConnected));
    }

    private void OnStatusChanged(LinkState state, string error)
    {
        Status = state switch
        {
            LinkState.SigningIn => "Signing in...",
            LinkState.Connected => $"Connected to EkosLive as {settings.Username}.",
            LinkState.Offline => $"Offline: {error}. Trying again.",
            LinkState.Failed => $"Sign-in failed: {error}",
            _ => "Not connected",
        };
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void RaisePropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
