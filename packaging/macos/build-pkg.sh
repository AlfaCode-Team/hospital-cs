#!/usr/bin/env bash
#
# Build a macOS .pkg from a published node.
#
#   build-pkg.sh <publish-dir> <version> <output-dir>
#   build-pkg.sh ./publish/osx-arm64 1.2.3 ./dist
#
# THIS ONE INSTALLS AND STOPS THERE. On Windows the installer registers and
# starts the service, because that machine is a clinic PC nobody will log into
# again. A Mac running this is a developer's or a tester's: it gets the files, a
# hospital-node on the PATH, and the two commands that turn it into a launchd
# job, which the binary already knows how to do itself.
#
# IT IS NOT SIGNED OR NOTARISED. Gatekeeper will say so on first open, and the
# honest fix is an Apple Developer ID, not a workaround. See README.md.
set -euo pipefail

publish="${1:?publish directory}"
version="${2:?version}"
outdir="${3:-dist}"

here="$(cd "$(dirname "$0")" && pwd)"
root="$(mktemp -d)"
scripts="$(mktemp -d)"
trap 'rm -rf "$root" "$scripts"' EXIT

install -d "$root/usr/local/hkm-hospital-node" \
           "$root/usr/local/etc/hkm-hospital-node"

cp -a "$publish"/. "$root/usr/local/hkm-hospital-node/"
chmod 0755 "$root/usr/local/hkm-hospital-node/Hospital.Node"
cp "$here/../../.env.example" "$root/usr/local/etc/hkm-hospital-node/.env.example"
cp "$here/../../LICENSE" "$root/usr/local/hkm-hospital-node/LICENSE"

cat > "$scripts/postinstall" <<'POST'
#!/bin/bash
set -e

env_file=/usr/local/etc/hkm-hospital-node/.env

# NEVER OVERWRITE AN EXISTING .env. It holds this machine's branch identity and
# its sync key, and an upgrade that resets those is an upgrade that silently
# repoints a node at nothing.
if [ ! -f "$env_file" ]; then
  cp /usr/local/etc/hkm-hospital-node/.env.example "$env_file"
  chmod 600 "$env_file"
fi

mkdir -p /usr/local/bin
ln -sf /usr/local/hkm-hospital-node/Hospital.Node /usr/local/bin/hospital-node

cat <<'MESSAGE'

HKM Hospital branch node installed.

  1. Set HMS_BRANCH_ID in /usr/local/etc/hkm-hospital-node/.env
  2. HMS_ENV_FILE=/usr/local/etc/hkm-hospital-node/.env hospital-node check
  3. sudo hospital-node install && sudo hospital-node start

Step 2 prints what it read and refuses rather than guessing. The console is
then at http://127.0.0.1:8787/.

MESSAGE
exit 0
POST
chmod 0755 "$scripts/postinstall"

# WHATEVER CAN BE CLEARED, IS. macOS tags anything a build tool writes, and
# pkgbuild carries those tags into the payload as AppleDouble entries. They are
# reconstituted as attributes on install rather than landing as "._" files, so
# this is tidiness and not correctness — and com.apple.provenance cannot be
# removed at all on macOS 13 and later, so some will survive. Do not spend an
# afternoon on the ones that remain.
xattr -cr "$root" 2>/dev/null || true

mkdir -p "$outdir"
pkg="$outdir/hkm-hospital-node-${version}.pkg"
pkgbuild \
  --root "$root" \
  --scripts "$scripts" \
  --identifier team.alfacode.hkm-hospital-node \
  --version "$version" \
  --install-location / \
  "$pkg" >/dev/null
echo "$pkg"
