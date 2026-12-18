# TagLink

[Open the Web Bluetooth demo](https://lostbeard.github.io/SpawnJS.BluetoothTag/) · [SpawnDev.SpawnJS](https://github.com/LostBeard/SpawnDev.SpawnJS)

A standalone .NET 10 Blazor WebAssembly example for the itek Track & Find **2TKF-12/0336** ([FCC ID 2AJ5Q-OM-073](https://fccid.io/2AJ5Q-OM-073)). The browser talks directly to the tag over Bluetooth Low Energy. All app interop is in C# through SpawnJS. No app-specific JavaScript bridge, server, account, or location permission is required.

## Try it

1. Use Chrome or Edge on a supported Bluetooth-equipped computer, or Chrome on Android. Enable Bluetooth, power on your tag, and disconnect it from other apps.
2. Click **Connect tag** and choose your own tracker. The picker can show unrelated devices because tag names and advertised services vary.
3. Try **Ring tag**, then **Stop**. Refresh the battery reading or press the physical button and watch the activity log. **GATT services** lists the characteristics the browser allowed this page to see.
4. Click **Disconnect** when done. If the tag beeps, **press its physical button once** to silence it.

No hardware? **Try demo** runs a local simulation. Ringing the simulated tag generates a sample battery notification. It does not access a Bluetooth device. Neither mode tracks location or stores a history across reloads.

### Why does the tag beep after disconnecting?

The itek 2TKF-12/0336 tested with TagLink appeared as `iTAG` and beeped when the Bluetooth connection ended, both after clicking **Disconnect** and after navigating away. **Stop** controls the ring started by **Ring tag**. Sending Stop and waiting 500 ms before disconnecting did not prevent the separate link-loss alarm.

The browser did not expose a Link Loss service (`1803`) for this tag, so TagLink has no confirmed way to disable that alarm. Other firmware versions may behave differently.

### Reading the battery

**Notifications on** means the tag accepted a subscription. The firmware decides when to send updates. You can still refresh manually on readable tags, even if notifications are unavailable. The activity log distinguishes **Battery read** from **Battery notification**.

**Raw** shows the bytes from the Battery Level characteristic in hexadecimal. For example, `0x64` is decimal 100, so the tag reports 100%. This is the tag's estimate, not a voltage measurement or independent capacity test. Unexpected values are logged with the raw data instead of being displayed as a percentage.

## Follow the interop

- [Program.cs](Program.cs) registers `AddSpawnJSRuntime` and starts the Blazor host with `SpawnJSRunAsync`.
- [BluetoothTag.cs](BluetoothTag.cs) calls `Navigator.Bluetooth.RequestDevice` from a user gesture, connects to the GATT server, and inspects characteristic properties. `JSRef.CallAsync<T[]>` provides the zero-argument discovery methods. The rest uses typed SpawnJS objects, including `DataView` for reads and `Uint8Array` for writes.
- [Home.razor.cs](Pages/Home.razor.cs) handles user actions and events. Disconnecting detaches event listeners and releases the JS object handles. Reconnecting discovers fresh characteristics.

| Feature | Service / characteristic | Operation |
| --- | --- | --- |
| Immediate Alert | `1802 / 2A06` | Write `02` (high alert) or `00` (off), using the supported write mode |
| Battery Level | `180F / 2A19` | Read and subscribe when supported; show one byte as 0–100% and raw hex |
| Button events | `FFE0 / FFE1` | Subscribe and show each notification in hex |

The tested tag exposed all three characteristics above. Ringing and battery reads were confirmed on hardware. `FFE0 / FFE1` is a [related iTAG convention](https://lev.cx/2026/08/27/reverse-engineering-tesco-bluetooth-tracker), not a standard button profile. One notification doesn't necessarily mean one physical press. Unsupported controls stay disabled. The app also requests access to `1803`, `1804`, `180A`, and `FFF0` for inspection only. It never writes to Link Loss (`1803 / 2A06`).

If your tag behaves differently, include its model, browser, OS, and the **GATT services** lines when [reporting an issue](https://github.com/LostBeard/SpawnJS.BluetoothTag/issues). Omit personal device names and identifiers.

## Run locally

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), then run `dotnet run --launch-profile http` and open [localhost:5177](http://localhost:5177/). Web Bluetooth requires a secure context: localhost works, but a plain HTTP LAN address does not.

To exercise the trimmed build against a fake `navigator.bluetooth` in Chromium:

```sh
dotnet publish -c Release
npm install --no-save --no-package-lock playwright
npx playwright install chromium
node tests/browser.cjs
```

The browser test runs the real WASM app, including SpawnJS marshalling, against a simulated peripheral. It also accepts a deployed URL (with trailing slash) as its first argument. Set `BROWSER_CHANNEL=msedge` to use an installed Edge instead of bundled Chromium.

[GitHub Actions](.github/workflows/pages.yml) publishes `main` to GitHub Pages, setting the base path from Pages configuration. For a fork, choose **GitHub Actions** as the Pages source.
