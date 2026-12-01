#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
mkdir -p .local/tls
if [[ -e .local/tls/ca.key || -e .local/tls/localhost.key ]]; then
    echo 'Local TLS keys already exist; keeping the existing certificates.'
    exit 0
fi
umask 077
openssl req -x509 -newkey rsa:3072 -nodes -sha256 -days 3650 \
  -keyout .local/tls/ca.key -out .local/tls/ca.crt \
  -subj '/CN=Unbreakable local development CA' \
  -addext 'basicConstraints=critical,CA:TRUE' \
  -addext 'keyUsage=critical,keyCertSign,cRLSign' 2>/dev/null
openssl req -new -newkey rsa:3072 -nodes -sha256 \
  -keyout .local/tls/localhost.key -out .local/tls/localhost.csr \
  -subj '/CN=localhost' 2>/dev/null
cat > .local/tls/localhost.ext <<'EOF'
basicConstraints=critical,CA:FALSE
keyUsage=critical,digitalSignature,keyEncipherment
extendedKeyUsage=serverAuth
subjectAltName=DNS:localhost,IP:127.0.0.1,IP:::1
EOF
openssl x509 -req -in .local/tls/localhost.csr -CA .local/tls/ca.crt \
  -CAkey .local/tls/ca.key -CAcreateserial -days 365 -sha256 \
  -extfile .local/tls/localhost.ext -out .local/tls/localhost.crt 2>/dev/null
# The scheduler runs unprivileged and needs to read the leaf certificate and key.
# The CA signing key stays private; the TLS directory is mounted only in scheduler.
chmod 755 .local .local/tls
chmod 644 .local/tls/ca.crt .local/tls/localhost.crt .local/tls/localhost.key
echo 'Created local TLS certificates. Trust .local/tls/ca.crt in your browser.'
