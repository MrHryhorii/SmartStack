// Uses same-origin Tsubaki routes so the dashboard follows the server host and port.
const BASE_URL = '/tsbk/audio';

// Fetches available voice descriptors, falling back to the base Piper voice on failure.
export async function getVoices() {
    try {
        const res = await fetch(`${BASE_URL}/voices`);
        if (!res.ok) throw new Error(`HTTP ${res.status}`);
        const data = await res.json();
        if (!Array.isArray(data?.voices) || !data.voices.every(voice =>
            typeof voice?.id === 'string' && typeof voice?.name === 'string')) {
            throw new Error('Invalid voice catalog');
        }
        return data;
    } catch (e) {
        console.error('API Error (Voices):', e);
        return { voices: [{ id: "piper_base", name: "piper_base" }] };
    }
}

// Fetches available voice effects, falling back to None on failure.
export async function getEffects() {
    try {
        const res = await fetch(`${BASE_URL}/effects`);
        if (!res.ok) throw new Error(`HTTP ${res.status}`);
        return await res.json();
    } catch (e) {
        console.error('API Error (Effects):', e);
        return { effects: ["None"] };
    }
}

// Fetches available spatial environments, falling back to None on failure.
export async function getEnvironments() {
    try {
        const res = await fetch(`${BASE_URL}/environments`);
        if (!res.ok) throw new Error(`HTTP ${res.status}`);
        return await res.json();
    } catch (e) {
        console.error('API Error (Environments):', e);
        return { environments: ["None"] };
    }
}

// Fetches supported playback profiles; missing metadata leaves their dashboard controls disabled.
export async function getEqualizers() {
    try {
        const res = await fetch(`${BASE_URL}/equalizers`);
        if (!res.ok) throw new Error(`HTTP ${res.status}`);
        const data = await res.json();
        return { equalizers: Array.isArray(data?.equalizers) ? data.equalizers : [] };
    } catch (e) {
        console.error('API Error (Equalizers):', e);
        return { equalizers: [] };
    }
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