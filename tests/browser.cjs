// Exercise the published .NET code. Only the browser's Bluetooth boundary is faked.
const { chromium } = require('playwright');
const assert = require('node:assert/strict');
const path = require('node:path');
const fs = require('node:fs/promises');
const base = process.argv[2] || 'http://localhost/SpawnJS.BluetoothTag/';

function installBluetooth() {
    const uuid = id => `0000${id}-0000-1000-8000-00805f9b34fb`;
    const view = byte => new DataView(Uint8Array.of(byte).buffer);
    const button = Object.assign(new EventTarget(), {
        uuid: uuid('ffe1'), properties: { notify: true },
        async startNotifications() { this.active = true; return this; }
    });
    const alert = {
        uuid: uuid('2a06'), properties: { writeWithoutResponse: true },
        async writeValueWithoutResponse(data) {
            if (window.rejectStop && data[0] === 0) throw Error('Stop rejected');
            window.writes.push([...data]);
            window.lastWrite = performance.now();
        },
        async writeValueWithResponse(data) { window.writes.push(['ack', ...data]); }
    };
    const battery = Object.assign(new EventTarget(), {
        uuid: uuid('2a19'),
        async startNotifications() {
            if (!this.properties.notify && !this.properties.indicate) throw Error('Not supported');
            if (window.rejectBattery) throw Error('Subscription rejected');
            this.active = true;
            return this;
        },
        async readValue() {
            if (!this.properties.read) throw Error('Not readable');
            if (window.duringRead) {
                window.notifyBattery(51);
                window.duringRead = false;
            }
            this.value = view(window.level);
            this.dispatchEvent(new Event('characteristicvaluechanged'));
            return this.value;
        }
    });
    window.notifyBattery = (...bytes) => {
        if (!battery.active) throw Error('Battery not subscribed');
        battery.value = new DataView(Uint8Array.of(...bytes).buffer);
        battery.dispatchEvent(new Event('characteristicvaluechanged'));
    };
    function service(id, item) {
        return { uuid: uuid(id), async getCharacteristics() { return [item]; } };
    }
    const device = Object.assign(new EventTarget(), {
        name: 'Test Tag',
        gatt: {
            connected: false,
            async connect() { this.connected = true; return this; },
            async getPrimaryServices() {
                battery.properties = window.batteryProperties || { read: true, notify: true };
                const linkLoss = service('1803', { ...alert, async writeValueWithoutResponse() { throw Error('Wrong service'); } });
                if (window.partial) return [linkLoss, service('180f', battery)];
                alert.properties = window.ack ? { write: true } : { writeWithoutResponse: true };
                return [service('1802', alert), service('180f', battery), service('ffe0', button), linkLoss];
            },
            disconnect() {
                window.delayAfterWrite = performance.now() - window.lastWrite;
                this.connected = battery.active = false;
                device.dispatchEvent(new Event('gattserverdisconnected'));
            }
        }
    });
    window.level = 72;
    window.writes = [];
    window.drop = () => device.gatt.disconnect();
    window.press = () => {
        if (!button.active) throw Error('Not subscribed');
        button.value = view(1);
        button.dispatchEvent(new Event('characteristicvaluechanged'));
    };
    Object.defineProperty(navigator, 'bluetooth', { value: {
        async requestDevice(options) {
            if (window.cancelPicker) throw new DOMException('User cancelled the chooser.', 'NotFoundError');
            window.options = options;
            return device;
        }
    } });
}

