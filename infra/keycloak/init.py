"""Idempotent app realm/client setup. Never exports credentials or tokens."""
import json
import os
import sys
from pathlib import Path
from urllib.error import HTTPError
from urllib.parse import urlencode
from urllib.request import Request, urlopen

BASE = os.environ.get("KEYCLOAK_INTERNAL", "http://keycloak:8080/auth")
ORIGIN = os.environ["APP_ORIGIN"].rstrip("/")
REALM = "unbreakable"
token = None


def request(method, path, data=None, form=False):
    headers = {}
    if token:
        headers["Authorization"] = "Bearer " + token
    if data is not None:
        headers["Content-Type"] = "application/x-www-form-urlencoded" if form else "application/json"
        data = (urlencode(data) if form else json.dumps(data)).encode()
    req = Request(BASE + path, data=data, headers=headers, method=method)
    with urlopen(req, timeout=30) as response:
        body = response.read()
        return json.loads(body) if body else None


def main():
    global token
    token = request("POST", "/realms/master/protocol/openid-connect/token", {
        "client_id": "admin-cli", "grant_type": "password",
        "username": os.environ["KC_ADMIN_USERNAME"],
        "password": os.environ["KC_ADMIN_PASSWORD"],
    }, form=True)["access_token"]
    template = json.loads(Path("/setup/realm.json").read_text().replace("${APP_ORIGIN}", ORIGIN))
    client = template.pop("clients")[0]
    path = "/admin/realms/" + REALM
    try:
        request("GET", path)
    except HTTPError as error:
        if error.code != 404:
            raise
        request("POST", "/admin/realms", template)
    else:
        request("PUT", path, template)

    clients = request("GET", path + "/clients?" + urlencode({"clientId": client["clientId"]}))
    if clients:
        client["id"] = clients[0]["id"]
        request("PUT", path + "/clients/" + client["id"], client)
        # PUT client representations do not reliably update embedded mappers.
        mapper_path = path + "/clients/" + client["id"] + "/protocol-mappers/models"
        mappers = request("GET", mapper_path)
        for mapper in client["protocolMappers"]:
            existing = next((m for m in mappers if m["name"] == mapper["name"]), None)
            if existing:
                mapper["id"] = existing["id"]
                request("PUT", mapper_path + "/" + existing["id"], mapper)
            else:
                request("POST", mapper_path, mapper)
    else:
        request("POST", path + "/clients", client)

    # Keycloak manages client-scope associations through separate endpoints.
    client_id = request("GET", path + "/clients?" + urlencode({"clientId": client["clientId"]}))[0]["id"]
    scopes = {scope["name"]: scope["id"] for scope in request("GET", path + "/client-scopes")}
    scope_path = path + "/clients/" + client_id
    for scope in client["defaultClientScopes"]:
        if scope not in scopes:
            raise RuntimeError("Required OIDC scope is missing: " + scope)
        request("PUT", scope_path + "/default-client-scopes/" + scopes[scope])
    for kind, wanted in (("default", set(client["defaultClientScopes"])), ("optional", set())):
        for scope in request("GET", scope_path + "/" + kind + "-client-scopes"):
            if scope["name"] not in wanted:
                request("DELETE", scope_path + "/" + kind + "-client-scopes/" + scope["id"])

    for name in ("anna", "bram", "chris"):
        found = request("GET", path + "/users?" + urlencode({"username": name, "exact": "true"}))
        if not found:
            request("POST", path + "/users", {
                "username": name, "enabled": True, "emailVerified": True,
                "firstName": name.capitalize(), "lastName": "Test",
                "email": name + "@example.test", "requiredActions": [],
                "credentials": [{"type": "password", "temporary": False,
                                 "value": os.environ["KC_TEST_" + name.upper() + "_PASSWORD"]}],
            })

    # Explicit directory snapshot. No admin credentials are shared with the app.
    users = []
    offset = 0
    while True:
        page = request("GET", path + f"/users?first={offset}&max=100")
        users.extend({"sub": user["id"], "name": user["username"]}
                     for user in page if user.get("enabled") and not user.get("serviceAccountClientId"))
        if len(page) < 100:
            break
        offset += 100
    state = {"issuer": ORIGIN + "/auth/realms/" + REALM,
             "users": sorted(users, key=lambda u: u["name"])}
    target = Path("/state/users.json")
    temporary = target.with_suffix(".tmp")
    temporary.write_text(json.dumps(state, indent=2) + "\n")
    temporary.chmod(0o644)
    temporary.replace(target)
    print(json.dumps(state, indent=2))
    print("Realm/client reconciled; existing user IDs and passwords preserved.")


if __name__ == "__main__":
    try:
        main()
    except HTTPError as error:
        # Do not print request bodies, credentials, token responses or headers.
        print(f"Keycloak setup failed: HTTP {error.code} at {error.url.split('?')[0]}", file=sys.stderr)
        sys.exit(1)
