using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.Devices.Sensors;
namespace Microsoft.Maui.Platforms.Windows.WPF.Essentials;
public sealed class WPFAppActions : IAppActions
{
    public bool IsSupported => false;
    public Task<IEnumerable<AppAction>> GetAsync() => throw new FeatureNotSupportedException();
    public Task SetAsync(IEnumerable<AppAction> actions) => throw new FeatureNotSupportedException();
    public event EventHandler<AppActionEventArgs>? AppActionActivated { add { } remove { } }
}
public sealed class WPFGeolocation : IGeolocation
{
    public bool IsListeningForeground => false;
    public bool IsEnabled => false;
    public Task<Location?> GetLastKnownLocationAsync() => throw new FeatureNotSupportedException();
    public Task<Location?> GetLocationAsync(GeolocationRequest request, CancellationToken cancelToken) => throw new FeatureNotSupportedException();
    public Task<bool> StartListeningForegroundAsync(GeolocationListeningRequest request) => throw new FeatureNotSupportedException();
    public void StopListeningForeground() { }
    public event EventHandler<GeolocationLocationChangedEventArgs>? LocationChanged { add { } remove { } }
    public event EventHandler<GeolocationListeningFailedEventArgs>? ListeningFailed { add { } remove { } }
}
public sealed class WPFBattery : Microsoft.Maui.Devices.IBattery
{
    public double ChargeLevel => 1;
    public Microsoft.Maui.Devices.BatteryState State => Microsoft.Maui.Devices.BatteryState.Unknown;
    public Microsoft.Maui.Devices.BatteryPowerSource PowerSource => Microsoft.Maui.Devices.BatteryPowerSource.Unknown;
    public Microsoft.Maui.Devices.EnergySaverStatus EnergySaverStatus => Microsoft.Maui.Devices.EnergySaverStatus.Unknown;
    public event EventHandler<Microsoft.Maui.Devices.BatteryInfoChangedEventArgs>? BatteryInfoChanged { add { } remove { } }
    public event EventHandler<Microsoft.Maui.Devices.EnergySaverStatusChangedEventArgs>? EnergySaverStatusChanged { add { } remove { } }
}
