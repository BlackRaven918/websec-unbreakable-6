// Praat met de API. Alles wat de SPA weet, komt van hier.

import { isEncrypted, MARKER } from './crypto.js';
import { accessToken, expireSession } from './auth.js';
export { currentUser } from './auth.js';

async function call(method, path, body) {
    const headers = { 'Authorization': 'Bearer ' + await accessToken() };
    const options = { method, headers, cache: 'no-store' };

    if (body !== undefined) {
        headers['Content-Type'] = 'application/json';
        options.body = JSON.stringify(body);
    }

    const response = await fetch('/api' + path, options);
    if (response.status === 401) {
        expireSession();
        throw new Error('Je sessie is verlopen of ongeldig. Meld je opnieuw aan.');
    }
    if (!response.ok) {
        const error = new Error(`${method} ${path} gaf ${response.status}`);
        error.status = response.status;
        throw error;
    }

    const type = response.headers.get('Content-Type') || '';
    if (response.status === 204) return null;
    return type.includes('application/json') ? response.json() : response.text();
}

export const api = {
    users: () => call('GET', '/users'),
    inbox: (from) => call('GET', '/messages' + (from ? '?from=' + encodeURIComponent(from) : '')),
    message: (id) => call('GET', '/messages/' + id),
    send: ({ recipient, subject, body }) => {
        if (subject !== MARKER || !isEncrypted({ subject, body })) throw new Error('Alleen mod37-berichten met HMAC kunnen worden verstuurd.');
        return call('POST', '/messages', { recipient, subject, body });
    },
    remove: (id) => call('DELETE', '/messages/' + id),
    exportJson: () => call('GET', '/messages/export'),
};
