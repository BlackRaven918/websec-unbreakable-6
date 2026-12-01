# Opdracht 4 — Keycloak en OpenFGA opzetten en koppelen

## Doel en afbakening

Zet Keycloak op als identity provider en OpenFGA als centrale Policy Decision Point (PDP) voor deze berichtenapp. Beide draaien op de eigen machine via Docker Compose.

Deze opdracht omvat de infrastructuur en de configuratie van Keycloak en OpenFGA, plus de nodige aanpassingen aan de SPA en de API om authenticatie en centrale autorisatie werkend te maken. Vervang `X-User` als identiteitsbron en koppel de berichten aan de relaties in OpenFGA. Maak nog geen reflectie, vergelijking met OPA, verslag, AI-verantwoording of wijzigingen aan het threat model. Technische installatie- en testdocumentatie hoort wel bij deze scope.

## Bestaand project

- De app gebruikt ASP.NET Core op .NET 10, PostgreSQL en een SPA in vanilla JavaScript.
- `docker-compose.yml` bevat de app, PostgreSQL en BunkerWeb als reverse proxy met HTTPS.
- Breid deze opstelling uit. Behoud de bestaande functionaliteit en gegevens en pas netwerken en HTTPS-configuratie aan waar de integratie dat vereist.
- Bekijk vóór wijzigingen de bestaande configuratie en kies vrije poorten en passende netwerken.
- Gebruik expliciete imageversies en controleer de bijbehorende officiële documentatie bij de uitvoering.

## Keycloak

1. Voeg Keycloak toe aan Docker Compose met persistente opslag. Gebruik voor Keycloak een eigen database en databasegebruiker; hergebruik de applicatietabellen niet.
2. Maak een aparte realm voor de berichtenapp. Gebruik de `master`-realm uitsluitend voor beheer.
3. Configureer een publieke OIDC-client voor de SPA:
   - Authorization Code Flow met verplichte PKCE en `S256`.
   - Geen client secret in de browser.
   - Beperk redirect-URI's en toegestane web origins tot de concrete adressen van de app.
   - Schakel flows die de app niet nodig heeft uit, waaronder implicit flow en direct access grants.
4. Configureer een herkenbare API-audience in het access token en documenteer de verwachte waarde.
5. Maak minstens drie testgebruikers aan om afzender, ontvanger en een buitenstaander te testen. Gebruik uitsluitend testgegevens.
6. Gebruik `sub` als stabiele gebruikersidentifier voor de OpenFGA-relaties. Een gebruikersnaam kan als weergavenaam dienen. Documenteer dat de identifiers binnen de gekozen realm/issuer worden gebruikt.
7. Configureer een vaste, voor de browser bereikbare HTTPS-issuer via de reverse proxy. Zorg dat de API dezelfde issuer en de bijbehorende discovery- en JWKS-endpoints kan bereiken.
8. Documenteer realm, client-ID, issuer, discovery-URL, API-audience, toegestane redirects en de manier om de testgebruikers terug te vinden.

## OpenFGA

1. Voeg OpenFGA toe aan Docker Compose met een persistente datastore. Gebruik een eigen database en databasegebruiker.
2. Voer de benodigde databasemigraties uit voordat OpenFGA start. Maak de opstartvolgorde en gereedheidscontroles reproduceerbaar.
3. Houd de OpenFGA-API binnen het interne netwerk. De SPA communiceert er niet rechtstreeks mee. Beperk eventuele lokale beheertoegang tot localhost of een beveiligde beheerroute.
4. Maak een store voor deze app en bewaar het autorisatiemodel als bestand in de repository.
5. Definieer de typen `user` en `message`, met de volgende relaties en rechten:
   - `sender`: de afzender van een bericht.
   - `recipient`: de ontvanger van een bericht.
   - `can_read`: uitsluitend afgeleid van `recipient`.
   - `can_delete`: uitsluitend afgeleid van `sender`.
6. Gebruik voor gebruikers objecten als `user:<sub>` en voor berichten `message:<id>`. Gebruik geen wijzigbare weergavenamen als relatie-identifiers.
7. Voorzie een reproduceerbare initialisatie die de store en het model aanmaakt en de store-ID en authorization-model-ID oplevert. Documenteer hoe een bestaande installatie opnieuw wordt gebruikt.
8. Voeg afzonderlijke voorbeeldtuples voor een testbericht toe. Koppel daarnaast het schrijven en verwijderen van relaties voor echte berichten aan de API, zoals hieronder beschreven.
9. Documenteer het interne API-adres, store-ID, authorization-model-ID en hoe voorbeeldtuples en beslissingen kunnen worden gecontroleerd.

## SPA en API koppelen

