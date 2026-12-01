# Unbreakable

Starter app voor het vak Cyber Security Advanced aan AP Hogeschool.

Unbreakable is een kleine berichtenapp met een vanilla JavaScript SPA, een .NET 10 API en PostgreSQL. Aanmelden gebeurt via Keycloak. OpenFGA beslist wie een bericht mag lezen of verwijderen. Berichten worden in de browser versleuteld en op integriteit gecontroleerd.

> **Let op:** deze app bevat bewust zwakke plekken. Gebruik ze enkel in je eigen labomgeving en nooit met echte gegevens.

## Starten

Benodigd: Docker met Compose **2.24.4+** (voor `!override`), Python 3 voor migratie,
en OpenSSL voor lokale HTTPS. Gebruik bij een bestaande installatie de bestaande
`.env`, databasewachtwoorden en volumes. Voeg de nieuwe variabelen uit `.env.example`
toe; overschrijf je huidige instellingen niet. Een wijziging van een PostgreSQL-
of bootstrapwachtwoord in `.env` verandert een bestaand account niet.

Voor lokaal gebruik, met vrije poort 8443:

```dotenv
APP_DOMAIN=localhost
APP_ORIGIN=https://localhost:8443
APP_HTTPS_PORT=8443
COMPOSE_FILE=docker-compose.yml:docker-compose.local.yml
```

Vul de wachtwoorden uit `.env.example` in, inclusief `FGA_DB_PASSWORD`
en drie verschillende `KC_TEST_*_PASSWORD`-waarden. Bewaar `.env` en alle `.local/`-bestanden buiten Git.
De lokale override publiceert alleen HTTPS op `127.0.0.1:8443` voor de app; de
beheerpoorten 7000 en 7080 blijven eveneens beperkt tot localhost. Controleer
vooraf vrije poorten met `ss -lnt`; kies zo nodig een andere `APP_HTTPS_PORT`
en werk **ook** `APP_ORIGIN` bij.

```bash
scripts/local-tls.sh
docker compose config --quiet
docker compose up -d --build --wait --wait-timeout 300 app keycloak bunkerweb bw-scheduler bw-ui
docker compose run --rm keycloak-init
```

Compose start de OpenFGA-database, voert de databasemigratie uit en initialiseert
de store en het model voordat de API start. Bij het omzetten van een bestaande
installatie kun je eerst de oude API stoppen met `docker compose stop app` en de
bestaande database back-uppen met de opdracht onder de migratie-instructies.
De bijgewerkte API synchroniseert eerder gemapte berichten zodra zij start.

Vertrouw `.local/tls/ca.crt` als lokale CA in de browser voordat je
**https://localhost:8443/** opent. Alleen deze publieke CA-certificaatfile wordt
in de API gemount; de API blijft de volledige TLS-keten en hostnaam controleren.
De private CA-sleutel blijft lokaal. `local-tls.sh` hergebruikt bestaande bestanden.
Het certificaat voor localhost is één jaar geldig; vernieuwing moet bewust met
behoud van de CA gebeuren. Gebruik deze lokale CA uitsluitend voor dit lab.

Voor een publiek domein: gebruik `docker-compose.yml` zonder de lokale override,
stel `APP_DOMAIN`, `APP_ORIGIN=https://jouw-domein`, `APP_HTTPS_PORT=443` en `LE_EMAIL`
in. BunkerWeb gebruikt dan de bestaande Let's Encrypt-configuratie op poort 80/443.
DNS moet naar deze machine wijzen. Dezelfde initialisatie- en startopdrachten gelden,
behalve `local-tls.sh`. De lokale build gebruikt host networking vanwege de DNS-
beperking van de ontwikkelmachine, met `/etc/resolv.conf` tijdelijk als BuildKit-
resolverconfiguratie; publieke builds gebruiken het standaardnetwerk.

```bash
curl --fail --cacert .local/tls/ca.crt https://localhost:8443/health
# Publiek certificaat: laat --cacert weg.
docker compose ps --all
```

Stop met `docker compose down` en gebruik voor een volledige herstart opnieuw
de startopdrachten hierboven. Gebruik geen `down -v` zodat de volumes voor de
berichten, Keycloak, OpenFGA en BunkerWeb behouden blijven. De initializers
hergebruiken bestaande gebruikers-ID’s, store-ID en model-ID.

