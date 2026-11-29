// End-to-end checks against the running lab stack. Tokens remain in memory.
// No traces, screenshots, request bodies or credential values are recorded.
import assert from 'node:assert/strict';
import { chromium } from 'playwright';
import { execFileSync } from 'node:child_process';
import { writeFile, unlink } from 'node:fs/promises';
import { randomUUID } from 'node:crypto';

const origin = process.env.APP_ORIGIN || 'https://localhost:8443';
const issuer = origin + '/auth/realms/unbreakable';
const testStarted = new Date().toISOString();
const confidential = new Set([
    process.env.KC_TEST_ANNA_PASSWORD, process.env.KC_TEST_BRAM_PASSWORD,
    process.env.KC_TEST_CHRIS_PASSWORD, 'test_hmac_key_only_0123456789_abcdef'
].filter(Boolean));
const smokeUser = process.argv.find(argument => argument.startsWith('--smoke='))?.split('=')[1];
const browser = await chromium.launch({ args: ['--no-sandbox'] });
const contexts = [];
// Respect the proxy's existing 2 requests/sec limit, including browser redirects.
let nextRequest = 0;
async function pace() {
    const now = Date.now();
    const delay = Math.max(0, nextRequest - now);
    nextRequest = Math.max(now, nextRequest) + 1200;
    if (delay) await new Promise(resolve => setTimeout(resolve, delay));
}
async function request(context, method, ...args) {
    await pace();
    const response = await context.request[method](...args);
    // Negative checks must also respect the existing 10 errors/minute ban rule.
    if ([400, 401, 403, 404, 405, 429].includes(response.status()))
        await new Promise(resolve => setTimeout(resolve, 8500));
    return response;
}
let createdId;
let anna;
const legacyIds = [];
const check = (condition, message) => assert.ok(condition, message);
const sqlLiteral = value => "'" + value.replaceAll("'", "''") + "'";
function sql(statement) {
    return execFileSync('docker', ['compose', 'exec', '-T', 'db', 'psql', '-U', 'unbreakable',
        '-d', 'unbreakable', '-v', 'ON_ERROR_STOP=1', '-t', '-A'], { input: statement, encoding: 'utf8' }).trim();
}

async function testLegacyMigration(sender, recipient, recipientSub) {
    const suffix = randomUUID();
    const oldSender = 'legacy-anna-' + suffix;
    const oldRecipient = 'legacy-bram-' + suffix;
    const envelope = await sender.page.evaluate(async names => {
        const { encryptMessage } = await import('/js/crypto.js');
        return encryptMessage('OUD TESTBERICHT', '9998 ' + 'A'.repeat(40),
            'test_hmac_key_only_0123456789_abcdef', ...names);
    }, [oldSender, oldRecipient]);
    const result = sql(`INSERT INTO "Messages" ("Sender", "Recipient", "Subject", "Body", "SentAt")
        VALUES (${sqlLiteral(oldSender)}, ${sqlLiteral(oldRecipient)}, ${sqlLiteral(envelope.subject)},
        ${sqlLiteral(envelope.body)}, NOW()) RETURNING "Id";`);
    const legacyId = Number(result.split('\n')[0]);
    legacyIds.push(legacyId);
    const unresolvable = Number(sql(`INSERT INTO "Messages" ("Sender", "Recipient", "Subject", "Body", "SentAt")
        VALUES (${sqlLiteral(oldSender)}, ${sqlLiteral('unmapped-' + suffix)}, 'legacy', 'TEST ONLY', NOW()) RETURNING "Id";`).split('\n')[0]);
    legacyIds.push(unresolvable);
    for (const id of [legacyId, unresolvable]) {
        check((await recipient.api('/messages/' + id)).status() === 404, 'unmapped message must remain inaccessible');
        check((await sender.api('/messages/' + id, { method: 'DELETE' })).status() === 404, 'unmapped message must not be deleted');
    }
    check(!(await (await recipient.api('/messages')).json()).some(m => legacyIds.includes(m.id)), 'unmapped inbox');
    check(!(await (await recipient.api('/messages/export')).json()).some(m => legacyIds.includes(m.id ?? m.Id)), 'unmapped export');
    const path = '.local/test-legacy-map-' + suffix + '.json';
    try {
        await writeFile(path, JSON.stringify({ issuer, users: { [oldSender]: sender.claims.sub, [oldRecipient]: recipientSub } }), { mode: 0o600 });
        execFileSync('python3', ['scripts/migrate-identities.py', path], { stdio: 'pipe' });
        check((await recipient.api('/messages/' + legacyId)).status() === 404, 'dry-run must not apply mapping');
        execFileSync('python3', ['scripts/migrate-identities.py', path, '--apply'], { stdio: 'pipe' });
        execFileSync('python3', ['scripts/migrate-identities.py', path, '--apply'], { stdio: 'pipe' });
        const migrated = await (await recipient.api('/messages/' + legacyId)).json();
        check(migrated.senderSub === sender.claims.sub && migrated.recipientSub === recipientSub, 'explicit identity mapping');
        check(migrated.body === envelope.body && migrated.sender === oldSender && migrated.recipient === oldRecipient, 'migration must preserve HMAC context');
        check((await recipient.api('/messages/' + unresolvable)).status() === 404, 'partially mapped message stays inaccessible');
        const plaintext = await recipient.page.evaluate(async message => {
            const { decryptMessage } = await import('/js/crypto.js');
            return decryptMessage(message, '9998 ' + 'A'.repeat(40), 'test_hmac_key_only_0123456789_abcdef');
        }, migrated);
        check(plaintext === 'OUD TESTBERICHT', 'legacy HMAC/decryption after identity mapping');
    } finally {
        await unlink(path).catch(() => {});
    }
    console.log('PASS: explicit migration is idempotent, preserves HMAC, hides unresolved data and leaves dry-runs unchanged');
}

