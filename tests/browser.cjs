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
        async writeValueWithoutResponse(data) { window.writes.push([...data]); },
        async writeValueWithResponse(data) { window.writes.push(['ack', ...data]); }
    };
    const battery = {
        uuid: uuid('2a19'), properties: { read: true },
        async readValue() { return view(window.level); }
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
                const linkLoss = service('1803', { ...alert, async writeValueWithoutResponse() { throw Error('Wrong service'); } });
                if (window.partial) return [linkLoss, service('180f', battery)];
                alert.properties = window.ack ? { write: true } : { writeWithoutResponse: true };
                return [service('1802', alert), service('180f', battery), service('ffe0', button), linkLoss];
            },
            disconnect() { this.connected = false; device.dispatchEvent(new Event('gattserverdisconnected')); }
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
        await click('Simulate press');
        await see('1');
        await click('Ring tag');
        await click('Stop');
        await click('Exit demo');
        await page.evaluate(() => window.cancelPicker = true);
        await click('Connect tag');
        await see('No device selected.');
        await page.evaluate(() => window.cancelPicker = false);
        await click('Connect tag');
        await see('72%');
        const options = await page.evaluate(() => window.options);
        assert.equal(options.acceptAllDevices, true);
        assert.ok(!('filters' in options));
        for (const id of ['1802', '180f', 'ffe0'])
            assert.ok(options.optionalServices.includes(`0000${id}-0000-1000-8000-00805f9b34fb`));
        await page.evaluate(() => { window.level = 54; window.press(); });
        await see('1');
        await click('Refresh battery');
        await see('54%');
        await click('Ring tag');
        await click('Stop');
        assert.deepEqual(await page.evaluate(() => window.writes), [[2], [0]]);
        await page.evaluate(() => { window.drop(); window.ack = true; });
        await see('Disconnected');
        await click('Connect tag');
        await see('54%');
        await page.evaluate(() => window.press());
        await see('1');
        await click('Ring tag');
        await click('Disconnect');
        assert.deepEqual(await page.evaluate(() => window.writes.slice(-2)), [['ack', 2], ['ack', 0]]);
        await page.evaluate(() => window.partial = true);
        await click('Connect tag');
        await see('54%');
        assert.ok(await button('Ring tag').isDisabled());
        await click('Disconnect');
        await click('Clear log');
        await see('No events yet.');
        for (const width of [320, 390, 768, 1280]) {
            await page.setViewportSize({ width, height: 800 });
            assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), `Overflow at ${width}`);
        }
        assert.deepEqual(errors, []);
        console.log(`Passed: ${base} — demo, chooser, discovery, battery, alerts, events, reconnect, partial profile, layout`);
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
