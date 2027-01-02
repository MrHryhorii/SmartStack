// Uses same-origin Tsubaki routes so the dashboard follows the server host and port.
const BASE_URL = '/tsbk/audio';

// All audio catalogs return the same descriptor shape under their resource key.
async function getCatalog(key, fallback) {
    try {
        const res = await fetch(`${BASE_URL}/${key}`);
        if (!res.ok) throw new Error(`HTTP ${res.status}`);
        const data = await res.json();
        if (!Array.isArray(data?.[key]) || !data[key].every(item =>
            typeof item?.id === 'string' && typeof item?.name === 'string')) {
            throw new Error(`Invalid ${key} catalog`);
        }
        return data;
    } catch (e) {
        console.error(`API Error (${key}):`, e);
        return { [key]: fallback };
    }
}

// Fetches available voice descriptors, falling back to the base Piper voice on failure.
export function getVoices() {
    return getCatalog('voices', [{ id: 'piper_base', name: 'piper_base' }]);
}

// Fetches available voice effects, falling back to None on failure.
export function getEffects() {
    return getCatalog('effects', [{ id: 'None', name: 'None' }]);
}

// Fetches available spatial environments, falling back to None on failure.
export function getEnvironments() {
    return getCatalog('environments', [{ id: 'None', name: 'None' }]);
}

// Fetches supported playback profiles; missing metadata leaves their dashboard controls disabled.
export function getEqualizers() {
    return getCatalog('equalizers', []);
}

// Posts a speech request and returns its response, surfacing server validation errors.
export async function synthesizeSpeech(payload) {
    const res = await fetch(`${BASE_URL}/speech`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify(payload)
    });

    if (!res.ok) {
        const errorData = await res.json().catch(() => ({}));
        throw new Error(errorData.error || `HTTP Error: ${res.status}`);
    }

    return res;
}