async function signIn(name) {
    // Only isolated test contexts accept a local development certificate.
    // curl --cacert and the API backchannel verify the actual chain separately.
    const context = await browser.newContext({ ignoreHTTPSErrors: new URL(origin).hostname === 'localhost' });
    contexts.push(context);
    await context.route('**/*', async route => { await pace(); await route.continue(); });
    const page = await context.newPage();
    page.setDefaultTimeout(90000);
    page.setDefaultNavigationTimeout(90000);
    let access, refresh, idToken;
    let loginRequest;
    let logoutRequest;
    const tokenResponses = [];
    const forbiddenUrl = [];
    const consoleTokens = [];
    page.on('request', request => {
        const url = new URL(request.url());
        if (url.searchParams.has('access_token') || url.searchParams.has('id_token') || url.searchParams.has('id_token_hint'))
            forbiddenUrl.push(url.pathname);
        if (url.pathname.endsWith('/protocol/openid-connect/auth')) loginRequest = url;
        if (url.pathname.endsWith('/protocol/openid-connect/logout')) logoutRequest = request.method();
    });
    page.on('console', message => {
        if (/eyJ[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+\./.test(message.text())) consoleTokens.push('token');
    });
    page.on('response', response => {
        if (new URL(response.url()).pathname.endsWith('/protocol/openid-connect/token') && response.ok()) {
            tokenResponses.push(response.json().then(data => {
                access = data.access_token;
                refresh = data.refresh_token;
                idToken = data.id_token;
                for (const value of [access, refresh, idToken]) if (value) confidential.add(value);
            }));
        }
    });
    await page.goto(origin + '/');
    await page.getByRole('button', { name: 'Aanmelden', exact: true }).click();
    await page.locator('#username').fill(name);
    await page.locator('#password').fill(process.env['KC_TEST_' + name.toUpperCase() + '_PASSWORD']);
    await page.locator('#kc-login').click();
    try {
        await page.waitForFunction(() => document.querySelector('#who')?.textContent.includes('Je bent'));
    } catch (error) {
        console.log('Login diagnostic:', new URL(page.url()).pathname,
            await page.locator('main, #kc-content').innerText().catch(() => 'no login/app content'));
        throw error;
    }
    await Promise.all(tokenResponses);
    check(Boolean(access && refresh && idToken), 'code exchange must return tokens');
    check(loginRequest.searchParams.get('response_type') === 'code', 'authorization code flow');
    check(loginRequest.searchParams.get('code_challenge_method') === 'S256', 'PKCE S256');
    check(loginRequest.searchParams.get('redirect_uri') === origin + '/', 'exact redirect URI');
    check(!loginRequest.searchParams.has('client_secret'), 'public client must not send a secret');
    const claims = JSON.parse(Buffer.from(access.split('.')[1], 'base64url'));
    check(claims.iss === issuer && Boolean(claims.sub), 'expected issuer and stable sub; received issuer ' + claims.iss + ', sub present: ' + Boolean(claims.sub));
    check([claims.aud].flat().includes('unbreakable-api'), 'API audience');
    const storedToken = await page.evaluate(() => [localStorage, sessionStorage].some(storage =>
        Object.values(storage).some(value => /eyJ[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+\./.test(value))));
    check(!storedToken, 'tokens must not be persisted');
    const api = async (path, options = {}) => {
        const { headers, ...rest } = options;
        return request(context, 'fetch', origin + '/api' + path, {
            ...rest, headers: { Authorization: 'Bearer ' + access, ...headers }
        });
    };
    return { context, page, claims, api, access: () => access, refresh: () => refresh,
        idToken: () => idToken, checkTransport: () => {
            check(forbiddenUrl.length === 0, 'tokens must not appear in URLs');
            check(consoleTokens.length === 0, 'tokens must not appear in console logs');
        }, logoutMethod: () => logoutRequest };
}

try {
    anna = await signIn(smokeUser || 'anna');
    console.log('PASS: browser login uses code + S256; issuer, audience, sub and in-memory tokens verified');
    if (smokeUser) {
        const me = await anna.api('/me');
        check(me.status() === 200 && (await me.json()).name === smokeUser, 'authenticated API after restart');
        check((await anna.api('/me', { headers: { Authorization: 'Bearer ' + anna.idToken() } })).status() === 401, 'ID token rejection after restart');
        await anna.page.getByRole('button', { name: 'Afmelden', exact: true }).click();
        await anna.page.getByRole('button', { name: 'Aanmelden', exact: true }).waitFor();
        anna.checkTransport();
        console.log('PASS: login, authenticated API and logout after restart for ' + smokeUser);
    } else {
    for (const path of ['/users', '/me', '/messages', '/messages/export', '/messages/1']) {
        const response = await request(anna.context, 'get', origin + '/api' + path, { headers: { 'X-User': 'anna' } });
        check(response.status() === 401, 'missing token must return 401 at ' + path);
    }
    for (const [method, path] of [['POST', '/messages'], ['DELETE', '/messages/1']]) {
        const response = await request(anna.context, 'fetch', origin + '/api' + path, { method });
        check(response.status() === 401, 'writes without token must return 401');
    }
    const invalid = await anna.api('/me', { headers: { Authorization: 'Bearer invalid.token.signature' } });
    check(invalid.status() === 401, 'forged token must return 401');
    const id = await anna.api('/me', { headers: { Authorization: 'Bearer ' + anna.idToken() } });
    check(id.status() === 401, 'ID token must return 401');
    const who = await (await anna.api('/me', { headers: { 'X-User': 'chris' } })).json();
    check(who.sub === anna.claims.sub && who.name === 'anna', 'X-User must not change identity');
    console.log('PASS: all API routes require bearer authentication; ID tokens and X-User impersonation rejected');

    const users = await (await anna.api('/users')).json();
    check(['anna', 'bram', 'chris'].every(name => users.some(user => user.name === name && user.sub)), 'three test accounts');
    const bramUser = users.find(user => user.name === 'bram');
    const encrypted = await anna.page.evaluate(async () => {
        const { encryptMessage } = await import('/js/crypto.js');
        return encryptMessage('TEST BERICHT', '9999 ' + 'A'.repeat(40), 'test_hmac_key_only_0123456789_abcdef', 'anna', 'bram');
    });
    const sent = await anna.api('/messages', {
        method: 'POST', headers: { 'X-User': 'chris' },
        data: { recipient: bramUser.sub, sender: 'chris', ...encrypted }
    });
    check(sent.status() === 201, 'authenticated send must succeed');
    const message = await sent.json();
    createdId = message.id;
    check(message.senderSub === anna.claims.sub && message.sender === 'anna', 'body sender must not change identity');
    check(message.recipientSub === bramUser.sub && message.recipient === 'bram', 'recipient uses a stable identifier');
    check(!(await (await anna.api('/messages')).json()).some(m => m.id === createdId), 'sender inbox uses recipient subject');
    const unknown = await anna.api('/messages', { method: 'POST', data: { recipient: 'bram', ...encrypted } });
    check(unknown.status() === 400, 'mutable username is not a recipient identifier');
    const keyField = await anna.api('/messages', { method: 'POST', data: { recipient: bramUser.sub, ...encrypted, key: 'never-accept-keys' } });
    check(keyField.status() === 400, 'unknown fields including message keys must be rejected');

    const bram = await signIn('bram');
    const inbox = await (await bram.api('/messages')).json();
    check(inbox.some(m => m.id === createdId), 'recipient inbox');
    check((await (await bram.api('/messages/export')).json()).some(m => (m.id ?? m.Id) === createdId), 'recipient export');
    const fetched = await (await bram.api('/messages/' + createdId)).json();
    const plaintext = await bram.page.evaluate(async message => {
        const { decryptMessage } = await import('/js/crypto.js');
        return decryptMessage(message, '9999 ' + 'A'.repeat(40), 'test_hmac_key_only_0123456789_abcdef');
    }, fetched);
    check(plaintext === 'TEST BERICHT', 'ciphertext and HMAC survive authentication changes');
    await bram.page.goto(origin + '/#/inbox');
    await bram.page.getByRole('link', { name: 'Versleuteld bericht', exact: true }).first().waitFor();
    console.log('PASS: sender spoofing ignored, stable recipient IDs, inbox/export and browser decryption verified');
    await testLegacyMigration(anna, bram, bramUser.sub);

    const refreshed = await request(anna.context, 'post', issuer + '/protocol/openid-connect/token', {
        form: { client_id: 'unbreakable-spa', grant_type: 'refresh_token', refresh_token: anna.refresh() }
    });
    check(refreshed.ok(), 'refresh grant');
    const refreshedTokens = await refreshed.json();
    check(Boolean(refreshedTokens.access_token), 'refreshed access token');
    const passwordGrant = await request(anna.context, 'post', issuer + '/protocol/openid-connect/token', {
        form: { client_id: 'unbreakable-spa', grant_type: 'password', username: 'anna', password: process.env.KC_TEST_ANNA_PASSWORD }
    });
    check(passwordGrant.status() === 400, 'direct access grants must be disabled');
    const noPkce = new URL(issuer + '/protocol/openid-connect/auth');
    Object.entries({ client_id: 'unbreakable-spa', response_type: 'code', scope: 'openid', redirect_uri: origin + '/' })
        .forEach(([key, value]) => noPkce.searchParams.set(key, value));
    const refused = await request(anna.context, 'get', noPkce.href, { maxRedirects: 0 });
    check(refused.status() === 302 && refused.headers().location?.includes('error='), 'authorization without PKCE must be refused');
    console.log('PASS: refresh works; password grant and authorization without PKCE are disabled');

    check((await anna.api('/messages/' + createdId, { method: 'DELETE' })).status() === 204, 'authenticated deletion');
    createdId = null;
    await anna.page.getByRole('button', { name: 'Afmelden', exact: true }).click();
    await anna.page.getByRole('button', { name: 'Aanmelden', exact: true }).waitFor();
    check(anna.logoutMethod() === 'POST', 'logout must use POST to keep the ID token out of URLs');
    const revoked = await request(anna.context, 'post', issuer + '/protocol/openid-connect/token', {
        form: { client_id: 'unbreakable-spa', grant_type: 'refresh_token', refresh_token: refreshedTokens.refresh_token }
    });
    check(revoked.status() === 400, 'logout must invalidate refresh session');
    await bram.page.route('**/api/users', route => route.fulfill({ status: 401, body: '{}' }));
    await bram.page.goto(origin + '/#/nieuw');
    await bram.page.getByRole('alert').filter({ hasText: 'sessie is verlopen' }).waitFor();
    await bram.page.getByRole('button', { name: 'Aanmelden', exact: true }).waitFor();
    anna.checkTransport(); bram.checkTransport();
    console.log('PASS: POST logout ends session; session-expiry UI is clear; tokens absent from URLs and logs');
    }
    const logs = execFileSync('docker', ['compose', 'logs', '--no-color', '--since', testStarted,
        'app', 'keycloak', 'bunkerweb'], { encoding: 'utf8', maxBuffer: 16 * 1024 * 1024 });
    check([...confidential].every(value => !logs.includes(value)), 'server logs must not contain test credentials, tokens or HMAC keys');
    console.log('PASS: server logs contain no test credentials, tokens or HMAC keys');
} finally {
    if (createdId && anna) await anna.api('/messages/' + createdId, { method: 'DELETE' }).catch(() => {});
    if (legacyIds.length) sql(`DELETE FROM "Messages" WHERE "Id" IN (${legacyIds.join(',')});`);
    await Promise.all(contexts.map(context => context.close()));
    await browser.close();
}
