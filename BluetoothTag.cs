using SpawnDev.SpawnJS.JSObjects;

namespace SpawnJS.BluetoothTag;

/// <summary>Owns the SpawnJS handles for one user-selected GATT connection.</summary>
public sealed class BluetoothTag : IDisposable
{
    public const string Alert = "1802", Battery = "180f", Button = "ffe0";
    static string Uuid(string id) => $"0000{id}-0000-1000-8000-00805f9b34fb";
    static readonly string[] Services = [Alert, Battery, Button, "1803", "1804", "180a", "fff0"];

    readonly BluetoothDevice device;
    readonly BluetoothRemoteGATTServer server;
    readonly List<BluetoothRemoteGATTCharacteristic> characteristics = [];
    readonly List<Action> unsubscribe = [];
    BluetoothRemoteGATTCharacteristic? alert, battery, button;
    bool disposed, readingBattery;
    byte[]? pendingBattery;

    public string Name => device.Name ?? "Unnamed tag";
    public bool Connected => !disposed && server.Connected;
    public bool CanRing => alert != null;
    public bool CanReadBattery { get; private set; }
    public bool BatteryListening { get; private set; }
    public bool Listening { get; private set; }
    public List<string> Profile { get; } = [];
    public event Action? Disconnected;
    public event Action<byte[]>? BatteryReceived;
    public event Action<string>? ButtonReceived;
    public event Action<string>? Warning;

    public static bool Supported
    {
        get
        {
            using var navigator = new Navigator();
            using var bluetooth = navigator.Bluetooth;
            return bluetooth != null;
        }
    }

    // Call directly from a click: the browser requires transient user activation.
    public static async Task<BluetoothTag> ChooseAsync()
    {
        using var navigator = new Navigator();
        using var bluetooth = navigator.Bluetooth ?? throw new NotSupportedException("Web Bluetooth unavailable.");
        var device = await bluetooth.RequestDevice(new BluetoothDeviceOptions
        {
            // Some tags omit their services from advertisements or use a different name.
            AcceptAllDevices = true,
            OptionalServices = Services.Select(Uuid).ToArray()
        });
        if (device.GATT is { } server) return new(device, server);
        device.Dispose();
        throw new NotSupportedException("This device has no GATT server.");
    }

    BluetoothTag(BluetoothDevice device, BluetoothRemoteGATTServer server)
    {
        this.device = device;
        this.server = server;
        device.OnGATTServerDisconnected += OnDisconnect;
    }

    public async Task ConnectAsync()
    {
        using var connection = await server.Connect();
        if (disposed)
        {
            connection.Disconnect();
            return;
        }

        // The typed plural methods require a UUID. Use SpawnJS's zero-argument
        // call to enumerate just the services the browser granted this origin.
        var services = await server.JSRef!.CallAsync<BluetoothRemoteGATTService[]>("getPrimaryServices");
        try
        {
            foreach (var service in services)
            {
                if (!Connected) return;
                var id = service.UUID;
                if (!Services.Any(s => Uuid(s) == id)) continue;
                try
                {
                    var items = await service.JSRef!.CallAsync<BluetoothRemoteGATTCharacteristic[]>("getCharacteristics");
                    if (disposed)
                    {
                        foreach (var item in items) item.Dispose();
                        return;
                    }
                    characteristics.AddRange(items);
                    foreach (var item in items) Inspect(id, item);
                }
                catch (Exception ex) when (Connected)
                {
                    Warning?.Invoke($"{Short(id)}: {ex.Message}");
                }
            }
        }
        finally
        {
            foreach (var service in services) service.Dispose();
        }

        if (battery != null && Connected)
        {
            using var properties = battery.Properties;
            if (properties.Notify || properties.Indicate)
                BatteryListening = await SubscribeAsync(battery, OnBattery, "Battery");
        }
        if (button != null && Connected)
            Listening = await SubscribeAsync(button, OnButton, "Button");
    }

    async Task<bool> SubscribeAsync(BluetoothRemoteGATTCharacteristic item, Action handler, string name)
    {
        void Detach() => item.OnCharacteristicValueChanged -= handler;
        item.OnCharacteristicValueChanged += handler;
        unsubscribe.Add(Detach);
        try
        {
            await item.StartNotifications();
            return Connected;
        }
        catch (Exception ex) when (Connected)
        {
            Detach();
            unsubscribe.Remove(Detach);
            Warning?.Invoke($"{name} notifications unavailable: {ex.Message}");
            return false;
        }
    }

    static string Short(string uuid) => uuid.StartsWith("0000") && uuid.EndsWith(Uuid("0000")[8..])
        ? uuid[4..8].ToUpperInvariant() : uuid;

    void Inspect(string service, BluetoothRemoteGATTCharacteristic item)
    {
        using var p = item.Properties;
        var id = item.UUID;
        List<string> flags = [];
        if (p.Read) flags.Add("read");
        if (p.Write) flags.Add("write");
        if (p.WriteWithoutResponse) flags.Add("write without response");
        if (p.Notify) flags.Add("notify");
        if (p.Indicate) flags.Add("indicate");
        Profile.Add($"{Short(service)} / {Short(id)}  {string.Join(", ", flags)}");

        // Never write Link Loss (1803), which also has an Alert Level (2A06).
        if (service == Uuid(Alert) && id == Uuid("2a06") && (p.Write || p.WriteWithoutResponse)) alert = item;
        if (service == Uuid(Battery) && id == Uuid("2a19"))
        {
            battery = item;
            CanReadBattery = p.Read;
        }
        if (service == Uuid(Button) && id == Uuid("ffe1") && (p.Notify || p.Indicate)) button = item;
    }

    public async Task<byte[]> ReadBatteryAsync()
    {
        if (battery == null || !CanReadBattery) throw new NotSupportedException("Battery read unavailable.");
        readingBattery = true;
        try
        {
            using var data = await battery.ReadValue();
            var bytes = data.ReadBytes();
            // A successful read also fires characteristicvaluechanged just before
            // it resolves. Suppress only that echo, not other updates during I/O.
            if (pendingBattery != null && pendingBattery.SequenceEqual(bytes)) pendingBattery = null;
            return bytes;
        }
        finally
        {
            readingBattery = false;
            FlushBatteryEvent();
        }
    }

    void OnBattery()
    {
        if (disposed) return;
        FlushBatteryEvent();
        pendingBattery = battery?.ValueBytes;
        if (!readingBattery) FlushBatteryEvent();
    }

    void FlushBatteryEvent()
    {
        var bytes = pendingBattery;
        pendingBattery = null;
        if (!disposed && bytes != null) BatteryReceived?.Invoke(bytes);
    }

    public async Task SetAlertAsync(bool ring)
    {
        if (alert == null) throw new NotSupportedException("Immediate Alert unavailable.");
        using var value = new Uint8Array(new byte[] { ring ? (byte)2 : (byte)0 });
        using var properties = alert.Properties;
        if (properties.WriteWithoutResponse) await alert.WriteValueWithoutResponse(value);
        else await alert.WriteValueWithResponse(value);
    }

    void OnButton()
    {
        if (!disposed && button?.ValueBytes is { Length: > 0 } bytes)
            ButtonReceived?.Invoke(Convert.ToHexString(bytes));
    }

    void OnDisconnect()
    {
        if (!disposed) Disconnected?.Invoke();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        device.OnGATTServerDisconnected -= OnDisconnect;
        foreach (var detach in unsubscribe) detach();
        unsubscribe.Clear();
        if (server.Connected) server.Disconnect();
        foreach (var item in characteristics) item.Dispose();
        server.Dispose();
        device.Dispose();
    }
}
