// De schermen van Unbreakable. Navigeren gebeurt met het deel na # in de URL.

import { api, currentUser } from './api.js';
import { initAuth, login, logout } from './auth.js';
import { encryptMessage, decryptMessage, isEncryptedEnvelope, parseEnvelope, rememberKey } from './crypto.js';

const app = document.getElementById('app');
let sentNotice;

function keyField() {
    return `
        <div class="form-group">
            <label for="message-key">Lijn uit het codeboek</label>
            <input id="message-key" type="password" class="form-control" autocomplete="off"
                   spellcheck="false" autocapitalize="none" required aria-describedby="key-help" />
            <small id="key-help" class="form-text text-muted">Plak een volledige lijn: het nummer en de 40 tekens.
                De sleutel blijft in deze browser. Gebruik elke lijn maar één keer.</small>
        </div>
        <div class="form-group">
            <label for="hmac-key">Gedeelde HMAC-sleutel</label>
            <input id="hmac-key" type="password" class="form-control" autocomplete="off"
                   spellcheck="false" autocapitalize="none" required minlength="32"
                   pattern="[A-Za-z0-9_]{32,}" aria-describedby="hmac-help" />
            <small id="hmac-help" class="form-text text-muted">Een aparte sleutel van minstens 32 tekens.
                Die controleert of het bericht onderweg gewijzigd is.</small>
        </div>`;
}

function escapeHtml(text) {
    return String(text)
        .replaceAll('&', '&amp;')
        .replaceAll('<', '&lt;')
        .replaceAll('>', '&gt;')
        .replaceAll('"', '&quot;')
        .replaceAll("'", '&#39;');
}

function formatDate(value) {
    return new Date(value).toLocaleString('nl-BE', {
        day: '2-digit', month: '2-digit', year: 'numeric', hour: '2-digit', minute: '2-digit'
    });
}

function showWho() {
    const user = currentUser();
    document.getElementById('who').innerHTML = user
        ? `Je bent <strong>${escapeHtml(user)}</strong> <button id="logout" class="btn btn-sm btn-outline-light">Afmelden</button>`
        : '';
    document.getElementById('logout')?.addEventListener('click', () => logout().catch(showError));
}

function showError(error) {
    app.innerHTML = `<div class="alert alert-danger" role="alert">${escapeHtml(error.message)}</div>`;
}

// ------------------------------------------------------------------ aanmelden

function renderLogin() {
    const user = currentUser();
    app.innerHTML = `
        <div class="text-center mb-5">
            <h1 class="display-4">Unbreakable AI</h1>
            <p class="lead">Berichten die niemand anders kan lezen. Dat is toch de bedoeling.</p>
        </div>
        <div class="row justify-content-center">
            <div class="col-md-5">
                ${user ? `<p>Je gebruikt Unbreakable als <strong>${escapeHtml(user)}</strong>.
                          <a href="#/inbox">Naar je inbox</a></p>
                          ` : '<p>Meld je aan om berichten te versturen en je inbox te openen.</p>'}
                ${user ? '' : '<button id="login" class="btn btn-primary">Aanmelden</button>'}
            </div>
        </div>`;

    document.getElementById('login')?.addEventListener('click', () => login().catch(showError));
}

// ------------------------------------------------------------------ inbox