1. Laat de SPA aanmelden via Keycloak met OIDC Authorization Code Flow en PKCE (`S256`). Voorzie ook afmelden en een duidelijke afhandeling van verlopen sessies. Gebruik een geschikte OIDC-library en bewaar tokens niet in URL's of logs.
2. Stuur het access token mee als `Authorization: Bearer <token>` bij beschermde API-aanvragen. Verwijder de vrije gebruikerskeuze en het gebruik van `X-User` als bewijs van identiteit.
3. Laat de API access tokens valideren met de gangbare JWT/OIDC-middleware. Controleer de handtekening, toegestane algoritmen, issuer, API-audience, vervaldatum en eventuele `nbf`. Accepteer geen ID-token als API-access token. Ontbrekende of ongeldige authenticatie geeft `401`.
4. Leid de identiteit uitsluitend af uit het gevalideerde token. Gebruik `sub` voor relaties en de geauthenticeerde afzender; vertrouw hiervoor niet op een header of afzenderveld uit de requestbody. Pas gebruikersselectie en berichtopslag aan zodat ontvangers stabiele identifiers gebruiken en namen als weergave behouden blijven.
5. Laat de API voor elke toegang tot een bericht OpenFGA raadplegen met de ingestelde store en het expliciete authorization-model-ID. Gebruik `can_read` voor lezen en `can_delete` voor verwijderen. Een weigering geeft geen berichtinhoud vrij; een fout of onbereikbare PDP mag nooit toegang verlenen.
6. Schrijf bij ieder nieuw bericht de `sender`- en `recipient`-tuples naar OpenFGA. Ruim de bijbehorende tuples bij verwijdering op. Handel gedeeltelijke fouten tussen database en OpenFGA af met herstelbare, idempotente stappen; een onvolledige synchronisatie mag geen ongeoorloofde toegang opleveren.
7. Laat OpenFGA ook bepalen welke berichten de inbox, zoekresultaten en export mogen bevatten. Filter vóór inhoud wordt teruggestuurd en vóór paginering of tellingen ongeautoriseerde gegevens kunnen onthullen. Gebruik hiervoor passende OpenFGA-query's of controles per bericht.
8. Verwijder autorisatieregels uit de API die zelf afzender of ontvanger vergelijken om toegang te verlenen. De API blijft authenticatie, invoervalidatie en handhaving van de PDP-beslissing uitvoeren; de toegangsregels staan in het OpenFGA-model. Knoppen verbergen in de SPA vervangt geen controle in de API.
9. Voorzie voor bestaande berichten een expliciete migratie van gebruikersnamen naar Keycloak-identifiers en de bijbehorende tuples. Koppel bestaande namen niet automatisch aan willekeurige accounts. Bewaar onopgeloste gegevens zonder ze toegankelijk te maken en documenteer hoe de mapping wordt aangeleverd.
10. Behoud de bestaande versleuteling, integriteitscontrole en het beheer van berichtsleutels. Deze sleutels mogen niet in tokens, OpenFGA-tuples of serverlogs terechtkomen.

## Configuratie en oplevering

- Bewaar wachtwoorden, beheerderscredentials en eventuele API-sleutels buiten Git. Lever een `.env.example` met placeholders en beschrijvingen aan.
- Bewaar realm-/clientconfiguratie, het OpenFGA-model en initialisatie-instructies in de repository. Exporteer geen echte credentials of tokens.
- Documenteer in de README de configuratie, het starten, initialiseren, controleren en herstarten van beide diensten en de gekoppelde app, inclusief eventuele gegevensmigratie.
- Verwijder geen bestaande volumes of databases om de installatie werkend te krijgen.
- Pas de SPA en API aan waar dat nodig is voor deze integratie. Beperk overige wijzigingen tot wat nodig is om de bestaande functionaliteit te behouden.
- Maak of wijzig geen reflectie, verslag, AI-verantwoording of threat model.

## Wanneer is dit klaar?

- De bestaande app en beide nieuwe diensten starten met de gedocumenteerde procedure.
- Keycloak biedt de verwachte realm-discovery en JWKS aan via de ingestelde issuer.
- Inloggen en afmelden werken vanuit de bestaande SPA. De login gebruikt Authorization Code Flow en PKCE en levert een access token met de verwachte issuer, API-audience en `sub` op.
- De API weigert ontbrekende, vervalste, verlopen of voor een andere issuer/audience uitgegeven tokens. Een gewijzigde `X-User`-header of afzender in de requestbody verandert de geauthenticeerde identiteit niet.
- OpenFGA beslist voor een voorbeeldbericht met afzonderlijke afzender en ontvanger:
   - De ontvanger mag lezen en mag niet verwijderen.
   - De afzender mag verwijderen en mag niet lezen.
   - Een derde gebruiker mag geen van beide.
   - Een gebruiker zonder relatie met een ander testbericht krijgt daarvoor geen rechten.
- De testtuples staan los van echte applicatiegegevens. De resultaten zijn reproduceerbaar met gedocumenteerde opdrachten of modelspecifieke tests.
- Dezelfde toegangsregels werken via de API voor individuele berichten, inbox, zoeken en export, ook bij rechtstreekse verzoeken buiten de SPA. Toon dit met browser-devtools of reproduceerbare curl-verzoeken en passende integratietests.
- Nieuwe berichten krijgen de juiste tuples; verwijderen ruimt relaties op. Test ook gedeeltelijke synchronisatiefouten en een onbereikbare PDP: de API geeft daarbij geen ongeautoriseerde gegevens vrij.
- Na een herstart blijven realm, clients, gebruikers, store, model en tuples beschikbaar.

De opdracht is klaar wanneer Keycloak en OpenFGA zijn opgezet, de SPA en API ermee werken en de bovenstaande controles slagen. Reflectie en threat model blijven voor een latere opdracht.
