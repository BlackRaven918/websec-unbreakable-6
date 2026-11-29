#!/usr/bin/env python3
"""Explicit, additive legacy identity migration. Dry-run by default."""
import argparse
import json
import subprocess

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("mapping", help="JSON file with issuer and users: {old_name: sub}")
parser.add_argument("--apply", action="store_true")
args = parser.parse_args()
with open(args.mapping) as source:
    mapping = json.load(source)
directory = json.loads(subprocess.check_output(
    ["docker", "compose", "exec", "-T", "app", "cat", "/run/identity/users.json"], text=True))
if mapping.get("issuer") != directory["issuer"]:
    parser.error("mapping issuer does not match the configured identity directory")
known = {user["sub"] for user in directory["users"]}
users = mapping.get("users")
if not isinstance(users, dict) or not users or any(not name or sub not in known for name, sub in users.items()):
    parser.error("supply an explicit nonempty name-to-sub mapping using IDs from the identity directory")

def literal(value):
    return "'" + value.replace("'", "''") + "'"

payload = literal(json.dumps(users))
issuer = literal(mapping["issuer"])
sql = f"""
BEGIN;
LOCK TABLE "Messages" IN SHARE ROW EXCLUSIVE MODE;
CREATE TEMP TABLE identity_mapping AS
SELECT key AS old_name, value AS sub FROM jsonb_each_text({payload}::jsonb);
SELECT count(*) AS messages_with_complete_mapping FROM "Messages" m
JOIN identity_mapping s ON m."Sender" = s.old_name
JOIN identity_mapping r ON m."Recipient" = r.old_name
WHERE m."IdentityIssuer" IS NULL AND m."SenderSub" IS NULL AND m."RecipientSub" IS NULL;
"""
if args.apply:
    sql += f"""
UPDATE "Messages" m
SET "SenderSub" = s.sub, "RecipientSub" = r.sub, "IdentityIssuer" = {issuer}, "AuthorizationState" = 1
FROM identity_mapping s, identity_mapping r
WHERE m."Sender" = s.old_name AND m."Recipient" = r.old_name
AND m."IdentityIssuer" IS NULL AND m."SenderSub" IS NULL AND m."RecipientSub" IS NULL;
"""
sql += "COMMIT;" if args.apply else "ROLLBACK;"
subprocess.run(["docker", "compose", "exec", "-T", "db", "psql", "-U", "unbreakable",
                "-d", "unbreakable", "-v", "ON_ERROR_STOP=1"], input=sql, text=True, check=True)
print("Mapping applied. Matched messages are queued for OpenFGA synchronization." if args.apply else "Dry-run only; no changes applied.")
