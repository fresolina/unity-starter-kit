// Tells whether Unity still needs the web template's touch workaround (see index.html in the starter kit's WebPage~): runs
// a web build in a headless, phone-like Chrome with the workaround blocked, and taps it.
// Usage: node check-web-touch.js <build folder>
// Exit code: 0 the error still happens, 2 it no longer does, 1 the check could not tell.
const { spawn } = require('child_process');
const fs = require('fs');
const os = require('os');
const path = require('path');

const loadSeconds = 180;
const wait = ms => new Promise(resolve => setTimeout(resolve, ms));

// Runs before the page's own scripts. A property that cannot be configured survives the workaround's delete.
const probe = `(() => {
    for (const name of ['Suspending', 'promising']) {
        if (WebAssembly[name]) Object.defineProperty(WebAssembly, name, { configurable: false, writable: false, value: WebAssembly[name] });
    }
    window.__touches = 0;
    const add = EventTarget.prototype.addEventListener;
    EventTarget.prototype.addEventListener = function (type, listener, options) {
        if (this instanceof HTMLCanvasElement && type === 'touchstart' && typeof listener === 'function') {
            const inner = listener;
            listener = function (event) { window.__touches++; return inner.call(this, event); };
        }
        return add.call(this, type, listener, options);
    };
})()`;

function findChrome() {
    const roots = [process.env.PROGRAMFILES, process.env['PROGRAMFILES(X86)'], process.env.LOCALAPPDATA].filter(Boolean);
    const candidates = [
        process.env.CHROME,
        ...roots.map(root => path.join(root, 'Google/Chrome/Application/chrome.exe')),
        ...roots.map(root => path.join(root, 'Microsoft/Edge/Application/msedge.exe')),
        '/Applications/Google Chrome.app/Contents/MacOS/Google Chrome',
        '/usr/bin/google-chrome',
        '/usr/bin/chromium',
    ];
    return candidates.find(file => file && fs.existsSync(file));
}

function serve(folder) {
    const server = spawn(process.execPath, [path.join(__dirname, 'serve-web.js'), folder, '0'], { stdio: ['ignore', 'pipe', 'inherit'] });
    return new Promise((resolve, reject) => {
        server.stdout.once('data', data => resolve({ server, url: String(data).trim().replace('localhost', '127.0.0.1') + '/' }));
        server.once('exit', code => reject(new Error(`the web server stopped with code ${code}`)));
    });
}

async function connect(profile) {
    // Chrome writes the port it picked into its profile.
    const portFile = path.join(profile, 'DevToolsActivePort');
    for (let i = 0; i < 100; i++) {
        await wait(200);
        try {
            const port = fs.readFileSync(portFile, 'utf8').split('\n')[0];
            const page = (await (await fetch(`http://127.0.0.1:${port}/json`)).json()).find(target => target.type === 'page');
            if (page) return new WebSocket(page.webSocketDebuggerUrl);
        } catch {}
    }
    throw new Error('Chrome did not open a debugging port');
}

async function check(url, profile, started) {
    const socket = await connect(profile);
    await new Promise((resolve, reject) => { socket.onopen = resolve; socket.onerror = reject; });
    let id = 0;
    let failed = false;
    const pending = new Map();
    const send = (method, params) => new Promise(resolve => {
        pending.set(++id, resolve);
        socket.send(JSON.stringify({ id, method, params }));
    });
    socket.onmessage = event => {
        const message = JSON.parse(event.data);
        const details = message.params?.exceptionDetails;
        if (details && /SuspendError/.test(details.exception?.description || details.text)) failed = true;
        if (message.method === 'Page.javascriptDialogOpening') {
            if (/SuspendError/.test(message.params.message)) failed = true;
            send('Page.handleJavaScriptDialog', { accept: true });
        }
        pending.get(message.id)?.(message);
        pending.delete(message.id);
    };
    const evaluate = async expression => (await send('Runtime.evaluate', { expression, returnByValue: true })).result?.result?.value;

    await send('Runtime.enable');
    await send('Page.enable');
    await send('Emulation.setDeviceMetricsOverride', { width: 800, height: 360, deviceScaleFactor: 1, mobile: true });
    await send('Emulation.setTouchEmulationEnabled', { enabled: true, maxTouchPoints: 5 });
    await send('Emulation.setUserAgentOverride', {
        userAgent: 'Mozilla/5.0 (Linux; Android 14; Pixel 8) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0 Mobile Safari/537.36',
    });
    await send('Page.addScriptToEvaluateOnNewDocument', { source: probe });
    await send('Page.navigate', { url });

    // The template hides the loading screen when the player is up.
    let loaded = false;
    while (!loaded && !failed && Date.now() - started < loadSeconds * 1000) {
        await wait(1000);
        loaded = await evaluate(`document.querySelector('#unity-loading-container')?.style.display === 'none'`);
    }
    if (loaded) await wait(5000);
    for (let i = 0; i < 5 && loaded && !failed; i++) {
        await send('Input.dispatchTouchEvent', { type: 'touchStart', touchPoints: [{ x: 500, y: 120, id: 1 }] });
        await wait(150);
        await send('Input.dispatchTouchEvent', { type: 'touchEnd', touchPoints: [] });
        await wait(2000);
    }
    const touches = await evaluate('window.__touches');
    const jspi = await evaluate(`typeof WebAssembly.Suspending === 'function'`);
    socket.close();

    if (failed) return [0, 'Unity still raises SuspendError on touch, so the workaround stays.'];
    if (!loaded) return [1, `the player did not start within ${loadSeconds} s (does this Chrome have WebGPU?).`];
    if (!jspi) return [1, 'this browser has no JSPI, so the error cannot happen in it.'];
    if (!touches) return [1, 'the taps did not reach the player.'];
    return [2, `${touches} taps reached the player and none raised SuspendError.`];
}

(async () => {
    const folder = process.argv[2];
    if (!folder || !fs.existsSync(path.join(folder, 'index.html'))) throw new Error('give the folder of a web build');
    const executable = findChrome();
    if (!executable) throw new Error('found no Chrome or Edge; set CHROME to the browser to use');

    const { server, url } = await serve(folder);
    const profile = fs.mkdtempSync(path.join(os.tmpdir(), 'check-web-touch-'));
    const flags = ['--headless=new', '--remote-debugging-port=0', `--user-data-dir=${profile}`, '--no-first-run', '--enable-unsafe-webgpu', '--enable-gpu'];
    if (process.platform === 'win32') flags.push('--use-angle=d3d11');
    const chrome = spawn(executable, [...flags, 'about:blank'], { stdio: 'ignore' });
    const closed = new Promise(resolve => chrome.once('exit', resolve));
    try {
        const [code, message] = await check(url, profile, Date.now());
        console.log(`Touch check: ${message}`);
        process.exitCode = code;
    } finally {
        server.kill();
        chrome.kill();
        await closed;
        try {
            fs.rmSync(profile, { recursive: true, force: true, maxRetries: 10, retryDelay: 300 });
        } catch {
            // Chrome's helper processes can hold files a moment longer; the system's temp cleanup takes them.
        }
    }
})().catch(error => {
    console.log(`Touch check: ${error.message}`);
    process.exitCode = 1;
});
