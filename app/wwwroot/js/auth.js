import Keycloak from '../lib/keycloak/keycloak.js';

let keycloak;
const redirectUri = location.origin + '/';

export function currentUser() {
    return keycloak?.authenticated
        ? keycloak.tokenParsed?.preferred_username || keycloak.subject
        : null;
}

export function expireSession() {
    keycloak?.clearToken();
    window.dispatchEvent(new Event('sessionexpired'));
}

export async function initAuth() {
    // Remove the identity chosen in earlier versions; it has no authority.
    localStorage.removeItem('unbreakable_user');
    const response = await fetch('/oidc/config', { cache: 'no-store' });
    if (!response.ok) throw new Error('Aanmeldconfiguratie niet beschikbaar.');
    const config = await response.json();
    keycloak = new Keycloak({
        url: config.issuer.slice(0, config.issuer.lastIndexOf('/realms/')),
        realm: config.issuer.slice(config.issuer.lastIndexOf('/') + 1),
        clientId: config.clientId,
    });
    keycloak.onTokenExpired = () => refresh().catch(() => {});
    keycloak.onAuthRefreshError = expireSession;
    await keycloak.init({
        onLoad: 'check-sso', flow: 'standard', pkceMethod: 'S256',
        responseMode: 'fragment', redirectUri, checkLoginIframe: false,
        enableLogging: false, logoutMethod: 'POST', scope: 'openid profile',
    });
    // Access/refresh/ID tokens stay in the adapter's memory only.
    setInterval(() => {
        if (keycloak.authenticated) refresh().catch(() => {});
    }, 30000);
}

async function refresh() {
    if (!keycloak?.authenticated) throw new Error('Meld je aan om verder te gaan.');
    try {
        await keycloak.updateToken(30);
        return keycloak.token;
    } catch {
        expireSession();
        throw new Error('Je sessie is verlopen. Meld je opnieuw aan.');
    }
}

export const accessToken = refresh;
export const login = () => keycloak.login({ redirectUri });
export const logout = () => keycloak.logout({ redirectUri, logoutMethod: 'POST' });
