namespace SpawnJS.BluetoothTag.Pages;

public partial class Home
{
    static readonly List<string> DemoProfile =
        ["1802 / 2A06  write without response", "180F / 2A19  read", "FFE0 / FFE1  notify"];

    readonly List<(string Time, string Text, string Kind)> entries = [];
    BluetoothTag? tag;
    bool supported, busy, connected, demo, ringing, disposed;
    string? error;
    int? battery;
    int presses;

    bool CanRing => !busy && connected && (demo || tag?.CanRing == true);
    bool CanRead => connected && (demo || tag?.CanReadBattery == true);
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
        battery = 86;
        Log("Demo started. All tag events are simulated.", "ok");
        Log("Battery: 86% · Listening for button events.");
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
            var value = demo ? 86 : await tag!.ReadBatteryAsync();
            if (!connected) return;
            battery = value;
            Log($"Battery level: {battery}% (2A19).");
        }
        catch (Exception ex) { Log($"Battery read failed: {ex.Message}", "warn"); }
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
        presses = 0;
        error = null;
    }

    public void Dispose()
    {
        disposed = true;
        Reset();
    }
}