async function renderInbox(params) {
    const user = currentUser();
    const q = params.get('q') || '';
    const from = params.get('from') || '';

    const sent = sentNotice;
    sentNotice = undefined;
    let all;
    try {
        all = await api.inbox();
    } catch (error) {
        if (!sent?.id || !currentUser()) throw error;
        app.innerHTML = sendConfirmation(sent) + `<div class="alert alert-danger" role="alert">${escapeHtml(error.message)}</div>`;
        return;
    }
    const senders = [...new Set(all.map(m => m.sender))].sort();
    const messages = all.filter(m => (!from || m.sender === from)
        && (!q || m.sender.toLocaleLowerCase().includes(q.toLocaleLowerCase())));

    app.innerHTML = `
        <h1>Inbox van ${escapeHtml(user)}</h1>
        ${sent?.id ? sendConfirmation(sent) : ''}
        <p>
            <a href="#/nieuw" class="btn btn-primary">Nieuw bericht</a>
            <a href="#/verwijderen" class="btn btn-outline-secondary">Verwijderen op ID</a>
            <button id="export" class="btn btn-outline-secondary">Exporteer als JSON</button>
        </p>
        <form id="filter" class="mb-3">
            <div class="form-row align-items-end">
                <div class="col-auto">
                    <label for="from">Van</label>
                    <select id="from" class="form-control">
                        <option value="">Iedereen</option>
                        ${senders.map(s => `<option value="${escapeHtml(s)}" ${s === from ? 'selected' : ''}>${escapeHtml(s)}</option>`).join('')}
                    </select>
                </div>
                <div class="col-auto">
                    <label for="q">Zoeken op afzender</label>
                    <input id="q" class="form-control" value="${escapeHtml(q)}" />
                </div>
                <div class="col-auto">
                    <button type="submit" class="btn btn-secondary">Filter</button>
                </div>
            </div>
        </form>
        <p id="searched"></p>
        <div id="list"></div>`;

    if (q) {
        document.getElementById('searched').textContent = 'Je zocht naar: ' + q;
    }

    const rows = messages.map(m => `
        <tr>
            <td>${escapeHtml(m.sender)}</td>
            <td><a href="#/bericht/${m.id}">${isEncryptedEnvelope(m) ? 'Versleuteld bericht' : escapeHtml(m.subject)}</a></td>
            <td>${formatDate(m.sentAt)}</td>
        </tr>`).join('');

    document.getElementById('list').innerHTML = messages.length
        ? `<table class="table">
               <thead><tr><th>Van</th><th>Onderwerp</th><th>Verzonden</th></tr></thead>
               <tbody>${rows}</tbody>
           </table>`
        : '<p class="text-muted">Geen berichten.</p>';

    document.getElementById('filter').addEventListener('submit', (event) => {
        event.preventDefault();
        const next = new URLSearchParams();
        const newQ = document.getElementById('q').value;
        const newFrom = document.getElementById('from').value;
        if (newQ) next.set('q', newQ);
        if (newFrom) next.set('from', newFrom);
        location.hash = '#/inbox' + (next.toString() ? '?' + next.toString() : '');
    });

    document.getElementById('export').addEventListener('click', async () => {
        try {
            const data = await api.exportJson();
            const blob = new Blob([JSON.stringify(data, null, 2)], { type: 'application/json' });
            const link = document.createElement('a');
            link.href = URL.createObjectURL(blob);
            link.download = 'inbox.json';
            link.click();
            URL.revokeObjectURL(link.href);
        } catch (error) {
            showError(error);
        }
    });
}

// ------------------------------------------------------------------ bericht lezen

async function renderMessage(id) {
    const m = await api.message(id);
    const encrypted = isEncryptedEnvelope(m);
    const envelope = parseEnvelope(m);

    app.innerHTML = `
        <h1 id="message-subject">${encrypted ? 'Versleuteld bericht' : escapeHtml(m.subject)}</h1>
        <dl class="row">
            <dt class="col-sm-2">Van</dt><dd class="col-sm-10">${escapeHtml(m.sender)}</dd>
            <dt class="col-sm-2">Aan</dt><dd class="col-sm-10">${escapeHtml(m.recipient)}</dd>
            <dt class="col-sm-2">Verzonden</dt><dd class="col-sm-10">${formatDate(m.sentAt)}</dd>
            ${envelope ? `<dt class="col-sm-2">Codeboek</dt><dd class="col-sm-10">lijn ${envelope.number}</dd>` : ''}
        </dl>
        ${encrypted ? `
            <form id="decrypt" autocomplete="off">
                ${keyField()}
                <button type="submit" class="btn btn-primary mb-3">Ontsleutelen in deze browser</button>
                <p id="decrypt-error" class="text-danger" role="alert"></p>
            </form>` : '<p class="text-warning">Oud bericht: dit werd onversleuteld opgeslagen.</p>'}
        <p id="integrity-status" class="text-success" role="status"></p>
        <div class="card mb-3"><div class="card-body message-body" id="body"></div></div>
        <p>
            <a href="#/inbox" class="btn btn-link">Terug naar je inbox</a>
        </p>`;

    document.getElementById('body').textContent = m.body;

    if (encrypted) {
        const resetPlaintext = () => {
            document.getElementById('message-subject').textContent = 'Versleuteld bericht';
            document.getElementById('body').textContent = m.body;
            document.getElementById('decrypt-error').textContent = '';
            document.getElementById('integrity-status').textContent = '';
        };
        document.getElementById('message-key').addEventListener('input', resetPlaintext);
        document.getElementById('hmac-key').addEventListener('input', resetPlaintext);
        document.getElementById('decrypt').addEventListener('submit', async (event) => {
            event.preventDefault();
            const form = event.currentTarget;
            const keyInput = document.getElementById('message-key');
            const hmacInput = document.getElementById('hmac-key');
            const errorOutput = document.getElementById('decrypt-error');
            resetPlaintext();
            const button = form.querySelector('button[type="submit"]');
            button.disabled = true;
            keyInput.disabled = true;
            hmacInput.disabled = true;
            try {
                const plaintext = await decryptMessage(m, keyInput.value, hmacInput.value);
                await rememberKey(keyInput.value);
                keyInput.value = '';
                hmacInput.value = '';
                if (!form.isConnected) return;
                document.getElementById('message-subject').textContent = 'Ontsleuteld bericht';
                document.getElementById('body').textContent = plaintext;
                document.getElementById('integrity-status').textContent = 'Integriteit gecontroleerd (HMAC-SHA-256).';
            } catch (error) {
                if (form.isConnected) errorOutput.textContent = error.message;
            } finally {
                button.disabled = false;
                keyInput.disabled = false;
                hmacInput.disabled = false;
            }
        });
    }
}