## BunkerWeb-beheerinterface

De beheerinterface gebruikt `bunkerity/bunkerweb-ui:1.6.16`, dezelfde versie als
de proxy en scheduler. De configuratie volgt de
[officiële instructies voor versie 1.6.16](https://github.com/bunkerity/bunkerweb/blob/v1.6.16/docs/web-ui.md).

Neem bij een nieuwe installatie `.env.example` over naar `.env`. Behoud bij een
bestaande installatie de huidige `APP_DOMAIN` en `LE_EMAIL` en voeg alleen
`BW_ADMIN_USERNAME` en `BW_ADMIN_PASSWORD` toe. Kies een uniek wachtwoord van
8–72 tekens met hoofdletter, kleine letter, cijfer en speciaal teken. Bewaar
`.env` buiten Git. Het wachtwoord in `.env.example` is alleen een placeholder.

```bash
docker compose config --quiet
docker compose up -d bw-ui
docker compose ps bw-scheduler bw-ui
curl --fail http://localhost:7000/healthcheck
```

Open **http://localhost:7000** en meld aan met `BW_ADMIN_USERNAME` en
`BW_ADMIN_PASSWORD` uit `.env`. De poort is alleen op `127.0.0.1` beschikbaar.
Als Docker op een andere machine draait, maak dan vanaf je eigen computer
een tunnel met `ssh -N -L 7000:127.0.0.1:7000 gebruiker@server` en open dezelfde
localhost-URL.

De UI start nadat de scheduler gezond is. Beide gebruiken dezelfde bestaande
SQLite-database in `bw-storage`: de scheduler via
`/var/lib/bunkerweb/db.sqlite3`, de UI via `/scheduler-data/lib/db.sqlite3`.
De UI bewaart eigen sessie- en 2FA-geheimen in `bw-ui-data`. Beide volumes blijven
bij een herstart behouden. Gebruik `docker compose restart bw-scheduler bw-ui`
voor een herstart en verwijder de volumes niet met `down -v`.

De proxy-, domein- en HTTPS-instellingen blijven door Compose beheerd. Om zulke
instellingen blijvend te wijzigen, pas je de scheduleromgeving in
`docker-compose.yml` aan en voer je `docker compose up -d bw-scheduler bw-ui`
uit. Bij problemen tonen `docker compose logs --tail=100 bw-scheduler bw-ui`
de opstartstatus. De GUI heeft geen Docker-socket en deelt geen netwerk met de
applicatiedatabase. Centrale verzameling van proxylogbestanden is niet ingesteld.

## Keycloak-configuratie

| Instelling | Waarde |
|---|---|
| Server / adapter | Keycloak `26.8.2` / lokaal meegeleverde `keycloak-js` `26.2.5` |
| App-realm | `unbreakable`; `master` uitsluitend voor beheer |
| Publieke SPA-client | `unbreakable-spa`, zonder client secret |
| Issuer | `${APP_ORIGIN}/auth/realms/unbreakable` |
| Discovery | `${APP_ORIGIN}/auth/realms/unbreakable/.well-known/openid-configuration` |
| JWKS | `${APP_ORIGIN}/auth/realms/unbreakable/protocol/openid-connect/certs` |
| API-audience | `unbreakable-api`, uitsluitend op access tokens |
| Login/logout redirect | exact `${APP_ORIGIN}/`, zonder wildcard |
| Web origin | exact `${APP_ORIGIN}` |
| Flow | Authorization Code, verplichte PKCE `S256`; geen implicit, password, service-account, device of CIBA flow |
| Tokenvalidatie API | RS256-handtekening, issuer, audience, exp/nbf, `sub` en payload `typ=Bearer`; 15 seconden klokmarge |
| Standaard sessie | Access token 5 minuten; SSO idle 30 minuten; maximaal 10 uur |

`APP_ORIGIN` is één HTTPS-origin zonder afsluitende slash of pad. Verander bij een
andere origin zowel de Compose-configuratie als de client met `keycloak-init`;
oude tokens en oude issuergebonden migraties worden niet automatisch geaccepteerd.

De proxy routeert `/auth/` naar Keycloak. Keycloak gebruikt `start` met HTTP alleen
achter de proxy, een vaste HTTPS-hostname en vertrouwde `X-Forwarded-*`-headers uit
het controlenetwerk. De beheerconsole en de `master`-realm zijn publiek geblokkeerd in
BunkerWeb. Open ze via een tunnel: `ssh -N -L 7080:127.0.0.1:7080 gebruiker@server`
en surf naar `http://127.0.0.1:7080/auth/admin/`. Meld aan met de
beheerder uit `.env`; de bootstrapvariabelen maken uitsluitend bij de eerste start
een tijdelijke beheerder aan. Roteer/beheer dat account via Keycloak. De API bezit
geen beheerderscredentials. Poort 7080 is alleen een lokale HTTP-beheer/backchannel-
toegang; alle browserlogin verloopt via de vaste HTTPS-origin.

De API haalt discovery en JWKS met de **publieke issuer-URL** op. De TCP-verbinding
gaat intern naar `bunkerweb:8443`, met behoud van de oorspronkelijke TLS-hostnaam,
SNI, issuer en certificaatvalidatie. Dit werkt ook wanneer `APP_DOMAIN=localhost`;
`localhost` in de API-container verwijst anders naar de API zelf. Er is geen
HTTP-metadatafallback of uitgeschakelde certificaatcontrole.

`infra/keycloak/realm.json` bevat de configuratie zonder credentials. De initializer
past uitsluitend deze app-realm en client aan via de Admin REST API. Hij maakt
`anna`, `bram` en `chris` met synthetische `example.test`-adressen aan wanneer ze nog
niet bestaan; bestaande accounts, wachtwoorden en IDs worden behouden.
Testwachtwoorden staan in `KC_TEST_ANNA_PASSWORD`, `KC_TEST_BRAM_PASSWORD` en
`KC_TEST_CHRIS_PASSWORD` in `.env`. Zoek ze in de beheerconsole onder
**unbreakable → Users**. De user-ID is de `sub` in tokens voor deze realm.

```bash
docker compose run --rm keycloak-init
docker compose exec -T app cat /run/identity/users.json
```

De uitvoer bevat alleen issuer, namen en IDs. `keycloak-config` bewaart deze
gebruikersdirectory; de API leest hem alleen. Voeg gebruikers toe of wijzig ze in
Keycloak en voer de initializer opnieuw uit om de ontvangerslijst bij te werken.
De API gebruikt deze directory voor de ontvangerslijst. De `sub` is specifiek
voor **deze realm/issuer** en wordt in OpenFGA gebruikt als `user:<sub>`.

De SPA bewaart tokens alleen in geheugen, gebruikt uitsluitend het access token
in de Bearer-header en ververst vóór API-aanvragen. Er is geen vrije gebruikerskeuze
of `X-User` meer. Logout gebruikt een **POST** zodat ook het ID-token niet in de URL
belandt. Bij een mislukte refresh of API-401 wist de adapter tokens en vraagt de UI
opnieuw aan te melden. Een reeds uitgegeven access token kan na logout nog geldig
zijn tot `exp`; refreshsessies eindigen direct. Dat is de normale beperking van
lokale JWT-validatie zonder introspection. Versleutelingssleutels blijven buiten
tokens, de directory en serverlogs.

### Controleren en testen

```bash
curl --fail --cacert .local/tls/ca.crt \
  https://localhost:8443/auth/realms/unbreakable/.well-known/openid-configuration
curl --fail --cacert .local/tls/ca.crt \
  https://localhost:8443/auth/realms/unbreakable/protocol/openid-connect/certs
# Verwacht 401, ook met een vervalste identiteitsheader:
curl --cacert .local/tls/ca.crt -i -H 'X-User: anna' https://localhost:8443/api/me

# Middlewaretests met eigen tijdelijke ondertekeningssleutels; geen database nodig:
docker build --network=host --secret id=build_resolv,src=/etc/resolv.conf \
  -f tests/Dockerfile -t unbreakable-auth-tests .
# Browser- en API-integratietest tegen de draaiende stack (Node 24+):
npm ci
PLAYWRIGHT_BROWSERS_PATH="$PWD/.local/browsers" npx playwright install chromium
PLAYWRIGHT_BROWSERS_PATH="$PWD/.local/browsers" npm run test:auth
npm run test:crypto
```

De middlewaretests controleren geldige, ontbrekende, misvormde, verkeerd
ondertekende, verlopen en nog niet geldige tokens, andere issuers/audiences,
ontbrekende `sub`/`exp`, ID-tokens, unsigned tokens en HS256/RS512-algoritmen. De browsertest doorloopt
werkelijke login/code-uitwisseling, sender- en `X-User`-spoofing, stabiele ontvanger-IDs,
inbox/export, versleuteling/HMAC, refresh, uitgeschakelde password grants, verplichte
PKCE, POST-logout en verlopen-sessie-UI. Hij controleert ook de expliciete migratie met twee eigen legacyfixtures, ruimt zijn eigen berichten op en schrijft
geen tokens, wachtwoorden, traces of screenshots. Alleen geïsoleerde browser-
testcontexten accepteren het lokale ontwikkelcertificaat; de curl-controles en de
API-backchannel controleren de CA-keten afzonderlijk.

Een korte logincontrole zonder berichtfixtures kan met:
`PLAYWRIGHT_BROWSERS_PATH="$PWD/.local/browsers" npm run test:auth -- --smoke=chris`.
De test controleert ook dat de serverlogs geen uitgegeven testtokens of credentials bevatten.

Herstartcontrole: noteer de uitvoer van `/run/identity/users.json`, voer
`docker compose restart keycloak keycloak-db app` uit, wacht tot Keycloak gezond is
en controleer discovery en login opnieuw. IDs, realm/client en directory moeten
gelijk blijven. Bij problemen: `docker compose logs --tail=80 keycloak app bw-scheduler`.
Log of deel nooit tokens of requestbodies met sleutelvelden.
De instelling `CUSTOM_CONF_MODSEC_private-auth-audit` van `bw-scheduler` beperkt auditrecords voor `/auth/`
en `/api/` tot transactiemetadata (`AZ`), zodat headers en bodies met tokens of
sleutels niet in ModSecurity-auditlogs worden gekopieerd. WAF-detectie en blokkering
blijven actief, evenals de bestaande requestlimiet en foutdrempel. De browsertest
vertraagt requests en negatieve controles bewust om die bestaande limieten te
respecteren; een volledige run duurt daarom meerdere minuten.

### Bestaande berichten expliciet migreren

De API voegt nullable `SenderSub`, `RecipientSub` en `IdentityIssuer` toe, zonder
berichten te verwijderen of te herschrijven. Legacyberichten zonder volledige
mapping blijven opgeslagen maar komen niet via bericht-, inbox-, zoek-, export-
of verwijderroutes beschikbaar. Er is geen automatische koppeling op naam.

Kopieer `infra/keycloak/legacy-mapping.example.json` naar `.local/legacy-map.json`.
Vul de exacte historische namen in en koppel ze bewust aan IDs uit de directory.
Controleer de issuer. Maak eerst een databasebackup en controleer de dry-run:

```bash
mkdir -p .local/backups
docker compose exec -T db pg_dump -U unbreakable -d unbreakable > .local/backups/before-identity-migration.sql
python3 scripts/migrate-identities.py .local/legacy-map.json
python3 scripts/migrate-identities.py .local/legacy-map.json --apply
```

Alleen berichten waarvan **beide** namen zijn gemapt, krijgen IDs en de issuer.
Onopgeloste berichten blijven afgeschermd. De update is transactioneel en
herhaalbaar; bestaande mappings worden niet overschreven. `Sender` en `Recipient`
blijven de oorspronkelijke, onveranderlijke namen omdat de mod37-HMAC ook deze
waarden omvat. Nieuwe berichten gebruiken de tokennaam en de gekozen directorynaam
als cryptografische context. De migratie zet volledig gemapte berichten in dezelfde
wachtrij als nieuwe berichten. De API geeft ze vrij zodra beide OpenFGA-tuples
bevestigd zijn. Al eerder gemapte berichten voor de huidige issuer worden bij
opstarten automatisch in die wachtrij gezet.

### Officiële documentatie

- [Keycloak reverse proxy](https://www.keycloak.org/server/reverseproxy)
- [Keycloak hostname](https://www.keycloak.org/server/hostname)
- [Keycloak health checks](https://www.keycloak.org/observability/health)
- [Keycloak JavaScript adapter](https://www.keycloak.org/securing-apps/javascript-adapter)
- [Keycloak Admin REST API](https://www.keycloak.org/docs-api/26.8.2/rest-api/index.html)
- [ASP.NET Core JWT bearer authentication](https://learn.microsoft.com/en-us/aspnet/core/security/authentication/configure-jwt-bearer-authentication?view=aspnetcore-10.0)
- [BunkerWeb 1.6.16 configuratiebron](https://github.com/bunkerity/bunkerweb/tree/v1.6.16/src/common/core)


## OpenFGA-configuratie en controle

| Instelling | Waarde |
|---|---|
| Server en datastore | `openfga/openfga:v1.22.1` en `postgres:17.12` |
| Intern API-adres | `http://openfga:8080` |
| Store | `unbreakable` |
| Autorisatiemodel | `infra/openfga/model.json`, schema 1.1 |
| Store-ID en authorization-model-ID | `/run/openfga/config.json` in de API-container |
| Persistente volumes | `openfga-dbdata` voor model en tuples, `openfga-config` voor de IDs |

De OpenFGA-database gebruikt de afzonderlijke gebruiker `openfga` en
`FGA_DB_PASSWORD`. De database, OpenFGA-API en playground hebben geen gepubliceerde
hostpoorten. De Compose-job beheert de store op het interne netwerk. De API gebruikt
de vastgelegde store en modelversie bij iedere beslissing en wijziging. Hergebruik
bij een bestaande installatie de database en het configuratievolume samen.
Na een modelwijziging kan de initializer een nieuwe modelversie vastleggen.
Herstart de API daarna zodat zij die versie inlaadt.

```bash
docker compose run --rm openfga-init
docker compose exec -T app cat /run/openfga/config.json
docker compose logs --tail=40 openfga-migrate openfga-init openfga
```

Voor de voorbeeldtuples heb je de drie gebruikers uit `keycloak-init` nodig.
`message:example` is een afzonderlijk OpenFGA-object zonder PostgreSQL-bericht.
`message:example-other` heeft geen relaties. De acties hieronder tonen de tuples
en beslissingen rechtstreeks in OpenFGA.

```bash
docker compose run --rm openfga-init examples
docker compose run --rm openfga-init tuples example
docker compose run --rm openfga-init check anna can_read example
docker compose run --rm openfga-init check anna can_delete example
docker compose run --rm openfga-init check bram can_read example
docker compose run --rm openfga-init check bram can_delete example
docker compose run --rm openfga-init check chris can_read example
docker compose run --rm openfga-init check chris can_delete example
docker compose run --rm openfga-init check anna can_delete example-other
```

| Gebruiker | `can_read` op `example` | `can_delete` op `example` |
|---|---|---|
| Anna | nee | ja |
| Bram | ja | nee |
| Chris | nee | nee |

### Berichttoegang via de API controleren

Meld de drie testgebruikers aan in afzonderlijke browserprofielen. Verstuur als Anna
een synthetisch bericht naar Bram en noteer het getoonde bericht-ID. Haal per
gebruiker de access token uit de Bearer-header van een recente app-aanvraag in
DevTools. Gebruik onderstaande verborgen invoer voor lokale curl-aanvragen.
Wacht tussen verzoeken om binnen de BunkerWeb-limieten te blijven en vernieuw
verlopen tokens via de SPA voordat je verdergaat.

```bash
read -rsp 'Access token Anna: ' ANNA; echo
read -rsp 'Access token Bram: ' BRAM; echo
read -rsp 'Access token Chris: ' CHRIS; echo
read -rp 'Bericht-ID: ' MESSAGE_ID
api() {
    local token="$1"
    shift
    printf 'header = "Authorization: Bearer %s"\n' "$token" |
        curl --silent --show-error --cacert .local/tls/ca.crt --config - \
             --write-out '\nHTTP %{http_code}\n' "$@"
}
base=https://localhost:8443/api/messages
api "$BRAM" "$base/$MESSAGE_ID"
api "$ANNA" "$base/$MESSAGE_ID"
api "$CHRIS" "$base/$MESSAGE_ID"
api "$BRAM" "$base"
api "$BRAM" "$base?from=anna&q=ann"
api "$BRAM" "$base/export"
api "$CHRIS" "$base"
api "$CHRIS" "$base?from=anna&q=ann"
api "$CHRIS" "$base/export"
api "$BRAM" -X DELETE "$base/$MESSAGE_ID"
api "$CHRIS" -X DELETE "$base/$MESSAGE_ID"
docker compose run --rm openfga-init tuples "$MESSAGE_ID"
api "$ANNA" -X DELETE "$base/$MESSAGE_ID"
docker compose run --rm openfga-init tuples "$MESSAGE_ID"
unset ANNA BRAM CHRIS
```

Bram krijgt `200` bij het ophalen. Het bericht komt alleen bij hem in de inbox,
zoekresultaten en export voor. Anna en Chris krijgen `404` bij individueel lezen.
Bram en Chris krijgen `404` bij verwijderen. Anna krijgt `204` zodra het bericht
en de twee tuples verwijderd zijn, of `202` zolang de tuple-opruiming nog loopt.

### Uitval, herstel en persistentie

- Laat een testbericht met twee tuples staan en voer `docker compose stop openfga`
  uit. Lezen, inbox, zoeken, export en verwijderen geven bij een benodigde
  PDP-beslissing `503` zonder berichtgegevens. Versturen kan `202` opleveren.
  Het nieuwe bericht blijft afgeschermd. Voer `docker compose start openfga` uit.
  Na herstel verwerkt de API de wachtende wijzigingen vanzelf.
- Simuleer een ontvangen FGA-write waarvan de bevestiging in PostgreSQL verloren
  ging. Zet uitsluitend bij een synthetisch bericht met twee bestaande tuples
  `"AuthorizationState" = 1` en `"AuthorizationRetryAt" = now() + interval '30 seconds'`
  in `"Messages"` voor het gekozen ID. De ontvanger krijgt tijdelijk `404`.
  Na de geplande herhaling wordt het bericht weer leesbaar en toont `tuples <id>`
  nog steeds precies twee relaties.
- Noteer de Keycloak-gebruikers-IDs, store-ID, model-ID en voorbeeldtuples. Stop en
  start de stack zoals hierboven. Herhaal discovery, aanmelden, het OpenFGA-commando
  `tuples example` en een beslissingscontrole. De IDs en tuples blijven behouden.

[OpenFGA met Docker](https://openfga.dev/docs/getting-started/setup-openfga/docker) ·
[OpenFGA-relaties schrijven](https://openfga.dev/blog/ignore-duplicate-writes-announcement)

## Opbouw

De app bestaat uit twee delen in één container: een single page app (SPA) die in je browser draait, en een API op de server. De SPA praat met de API in JSON. Open de developer tools van je browser (tabblad Network) om te zien wat er over en weer gaat.

```
docker-compose.yml          app, reverse proxy, Keycloak en OpenFGA met datastores
infra/openfga/              model, voorbeeldtuples en initializer
app/
  Program.cs                de API, en opstarten van de databank
  Models/Message.cs         een bericht
  Data/                     databanktoegang (Entity Framework Core)
  wwwroot/                  de SPA
    index.html
    js/app.js               de schermen
    js/api.js               alle calls naar de API
    lib/                    Bootstrap en jQuery
docs/threat-model.md        basis threat model van de starter app
```

### De API

| Methode | Pad | Doet |
|---|---|---|
| GET | `/health` | leeft de app? |
| GET | `/oidc/config` | publieke issuer/clientconfiguratie |
| GET | `/api/me` | gevalideerde sub, naam en issuer |
| GET | `/api/users` | ontvangers met sub en weergavenaam |
| GET | `/api/messages` | leesbare berichten, optioneel `from` (exacte naam) of `q` (deel van de naam) |
| GET | `/api/messages/{id}` | lees één bericht met `can_read` |
| POST | `/api/messages` | bericht versturen, antwoord bevat het bericht-ID |
| DELETE | `/api/messages/{id}` | verwijder één bericht met `can_delete` |
| GET | `/api/messages/export` | je inbox als JSON |

Alle `/api`-routes vereisen `Authorization: Bearer <access_token>`. `X-User` wordt genegeerd. POST accepteert een ontvanger-`sub`; een optioneel oud `sender`-veld wordt genegeerd en onbekende velden worden geweigerd.

Inbox, zoeken en export bevatten alleen berichten waarvoor OpenFGA `can_read`
toestaat. `404` betekent dat een individueel bericht ontbreekt of dat toegang
is geweigerd. `503` betekent dat de API geen beslissing kon verkrijgen.
`POST` retourneert `201` zodra beide tuples bevestigd zijn, of `202` met
`status: "pending"` als synchronisatie verderloopt. Verwijderen maakt het
bericht eerst onbereikbaar en ruimt daarna de twee tuples en de berichtrij op.
De SPA toont na het versturen het bericht-ID. Je kunt een verzonden bericht
later via **Verwijderen op ID** in de inbox verwijderen.

### Bestaande versleuteling en integriteitscontrole

De huidige SPA gebruikt het bestaande **mod37-codeboek**: iedere lijn heeft een
nummer van 1–9999 en precies 40 tekens uit `ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_`.
De browser zet tekst om naar hoofdletters en vervangt spaties door `_`. Een bericht
bevat 1–40 tekens. Per symbool wordt de sleutelwaarde modulo 37 opgeteld; bij
ontsleuteling wordt hij afgetrokken. Iedere codeboeklijn mag maar één keer worden
gebruikt. Wissel codeboek en HMAC-sleutel buiten deze app uit.

Een aparte HMAC-SHA-256-sleutel bevat minstens 32 tekens uit `A–Z`, `a–z`, `0–9`, `_`.
De HMAC-invoer is de UTF-8-encoding van
`JSON.stringify(["MOD37:1", sender, recipient, lineNumber, ciphertext])`.
Het onderwerp is `MOD37:1`; de body is
`MOD37:1:<lijnnummer>:<ciphertext>:<64 kleine hextekens>`.
Afzender en ontvanger in deze MAC zijn de opgeslagen, onveranderlijke namen, ook
na de expliciete migratie naar aparte subject-IDs. Die IDs leveren de identiteit;
weergavenamen worden nooit als bewijs van identiteit gebruikt.

De browser controleert eerst de HMAC met Web Crypto en toont pas daarna plaintext.
De API bewaart uitsluitend het versleutelde formaat en routingmetadata en weigert
onbekende velden, waaronder sleutelvelden. Geen codeboek- of HMAC-sleutel komt in
tokens, requests, OpenFGA, serverlogs of de gebruikersdirectory. Alleen SHA-256-
vingerafdrukken van gebruikte codeboeklijnen worden lokaal bewaard om hergebruik
in dezelfde browser te voorkomen; de lijn zelf wordt niet opgeslagen. Gebruik
HTTPS en bewaar sleutelbestanden buiten Git en Docker-buildcontext.

`app/key-generator.py` genereert willekeurige mod37-sleutels van precies 40 tekens.
Met `--with-hmac` krijgt iedere sleutel een onafhankelijke HMAC-sleutel van 80 tekens.
Het JSON-formaat blijft `{"keys": [...]}`; met HMAC bevat ieder item `encryptionKey`
en `hmacKey`. Bijvoorbeeld:

```bash
python3 app/key-generator.py 10 --with-hmac --output keys.json
```

Plak in het codeboekveld een lijnnummer van 1–9999, een spatie en de waarde van
`encryptionKey`, bijvoorbeeld `1 <de 40 tekens>`. Plak `hmacKey` in het aparte
HMAC-veld. Zonder `--with-hmac` bevat de lijst alleen de mod37-sleutels en moet je
zelf een aparte HMAC-sleutel aanleveren. Gebruik elke codeboeklijn maar één keer.

De acht tests in `app/tests/crypto.test.mjs` controleren encryptie/decryptie,
integriteit, het ontbreken van sleutelvelden in API-verkeer en lokale hergebruik-
controle. Bestaande gegevens worden niet geconverteerd of verwijderd.

Technologie: ASP.NET Core minimal API op .NET 10, Entity Framework Core met PostgreSQL 17, en vanilla JavaScript met Bootstrap, zonder build stap.

## Herkomst

Gebaseerd op [websec-vulnerable-dotnetcore](https://github.com/Splynter-Security/websec-vulnerable-dotnetcore), omgebouwd tot een berichtenapp met een SPA en een API, en bijgewerkt naar .NET 10.
