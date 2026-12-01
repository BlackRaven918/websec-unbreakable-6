"""Generate mod37 keys: python app/key-generator.py 10 --with-hmac --output keys.json."""

import argparse
import json
import secrets
import string


MOD37_ALPHABET = string.ascii_uppercase + string.digits + "_"


def generate_key(length=40):
    return "".join(secrets.choice(MOD37_ALPHABET) for _ in range(length))


def generate_hmac_key():
    alphabet = string.ascii_letters + string.digits + "_"
    return "".join(secrets.choice(alphabet) for _ in range(80))


def main():
    parser = argparse.ArgumentParser(description="Generate 40-character mod37 codebook keys (A-Z, 0-9, _).")
    parser.add_argument("amount", type=int, help="number of keys to generate")
    parser.add_argument("--length", type=int, choices=[40], default=40, help="characters per key (mod37 requires 40)")
    parser.add_argument("-o", "--output", default="keys.json", help="output JSON file (default: keys.json)")
    parser.add_argument("--with-hmac", action="store_true", help="generate an independent mod37/HMAC key pair per message")
    args = parser.parse_args()
    if args.amount < 1:
        parser.error("amount must be a positive integer")
    try:
        with open(args.output, "x", encoding="utf-8") as output:
            keys = []
            for _ in range(args.amount):
                encryption_key = generate_key(args.length)
                if args.with_hmac:
                    hmac_key = generate_hmac_key()
                    keys.append({"encryptionKey": encryption_key, "hmacKey": hmac_key})
                else:
                    keys.append(encryption_key)
            json.dump({"keys": keys}, output, indent=2)
            output.write("\n")
    except OSError as error:
        parser.exit(1, f"Could not write {args.output}: {error}\n")


if __name__ == "__main__":
    main()
