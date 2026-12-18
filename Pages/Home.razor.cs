namespace SpawnJS.BluetoothTag.Pages;

public partial class Home
{
    static readonly List<string> DemoProfile =
        ["1802 / 2A06  write without response", "180F / 2A19  read, notify", "FFE0 / FFE1  notify"];

    readonly List<(string Time, string Text, string Kind)> entries = [];
    BluetoothTag? tag;
    bool supported, busy, connected, demo, ringing, disposed;
    string? error;
    byte? battery;
    string? rawBattery;
    int presses;

    bool CanRing => !busy && connected && (demo || tag?.CanRing == true);
    bool CanRead => connected && (demo || tag?.CanReadBattery == true);
    bool BatteryLive => demo || tag?.BatteryListening == true;
    string Status => demo ? "Demo mode" : connected ? "Connected" :
        busy ? tag == null ? "Choose a tag…" : "Connecting…" : "Disconnected";

    protected override void OnInitialized()
    {
        supported = BluetoothTag.Supported;
        Log(supported ? "Web Bluetooth is supported." : "Web Bluetooth is unavailable.", supported ? "ok" : "warn");
        Log(supported ? "Ready to connect. Select your tag to begin." : "Try demo mode without a tag.");
    }

    void Log(string text, string kind = "")
    {
        entries.Insert(0, (DateTime.Now.ToString("HH:mm:ss"), text, kind));
        if (entries.Count > 100) entries.RemoveAt(100);
    }

    void ShowHelp()
    {
        using var dialog = JS.Call<string, SpawnDev.SpawnJS.SpawnJSObjectReference>("document.getElementById", "help");
        dialog.CallVoid("showModal");
    }

    void StartDemo()
    {
        error = null;
        demo = connected = true;
        Log("Demo started. All tag events are simulated.", "ok");
        ShowBattery([86], "read");
    }

    async Task Connect()
    {
        busy = true;
        error = null;
        Log("Opening Bluetooth device chooser…");
        try
        {
            tag = await BluetoothTag.ChooseAsync();
            if (disposed) { tag.Dispose(); return; }
            tag.Disconnected += LostConnection;
            tag.ButtonReceived += ButtonEvent;
            tag.BatteryReceived += BatteryEvent;
            tag.Warning += message => Log(message, "warn");
            Log($"Connecting to {tag.Name}…");
            StateHasChanged();
            await tag.ConnectAsync();
            if (tag == null) return; // Disconnected during discovery.
            if (!tag.Connected) { LostConnection(); return; }
            connected = true;
            Log($"Connected to {tag.Name}.", "ok");
            if (!tag.CanRing) Log("No writable Immediate Alert characteristic.", "warn");
            if (tag.Listening) Log("Listening for button events on FFE1.");
            if (tag.BatteryListening) Log("Listening for battery notifications on 2A19.");
            if (CanRead) await ReadBattery();
        }
        catch (Exception ex) when (tag == null && (ex.Message.Contains("NotFoundError") ||
            ex.Message.Contains("cancel", StringComparison.OrdinalIgnoreCase)))
        {
            Log("No device selected.");
        }
        catch (Exception ex)
        {
            Reset();
            Fail("Could not connect. Check the tag and close other Bluetooth apps.", ex);
        }
        finally { busy = false; }
    }

    void Fail(string message, Exception ex)
    {
        error = message;
        Log($"{message} {ex.Message}", "warn");
    }

    async Task ReadBattery()
    {
        try
        {
            byte[] bytes = demo ? [battery ?? 86] : await tag!.ReadBatteryAsync();
            if (connected) ShowBattery(bytes, "read");
        }
        catch (Exception ex) { Log($"Battery read failed: {ex.Message}", "warn"); }
    }

    void BatteryEvent(byte[] bytes)
    {
        ShowBattery(bytes, "notification");
        StateHasChanged();
    }

    void ShowBattery(byte[] bytes, string source)
    {
        rawBattery = bytes.Length == 0 ? "empty" : $"0x{Convert.ToHexString(bytes)}";
        battery = bytes is [<= 100] ? bytes[0] : null;
        var level = battery.HasValue ? $"{battery}%" : "invalid level";
        Log($"{(demo ? "Demo: " : "")}Battery {source}: {level} (2A19 → {rawBattery}).",
            battery.HasValue ? "" : "warn");
    }

    async Task Refresh()
    {
        busy = true;
        try { await ReadBattery(); }
        finally { busy = false; }
    }

    async Task SetAlert(bool ring)
    {
        busy = true;
        error = null;
        try
        {
            if (!demo) await tag!.SetAlertAsync(ring);
            if (!connected) return;
            ringing = ring;
            Log((demo ? "Demo: " : "") + (ring ? "Ring command sent (2A06 ← 02)." : "Stop command sent (2A06 ← 00)."), "ok");
            if (demo && ring && battery is > 0) BatteryEvent([(byte)(battery.Value - 1)]);
        }
        catch (Exception ex) { Fail("Alert command failed.", ex); }
        finally { busy = false; }
    }

    void ButtonEvent(string hex)
    {
        presses++;
        Log($"Button event #{presses} (FFE1 → {hex}).", "ok");
        StateHasChanged();
    }

    async Task Disconnect()
    {
        if (ringing && !demo) await SetAlert(false);
        if (!connected) return;
        Log(demo ? "Demo ended." : "Disconnected from tag.");
        Reset();
    }

    async Task SilentDisconnect()
    {
        if (!CanRing || tag == null) return;

        // Send Immediate Alert Off even when the tag is idle. This does not
        // change the firmware's separate link-loss alarm policy.
        await SetAlert(false);
        if (!connected || error != null) return;

        busy = true;
        try
        {
            Log("Silent disconnect: waiting 500 ms after Stop.");
            StateHasChanged();
            await Task.Delay(500);
            if (connected) await Disconnect();
        }
        finally { busy = false; }
    }

    void LostConnection()
    {
        Reset();
        Log("Bluetooth connection lost. Reconnect to resume.", "warn");
        StateHasChanged();
    }

    void Reset()
    {
        tag?.Dispose();
        tag = null;
        connected = demo = ringing = false;
        battery = null;
        rawBattery = null;
        presses = 0;
        error = null;
    }

    public void Dispose()
    {
        disposed = true;
        Reset();
    }
}