async function test(browser) {
    const page = await browser.newPage();
    const errors = [];
    page.setDefaultTimeout(10000);
    page.on('pageerror', e => errors.push(e.message));
    page.on('console', m => { if (m.type() === 'error') errors.push(m.text()); });
    if (!process.argv[2]) {
        const root = path.resolve(__dirname, '../bin/Release/net10.0/publish/wwwroot');
        await page.route(base + '**', async route => {
            const asset = route.request().url().slice(base.length).split('?')[0];
            if (asset) return route.fulfill({ path: path.join(root, asset) });
            const html = await fs.readFile(path.join(root, 'index.html'), 'utf8');
            await route.fulfill({ contentType: 'text/html', body: html.replace('href="/"', 'href="/SpawnJS.BluetoothTag/"') });
        });
    }

    const button = name => page.getByRole('button', { name, exact: true });
    const click = name => button(name).click();
    const see = text => page.getByText(text, { exact: true }).first().waitFor();
    try {
        await page.addInitScript(() => {
            if (location.hash === '#unsupported')
                Object.defineProperty(navigator, 'bluetooth', { value: undefined });
        });
        await page.goto(base + '#unsupported');
        await page.locator('.notice').waitFor();
        assert.ok(await button('Connect tag').isDisabled());
        await page.goto('about:blank');
        await page.addInitScript(installBluetooth);
        await page.goto(base);
        await see('Disconnected');
        await click('How to connect');
        await click('Close');
        await click('Try demo');
        await see('0x56');
        await click('Simulate press');
        await see('1');
        await click('Ring tag');
        await see('85%');
        await see('0x55');
        await click('Stop');
        await click('Exit demo');
        await click('Clear log');
        await page.evaluate(() => window.cancelPicker = true);
        await click('Connect tag');
        await see('No device selected.');
        await page.evaluate(() => window.cancelPicker = false);
        await click('Connect tag');
        await see('72%');
        await see('0x48');
        await see('Notifications on');
        const notifications = page.locator('.entry').filter({ hasText: 'Battery notification:' });
        assert.equal(await notifications.count(), 0, 'Do not count a read as a notification');
        await page.evaluate(() => window.notifyBattery(100));
        await see('100%');
        await see('0x64');
        await see('Battery notification: 100% (2A19 → 0x64).');
        await page.evaluate(() => window.notifyBattery(255));
        await see('0xFF');
        await see('Battery notification: invalid level (2A19 → 0xFF).');
        assert.equal(await page.getByText('100%', { exact: true }).count(), 0);
        await page.evaluate(() => window.notifyBattery(0));
        await see('0%');
        await see('0x00');
        const options = await page.evaluate(() => window.options);
        assert.equal(options.acceptAllDevices, true);
        assert.ok(!('filters' in options));
        for (const id of ['1802', '180f', 'ffe0'])
            assert.ok(options.optionalServices.includes(`0000${id}-0000-1000-8000-00805f9b34fb`));
        await page.evaluate(() => { window.level = 54; window.press(); });
        await see('1');
        await click('Refresh battery');
        await see('54%');
        await see('0x36');
        assert.equal(await notifications.count(), 3);
        await click('Ring tag');
        await click('Stop');
        assert.deepEqual(await page.evaluate(() => window.writes), [[2], [0]]);
        await page.evaluate(() => window.rejectStop = true);
        await click('Silent disconnect');
        await see('Alert command failed.');
        await see('Connected');
        await page.evaluate(() => window.rejectStop = false);
        await click('Silent disconnect');
        await see('Silent disconnect: waiting 500 ms after Stop.');
        assert.ok(await button('Disconnect').isDisabled());
        assert.ok(await button('Ring tag').isDisabled());
        await see('Disconnected');
        assert.deepEqual(await page.evaluate(() => window.writes), [[2], [0], [0]]);
        // Allow a few milliseconds for browser clock precision.
        assert.ok(await page.evaluate(() => window.delayAfterWrite >= 490));
        await click('Connect tag');
        await see('54%');
        await page.evaluate(() => { window.drop(); window.ack = true; });
        await see('Disconnected');
        assert.equal(await page.locator('.battery-info').count(), 0);
        await click('Connect tag');
        await see('54%');
        await page.evaluate(() => window.notifyBattery(53));
        await see('53%');
        assert.equal(await notifications.count(), 4);
        await page.evaluate(() => window.duringRead = true);
        await click('Refresh battery');
        await see('Battery notification: 51% (2A19 → 0x33).');
        await see('54%');
        assert.equal(await notifications.count(), 5);
        await page.evaluate(() => window.press());
        await see('1');
        await click('Ring tag');
        await click('Disconnect');
        assert.deepEqual(await page.evaluate(() => window.writes.slice(-2)), [['ack', 2], ['ack', 0]]);
        await page.evaluate(() => { window.partial = true; window.rejectBattery = true; });
        await click('Connect tag');
        await see('54%');
        await see('Manual refresh');
        await page.evaluate(() => window.level = 45);
        await click('Refresh battery');
        await see('45%');
        await see('0x2D');
        assert.ok(await button('Ring tag').isDisabled());
        assert.equal(await button('Silent disconnect').count(), 0);
        await click('Disconnect');
        await page.evaluate(() => { window.rejectBattery = false; window.batteryProperties = { read: true }; });
        await click('Connect tag');
        await see('Manual refresh');
        await see('45%');
        await click('Disconnect');
        await page.evaluate(() => window.batteryProperties = { indicate: true });
        await click('Connect tag');
        await see('Notifications on');
        assert.ok(await button('Refresh battery').isDisabled());
        await page.evaluate(() => window.notifyBattery(100));
        await see('0x64');
        await click('Clear log');
        await see('No events yet.');
        for (const width of [320, 390, 768, 1280]) {
            await page.setViewportSize({ width, height: 800 });
            assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), `Overflow at ${width}`);
        }
        assert.deepEqual(errors, []);
        console.log(`Passed: ${base} — demo, chooser, discovery, battery notifications, raw bytes, manual fallback, alerts, events, reconnect, partial profile, layout`);
    } catch (err) {
        console.error(errors, await page.locator('body').innerText());
        throw err;
    }
}

(async () => {
    const browser = await chromium.launch({ channel: process.env.BROWSER_CHANNEL || undefined });
    try { await test(browser); }
    finally { await browser.close(); }
})();