// ------------------------------------------------------------------ bericht verwijderen

function renderDelete(params) {
    app.innerHTML = `
        <h1>Verwijder een verzonden bericht</h1>
        <form id="delete-message">
            <div class="form-group">
                <label for="message-id">Bericht-ID</label>
                <input id="message-id" class="form-control" type="number" min="1" max="2147483647" step="1"
                       value="${escapeHtml(params.get('id') || '')}" required />
            </div>
            <button type="submit" class="btn btn-outline-danger">Verwijderen</button>
            <a href="#/inbox" class="btn btn-link">Naar je inbox</a>
            <p id="delete-status" role="status"></p>
        </form>`;

    const form = document.getElementById('delete-message');
    const status = document.getElementById('delete-status');
    const input = document.getElementById('message-id');
    const button = form.querySelector('button[type="submit"]');

    form.addEventListener('submit', async (event) => {
        event.preventDefault();
        if (button.disabled || !confirm(`Bericht ${input.valueAsNumber} verwijderen?`)) return;
        button.disabled = true;
        status.textContent = '';
        try {
            const result = await api.remove(input.valueAsNumber);
            status.textContent = result?.status === 'pending'
                ? 'Het bericht is afgeschermd. De verwijdering wordt verder verwerkt.'
                : 'Bericht verwijderd.';
            input.value = '';
        } catch (error) {
            status.textContent = error.status === 404
                ? 'Geen bericht gevonden dat je kunt verwijderen.'
                : error.message;
        } finally {
            button.disabled = false;
        }
    });
}

function sendConfirmation(sent) {
    return `<p role="status">
        ${sent.status === 'pending' ? 'Verzending in verwerking.' : 'Bericht verstuurd.'}
        Bericht-ID <strong>${escapeHtml(sent.id)}</strong>.
        <a href="#/verwijderen?id=${encodeURIComponent(sent.id)}">Verwijder dit bericht</a>
    </p>`;
}

// ------------------------------------------------------------------ bericht versturen

