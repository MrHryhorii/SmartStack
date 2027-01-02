import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import vm from 'node:vm';

const root = new URL('../../', import.meta.url);
const read = name => readFile(new URL(name, root), 'utf8');
const api = await import('data:text/javascript;base64,' + Buffer.from(await read('wwwroot/js/api.js')).toString('base64'));
const piper = { id: 'piper_base', name: 'piper_base' };
const clone = { id: 'clone_1', name: '<Voice & Name>' };
let checks = 0;
const check = async (name, action) => {
    await action();
    checks++;
    console.log('PASS ' + name);
};
const response = voices => ({ ok: true, json: async () => ({ voices }) });
const fetchOriginal = globalThis.fetch;
const errorOriginal = console.error;
try {
    console.error = () => {};
    for (const [label, payload, expected] of [
        ['catalog objects', [piper, clone], [piper, clone]],
        ['empty collection', [], []],
        ['old string catalog', ['piper_base'], [piper]],
        ['malformed descriptor', [{ id: 'invalid' }], [piper]]
    ]) {
        await check('API ' + label, async () => {
            globalThis.fetch = async url => {
                assert.equal(url, '/tsbk/audio/voices');
                return response(payload);
            };
            assert.deepEqual((await api.getVoices()).voices, expected);
        });
    }
    await check('API HTTP error fallback', async () => {
        globalThis.fetch = async () => ({ ok: false, status: 503 });
        assert.deepEqual((await api.getVoices()).voices, [piper]);
    });
    await check('API network error fallback', async () => {
        globalThis.fetch = async () => { throw new Error('offline'); };
        assert.deepEqual((await api.getVoices()).voices, [piper]);
    });
} finally {
    globalThis.fetch = fetchOriginal;
    console.error = errorOriginal;
}

const dashboard = await read('wwwroot/js/app.js');
const selectCode = dashboard.match(/function populateSelect\([\s\S]*?\n\}/)?.[0];
assert.ok(selectCode, 'Dashboard select function missing');
const optionList = { children: [], replaceChildren(...children) { this.children = children; } };
const select = vm.runInNewContext(selectCode + '\npopulateSelect', {
    document: {
        getElementById: () => optionList,
        createElement: () => ({})
    }
});
await check('Dashboard displays names and sends IDs', () => {
    select('voiceSelect', [clone, piper], 'piper_base');
    assert.equal(optionList.children[0].value, clone.id);
    assert.equal(optionList.children[0].textContent, clone.name);
    assert.equal(optionList.children[0].selected, false);
    assert.equal(optionList.children[1].selected, true);
});
await check('Dashboard displays effect descriptors and empty results', () => {
    select('effectSelect', [{ id: 'None', name: 'None' }, { id: 'Robot', name: 'Robot' }], 'Robot');
    assert.equal(optionList.children[1].value, 'Robot');
    assert.equal(optionList.children[1].textContent, 'Robot');
    assert.equal(optionList.children[1].selected, true);
    select('voiceSelect', []);
    assert.equal(optionList.children.length, 0);
});

const demo = await read('tsubaki-minimal-client.html');
const demoCode = demo.match(/let voiceCatalogRequest = 0;[\s\S]*?\n        \}/)?.[0];
assert.ok(demoCode, 'Demo voice discovery missing');
assert.match(demo, /id="voice"[^>]*list="voiceOptions"/);
const endpoint = { value: '' };
const voice = { value: 'manual_voice' };
const list = { children: [], replaceChildren(...children) { this.children = children; } };
const elements = { endpoint, voice, voiceOptions: list };
let fetchDemo;
const load = vm.runInNewContext(demoCode + '\nloadVoiceCatalog', {
    URL,
    document: {
        getElementById: id => elements[id],
        createElement: () => ({})
    },
    fetch: (...args) => fetchDemo(...args)
});
for (const prefix of ['v1', 'tsbk']) {
    await check('Demo ' + prefix + ' discovery and manual input', async () => {
        endpoint.value = 'http://localhost:5045/' + prefix + '/audio/speech?unused=1#hash';
        fetchDemo = async url => {
            assert.equal(url.href, 'http://localhost:5045/' + prefix + '/audio/voices');
            return response([piper, clone]);
        };
        await load();
        assert.equal(list.children.length, 2);
        assert.equal(list.children[1].value, clone.id);
        assert.equal(list.children[1].label, clone.name);
        assert.equal(voice.value, 'manual_voice');
    });
}
await check('Demo discovery unavailable leaves input usable', async () => {
    fetchDemo = async () => ({ ok: false });
    await load();
    assert.equal(list.children.length, 0);
    assert.equal(voice.value, 'manual_voice');
});
await check('Demo ignores stale responses after endpoint change', async () => {
    let release;
    fetchDemo = () => new Promise(resolve => { release = resolve; });
    const old = load();
    endpoint.value = 'http://localhost:5045/v1/audio/speech';
    fetchDemo = async () => response([piper]);
    await load();
    release(response([clone]));
    await old;
    assert.equal(list.children.length, 1);
    assert.equal(list.children[0].value, piper.id);
});
console.log(JSON.stringify({ checks, failures: 0 }));
