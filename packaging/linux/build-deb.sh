#!/usr/bin/env bash
#
# Build a .deb from a published Linux node.
#
#   build-deb.sh <publish-dir> <version> <debian-arch> <output-dir>
#   build-deb.sh ./publish/linux-x64 1.2.3 amd64 ./dist
#
# WHAT THIS PACKAGE PROMISES: that `apt install ./hkm-hospital-node_*.deb`
# leaves a machine with a service that starts at boot, a configuration file
# only root can read, and a database directory that a later `apt purge` will
# NOT delete. The last one is the whole reason this is a script and not a
# one-line tar: dpkg's default for a purge is to remove what the package owns,
# and the package must therefore own no part of /var/lib.
set -euo pipefail

publish="${1:?publish directory}"
version="${2:?version}"
arch="${3:?debian architecture, e.g. amd64 or arm64}"
outdir="${4:-dist}"

here="$(cd "$(dirname "$0")" && pwd)"
root="$(mktemp -d)"
trap 'rm -rf "$root"' EXIT

install -d "$root/DEBIAN" \
           "$root/opt/hkm-hospital-node" \
           "$root/etc/hkm-hospital-node" \
           "$root/lib/systemd/system" \
           "$root/usr/share/doc/hkm-hospital-node"

cp -a "$publish"/. "$root/opt/hkm-hospital-node/"
chmod 0755 "$root/opt/hkm-hospital-node/Hospital.Node"
cp "$here/hkm-hospital-node.service" "$root/lib/systemd/system/"
cp "$here/../../LICENSE" "$root/usr/share/doc/hkm-hospital-node/copyright"
cp "$here/../../.env.example" "$root/etc/hkm-hospital-node/.env"
chmod 0640 "$root/etc/hkm-hospital-node/.env"

# INSTALLED-SIZE IS IN KILOBYTES and apt shows it before downloading. A
# self-contained .NET node is around 80 MB, which a person deserves to be told.
#
# ICU IS A REAL DEPENDENCY EVEN THOUGH THIS IS SELF-CONTAINED. The runtime is
# bundled; ICU is not, and Directory.Build.props deliberately leaves
# InvariantGlobalization off because patient names are sorted and compared for
# duplicate detection. The alternatives below are listed newest first, which is
# the order apt resolves them in; extend the list rather than narrowing it,
# because a version missing from it makes the package refuse to install on a
# distribution the node would otherwise run on perfectly.
size="$(du -sk "$root" | cut -f1)"

cat > "$root/DEBIAN/control" <<CONTROL
Package: hkm-hospital-node
Version: $version
Section: misc
Priority: optional
Architecture: $arch
Maintainer: AlfaCode Team <noreply@alfacode.team>
Installed-Size: $size
Depends: libicu76 | libicu74 | libicu72 | libicu71 | libicu70 | libicu69 | libicu67 | libicu66
Homepage: https://github.com/AlfaCode-Team/hospital-cs
Description: Offline-first hospital branch node
 Holds a full local copy of one hospital branch's database, answers the
 clinical console and API from it with no network at all, and synchronises
 with the HKM Hospital cloud whenever one is available.
 .
 Configure /etc/hkm-hospital-node/.env before starting the service: a node
 without HMS_BRANCH_ID refuses to run, by design.
CONTROL

# THE CONFIGURATION IS A CONFFILE, so dpkg asks before replacing it on an
# upgrade instead of overwriting a branch's identity and sync key without a word.
echo "/etc/hkm-hospital-node/.env" > "$root/DEBIAN/conffiles"

cat > "$root/DEBIAN/postinst" <<'POSTINST'
#!/bin/sh
set -e

case "$1" in
  configure)
    # A SERVICE ACCOUNT, NOT root. The node binds a port, reads one directory
    # and writes two; nothing it does needs the machine.
    if ! getent passwd hkm-hospital >/dev/null; then
      adduser --system --group --no-create-home \
              --home /var/lib/hkm-hospital-node \
              --gecos "HKM Hospital branch node" hkm-hospital >/dev/null
    fi

    # NOT OWNED BY THE PACKAGE. These hold the hospital's records and its logs,
    # and a purge must leave both standing. dpkg only removes what it shipped.
    mkdir -p /var/lib/hkm-hospital-node /var/log/hkm-hospital-node
    chown hkm-hospital:hkm-hospital /var/lib/hkm-hospital-node /var/log/hkm-hospital-node
    chmod 0750 /var/lib/hkm-hospital-node /var/log/hkm-hospital-node

    # It holds HMS_SYNC_KEY. Readable by the service, by nobody else.
    chown root:hkm-hospital /etc/hkm-hospital-node/.env
    chmod 0640 /etc/hkm-hospital-node/.env

    if [ -d /run/systemd/system ]; then
      systemctl daemon-reload || true
      systemctl enable hkm-hospital-node.service || true

      if grep -qs '^HMS_BRANCH_ID=.\+' /etc/hkm-hospital-node/.env; then
        systemctl restart hkm-hospital-node.service || true
      else
        # DELIBERATELY NOT STARTED. The node would exit immediately and
        # systemd would retry it five seconds at a time for ever, filling the
        # journal with the same refusal. Say the one thing that fixes it.
        echo ""
        echo "hkm-hospital-node is installed but NOT started."
        echo "Set HMS_BRANCH_ID in /etc/hkm-hospital-node/.env, then:"
        echo "    systemctl start hkm-hospital-node"
        echo ""
      fi
    fi
    ;;
esac
exit 0
POSTINST

cat > "$root/DEBIAN/prerm" <<'PRERM'
#!/bin/sh
set -e
if [ -d /run/systemd/system ]; then
  systemctl stop hkm-hospital-node.service || true
  [ "$1" = remove ] && { systemctl disable hkm-hospital-node.service || true; }
fi
exit 0
PRERM

cat > "$root/DEBIAN/postrm" <<'POSTRM'
#!/bin/sh
set -e
if [ "$1" = remove ] || [ "$1" = purge ]; then
  [ -d /run/systemd/system ] && systemctl daemon-reload || true
fi
if [ "$1" = purge ]; then
  # THE DATABASE AND THE LOGS STAY. A purge is how somebody reinstalls a
  # machine; it is not how they decide to destroy a branch's patient records.
  echo "Left in place: /var/lib/hkm-hospital-node (the database) and /var/log/hkm-hospital-node."
fi
exit 0
POSTRM

chmod 0755 "$root/DEBIAN/postinst" "$root/DEBIAN/prerm" "$root/DEBIAN/postrm"

mkdir -p "$outdir"
deb="$outdir/hkm-hospital-node_${version}_${arch}.deb"
dpkg-deb --root-owner-group --build "$root" "$deb" >/dev/null
echo "$deb"
