import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import vm from 'node:vm';

const root = new URL('../../', import.meta.url);
const read = path => readFile(new URL(path, root), 'utf8');
const loadModule = async path => import('data:text/javascript;base64,' + Buffer.from(await read(path)).toString('base64'));
const api = await loadModule('wwwroot/js/api.js');
const equalizer = await loadModule('wwwroot/js/equalizer.js');
let checks = 0;
const check = async (name, action) => {
    await action();
    checks++;
    console.log('PASS ' + name);
};

const none = { id: 'None', name: 'None' };
const catalogs = [
    { key: 'effects', get: api.getEffects, item: { id: 'Robot', name: 'Robot Voice' }, fallback: [none] },
    { key: 'environments', get: api.getEnvironments, item: { id: 'LivingRoom', name: 'Living Room' }, fallback: [none] },
    { key: 'equalizers', get: api.getEqualizers, item: { id: 'headphone-class-device', name: 'Headphones' }, fallback: [] }
];
const originalFetch = globalThis.fetch;
const originalError = console.error;
try {
    console.error = () => {};
    for (const { key, get, item, fallback } of catalogs) {
        for (const [name, items, expected] of [
            ['descriptors', [item], [item]],
            ['empty', [], []],
            ['legacy string array', [item.id], fallback],
            ['invalid descriptor', [{ id: item.id, name: null }], fallback]
        ]) {
            await check(key + ': ' + name, async () => {
                globalThis.fetch = async url => {
                    assert.equal(url, '/tsbk/audio/' + key);
                    return { ok: true, json: async () => ({ [key]: items }) };
                };
                assert.deepEqual((await get())[key], expected);
            });
        }
        await check(key + ': HTTP failure', async () => {
            globalThis.fetch = async () => ({ ok: false, status: 429 });
            assert.deepEqual((await get())[key], fallback);
        });
        await check(key + ': network failure', async () => {
            globalThis.fetch = async () => { throw new Error('offline'); };
            assert.deepEqual((await get())[key], fallback);
        });
    }
} finally {
    globalThis.fetch = originalFetch;
    console.error = originalError;
}

class Element {
    constructor(tag) {
        this.tag = tag;
        this.children = [];
        this.dataset = {};
        this.listeners = {};
        this.attributes = {};
    }
    remove(child) {
        const index = this.children.indexOf(child);
        if (index >= 0) this.children.splice(index, 1);
        child.parentElement = null;
    }
    append(...children) {
        for (const child of children) {
            child.parentElement?.remove(child);
            child.parentElement = this;
            this.children.push(child);
        }
    }
    prepend(child) {
        child.parentElement?.remove(child);
        child.parentElement = this;
        this.children.unshift(child);
    }
    insertBefore(child, target) {
        child.parentElement?.remove(child);
        child.parentElement = this;
        this.children.splice(this.children.indexOf(target), 0, child);
    }
    replaceChildren(...children) {
        for (const child of this.children) child.parentElement = null;
        this.children = [];
        this.append(...children);
    }
    get previousElementSibling() {
        return this.parentElement?.children[this.parentElement.children.indexOf(this) - 1];
    }
    get nextElementSibling() {
        return this.parentElement?.children[this.parentElement.children.indexOf(this) + 1];
    }
    closest(selector) {
        const match = selector === 'button[data-move]' ? this.tag === 'button' && !!this.dataset.move
            : this.className === 'equalizer-profile';
        return match ? this : this.parentElement?.closest(selector);
    }
    addEventListener(type, handler) { this.listeners[type] = handler; }
    setAttribute(key, value) { this.attributes[key] = value; }
    focus() { this.focused = true; }
    querySelectorAll(selector) {
        assert.equal(selector, 'input[type="checkbox"]:checked:not(:disabled)');
        return this.children.flatMap(row => row.children[0].children.filter(
            element => element.tag === 'input' && element.checked && !element.disabled));
    }
}

const originalDocument = globalThis.document;
globalThis.document = { createElement: tag => new Element(tag) };
try {
    const list = new Element('ul');
    const checkbox = row => row.children[0].children[0];
    const title = row => row.children[0].children[1].children[0];
    const rowFor = id => list.children.find(row => checkbox(row).value === id);
    const headphones = { id: 'headphone-class-device', name: '<Headphones & Display Name>' };
    const telephone = { id: 'telephony-class-application', name: 'Telephone Line' };
    const future = { id: 'future-device', name: 'New Device' };

    await check('Equalizer uses server labels and exact IDs, preserves disabled known rows', () => {
        assert.equal(equalizer.initEqualizerProfiles(list, [headphones, telephone, future]), 3);
        assert.equal(list.children.length, 9);
        assert.equal(title(rowFor(headphones.id)).textContent, headphones.name);
        assert.equal(checkbox(rowFor(headphones.id)).value, headphones.id);
        assert.equal(checkbox(rowFor(headphones.id)).disabled, false);
        assert.equal(title(rowFor(future.id)).textContent, future.name);
        const absent = rowFor('wearable-class-device');
        assert.equal(title(absent).textContent, 'Wearable');
        assert.equal(checkbox(absent).disabled, true);
        assert.equal(absent.children[1].children.every(button => button.disabled), true);
    });
    await check('Equalizer selection sends IDs in reordered display order', () => {
        for (const descriptor of [headphones, telephone]) checkbox(rowFor(descriptor.id)).checked = true;
        const missing = rowFor('wearable-class-device');
        checkbox(missing).checked = true;
        assert.deepEqual(equalizer.selectedEqualizers(list), [headphones.id, telephone.id]);
        const telephoneRow = rowFor(telephone.id);
        const up = telephoneRow.children[1].children[0];
        while (list.children.indexOf(telephoneRow) > list.children.indexOf(rowFor(headphones.id))) {
            list.listeners.click({ target: up, currentTarget: list });
        }
        assert.deepEqual(equalizer.selectedEqualizers(list), [telephone.id, headphones.id]);
        assert.equal(up.focused, true);
    });
    await check('Equalizer empty catalog disables all eight known controls', () => {
        assert.equal(equalizer.initEqualizerProfiles(list, []), 0);
        assert.equal(list.children.length, 8);
        assert.equal(list.children.every(row => checkbox(row).disabled), true);
        assert.deepEqual(equalizer.selectedEqualizers(list), []);
    });

    const dashboard = await read('wwwroot/js/app.js');
    const source = dashboard.match(/function populateSelect\([\s\S]*?\n\}/)?.[0];
    assert.ok(source);
    const select = new Element('select');
    const populateSelect = vm.runInNewContext(source + '\npopulateSelect', {
        document: { getElementById: () => select, createElement: tag => new Element(tag) }
    });
    for (const { key, item } of catalogs.slice(0, 2)) {
        await check('Dropdown ' + key + ' uses display text and sends ID', () => {
            populateSelect(key, [none, item], item.id);
            assert.equal(select.children[1].value, item.id);
            assert.equal(select.children[1].textContent, item.name);
            assert.equal(select.children[1].selected, true);
        });
    }
} finally {
    globalThis.document = originalDocument;
}
console.log(JSON.stringify({ checks, failures: 0 }));