async function renderNew() {
    const users = await api.users();

    app.innerHTML = `
        <h1>Nieuw bericht</h1>
        <p class="text-muted">Van: ${escapeHtml(currentUser())}</p>
        <div class="row">
            <div class="col-md-8">
                <form id="compose" autocomplete="off">
                    <div class="form-group">
                        <label for="recipient">Aan</label>
                        <select id="recipient" class="form-control" required>
                            <option value="">Kies een ontvanger</option>
                            ${users.map(u => `<option value="${escapeHtml(u.sub)}">${escapeHtml(u.name)}</option>`).join('')}
                        </select>
                    </div>
                    <div class="form-group">
                        <label for="text">Bericht</label>
                        <textarea id="text" class="form-control" rows="2" required maxlength="40"></textarea>
                    </div>
                    ${keyField()}
                    <p id="key-length" class="text-muted" aria-live="polite"></p>
                    <p id="compose-error" class="text-danger" role="alert"></p>
                    <button type="submit" class="btn btn-primary">Versturen</button>
                    <a href="#/inbox" class="btn btn-link">Annuleren</a>
                </form>
            </div>
        </div>`;

    const form = document.getElementById('compose');
    const bodyInput = document.getElementById('text');
    const keyInput = document.getElementById('message-key');
    const hmacInput = document.getElementById('hmac-key');
    const recipientInput = document.getElementById('recipient');
    const updateLength = () => {
        document.getElementById('key-length').textContent =
            `${bodyInput.value.length} van 40 tekens. Alleen A–Z, 0–9 en spaties; kleine letters worden hoofdletters.`;
    };
    form.addEventListener('input', updateLength);
    updateLength();

    form.addEventListener('submit', async (event) => {
        event.preventDefault();
        const button = form.querySelector('button[type="submit"]');
        const errorOutput = document.getElementById('compose-error');
        if (button.disabled) return;
        button.disabled = true;
        const inputs = [bodyInput, keyInput, hmacInput, recipientInput];
        for (const input of inputs) input.disabled = true;
        errorOutput.textContent = '';
        try {
            const recipient = recipientInput.value.trim();
            const recipientUser = users.find(u => u.sub === recipient);
            if (!recipientUser) throw new Error('Kies een ontvanger uit de lijst.');
            const encrypted = await encryptMessage(bodyInput.value, keyInput.value, hmacInput.value, currentUser(), recipientUser.name);
            // Reserveer vóór de aanvraag: bij een netwerkfout kan het bericht toch aangekomen zijn.
            await rememberKey(keyInput.value, true);
            keyInput.value = '';
            hmacInput.value = '';
            if (!form.isConnected) return;
            const sent = await api.send({ recipient, ...encrypted });
            bodyInput.value = '';
            if (form.isConnected) {
                sentNotice = sent;
                location.hash = '#/inbox';
            }
        } catch (error) {
            errorOutput.textContent = error.message + ' Als een verzendpoging is gestart, gebruik dan een nieuwe sleutel.';
        } finally {
            button.disabled = false;
            if (form.isConnected) updateLength();
            for (const input of inputs) input.disabled = false;
        }
    });
}

// ------------------------------------------------------------------ over

function renderAbout() {
    app.innerHTML = `
        <h1>Over Unbreakable</h1>
        <p>Unbreakable is een berichtenapp. Je stuurt een bericht naar iemand, en enkel die persoon kan het lezen.
           Dat is tenminste het doel.</p>
        <p>Deze versie is de starter app van het vak Cyber Security Advanced aan AP Hogeschool.
           Ze werkt, maar is nog helemaal niet veilig. Doorheen het semester maken jullie ze beter.</p>
        <p>De app bestaat uit twee delen: deze single page app in je browser, en een API op de server.
           Bekijk de developer tools van je browser om te zien wat er over en weer gaat.</p>
        <p class="text-danger">Gebruik deze app enkel in je eigen labomgeving en nooit met echte gegevens.</p>`;
}

// ------------------------------------------------------------------ navigatie

async function route() {
    showWho();

    const [path, query] = (location.hash || '#/').slice(1).split('?');
    const params = new URLSearchParams(query || '');

    try {
        if (path === '/' || path === '') {
            return renderLogin();
        }
        if (path === '/over') {
            return renderAbout();
        }
        if (!currentUser()) {
            location.hash = '#/';
            return;
        }
        if (path === '/inbox') {
            return await renderInbox(params);
        }
        if (path === '/nieuw') {
            return await renderNew();
        }
        if (path === '/verwijderen') {
            return renderDelete(params);
        }
        const match = path.match(/^\/bericht\/(\d+)$/);
        if (match) {
            return await renderMessage(match[1]);
        }
        app.innerHTML = '<p>Deze pagina bestaat niet.</p>';
    } catch (error) {
        if (!currentUser()) return renderSessionExpired();
        app.innerHTML = `<div class="alert alert-danger">Er liep iets mis: ${escapeHtml(error.message)}</div>`;
    }
}

function renderSessionExpired() {
    showWho();
    renderLogin();
    app.insertAdjacentHTML('afterbegin', '<div class="alert alert-warning" role="alert">Je sessie is verlopen. Meld je opnieuw aan.</div>');
}
window.addEventListener('sessionexpired', renderSessionExpired);
try {
    await initAuth();
    window.addEventListener('hashchange', route);
    await route();
} catch (error) {
    showError(new Error('Aanmelden is tijdelijk niet beschikbaar. Probeer de pagina opnieuw te laden.'));
}
