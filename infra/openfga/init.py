"""Initialize the app's OpenFGA store or administer it from the internal network."""

import argparse
import fcntl
import json
import os
import re
import sys
from pathlib import Path
from urllib.error import HTTPError, URLError
from urllib.parse import urlencode
from urllib.request import Request, urlopen

URL = os.environ["OPENFGA_URL"]
ISSUER = os.environ["APP_ORIGIN"] + "/auth/realms/unbreakable"
STORE_NAME = "unbreakable"
CONFIG = Path("/state/config.json")
SETUP = Path(__file__).parent
IDENTITY = Path("/run/identity/users.json")


def request(path, body=None):
    data = json.dumps(body).encode() if body is not None else None
    req = Request(URL + path, data=data, headers={"Content-Type": "application/json"})
    with urlopen(req, timeout=10) as response:
        payload = response.read()
        return json.loads(payload) if payload else None


def pages(path, collection):
    token = ""
    while True:
        result = request(path + "?" + urlencode({"continuation_token": token}))
        yield from result.get(collection, [])
        token = result.get("continuation_token")
        if not token:
            break


def without_proto_defaults(value):
    if isinstance(value, list):
        return [without_proto_defaults(item) for item in value]
    if isinstance(value, dict):
        # OpenFGA expands these omitted fields when it returns a model.
        defaults = {"relations": {}, "metadata": None, "object": "", "condition": "",
                    "module": "", "source_info": None}
        return {key: without_proto_defaults(item) for key, item in value.items()
                if key not in defaults or item != defaults[key]}
    return value


def model_contents(model):
    return {
        "schema_version": model["schema_version"],
        "type_definitions": without_proto_defaults(model["type_definitions"]),
        "conditions": model.get("conditions", {}),
    }


def initialize():
    expected = json.loads((SETUP / "model.json").read_text())
    with CONFIG.with_suffix(".lock").open("a") as lock:
        fcntl.flock(lock, fcntl.LOCK_EX)
        if CONFIG.exists():
            current = json.loads(CONFIG.read_text())
            if current["issuer"] != ISSUER:
                raise ValueError("The saved OpenFGA configuration belongs to a different issuer.")
            store_id = current["storeId"]
            store = request(f"/stores/{store_id}")
            if store["name"] != STORE_NAME:
                raise ValueError("The saved OpenFGA store has an unexpected name.")
            model_id = current["authorizationModelId"]
            saved = request(f"/stores/{store_id}/authorization-models/{model_id}")
            if model_contents(saved["authorization_model"]) == model_contents(expected):
                return current
        else:
            stores = [store for store in pages("/stores", "stores") if store["name"] == STORE_NAME]
            if len(stores) > 1:
                raise ValueError("Multiple OpenFGA stores match the app store name.")
            store = stores[0] if stores else request("/stores", {"name": STORE_NAME})
            store_id = store["id"]

        model_path = f"/stores/{store_id}/authorization-models"
        matching = next((m for m in pages(model_path, "authorization_models")
                         if model_contents(m) == model_contents(expected)), None)
        model_id = matching["id"] if matching else request(model_path, expected)["authorization_model_id"]
        current = {"issuer": ISSUER, "storeId": store_id, "authorizationModelId": model_id}
        temporary = CONFIG.with_suffix(".tmp")
        temporary.write_text(json.dumps(current) + "\n")
        temporary.chmod(0o644)
        temporary.replace(CONFIG)
        return current


def load_examples(config):
    directory = read_directory()
    templates = json.loads((SETUP / "example-tuples.json").read_text())
    tuples = [{"user": "user:" + directory[item["username"]],
               "relation": item["relation"], "object": item["object"]} for item in templates]
    request(f"/stores/{config['storeId']}/write", {
        "authorization_model_id": config["authorizationModelId"],
        "writes": {"tuple_keys": tuples, "on_duplicate": "ignore"},
    })


def read_directory():
    directory = json.loads(IDENTITY.read_text())
    if directory["issuer"] != ISSUER:
        raise ValueError("The Keycloak directory belongs to a different issuer.")
    return {user["name"]: user["sub"] for user in directory["users"]}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    actions = parser.add_subparsers(dest="action")
    actions.add_parser("examples", help="write the isolated example tuples")
    check = actions.add_parser("check", help="show one OpenFGA authorization decision")
    check.add_argument("username")
    check.add_argument("relation", choices=["can_read", "can_delete"])
    check.add_argument("message")
    read = actions.add_parser("tuples", help="show the stored tuples for one message")
    read.add_argument("message")
    args = parser.parse_args()

    if args.action is None:
        print(json.dumps(initialize()))
        return
    config = json.loads(CONFIG.read_text())
    if config["issuer"] != ISSUER:
        raise ValueError("The saved OpenFGA configuration belongs to a different issuer.")
    if args.action == "examples":
        load_examples(config)
        return
    if not re.fullmatch(r"[A-Za-z0-9-]+", args.message):
        parser.error("supply a message ID without the message: prefix")
    path = f"/stores/{config['storeId']}"
    obj = "message:" + args.message
    if args.action == "check":
        sub = read_directory()[args.username]
        result = request(path + "/check", {
            "authorization_model_id": config["authorizationModelId"],
            "consistency": "HIGHER_CONSISTENCY",
            "tuple_key": {"user": "user:" + sub, "relation": args.relation, "object": obj},
        })
    else:
        result = request(path + "/read", {
            "tuple_key": {"object": obj}, "consistency": "HIGHER_CONSISTENCY",
        })
    print(json.dumps(result, indent=2))


if __name__ == "__main__":
    try:
        main()
    except HTTPError as error:
        sys.exit(f"OpenFGA request failed with HTTP {error.code}.")
    except (URLError, OSError, KeyError, ValueError) as error:
        sys.exit(f"OpenFGA setup or administration failed: {error}")
