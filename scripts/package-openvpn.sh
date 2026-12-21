#!/usr/bin/env bash
# PattN-Proton: bundles the official OpenVPN community installer (OpenVPN Inc., GPL-2.0) into bin/openvpn of a Windows
# release, for package-zip.yml. PattN offers to install it with one click when openvpn.exe is not found
# (OpenVpnLocator.InstallMsiAsync: core, service, TAP-Windows6 and DCO drivers; socks-proxy needs TAP-Windows6, as
# OpenVPN 2.7 has no wintun and socks-proxy turns DCO off). The MSI is pinned by its SHA-256; a mismatch fails the job.
#
# Usage: package-openvpn.sh <os>-<arch> <bin folder>   (windows-64, windows-arm64; anything else bundles nothing)
set -o errexit
set -o pipefail
set -o nounset

VERSION="2.7.10-I001"
case "$1" in
  windows-64)    msi="OpenVPN-$VERSION-amd64.msi"; sha="77b20c83628280422ca04d8979ff61e5871592283231b258eec63afd1e8f3bc3" ;;
  windows-arm64) msi="OpenVPN-$VERSION-arm64.msi"; sha="07c8aa83d9c0d682b23ec4e5b3e3aa1ca71759b17eef54ea786b21ba95131926" ;;
  *) echo "[openvpn] no OpenVPN installer for $1"; exit 0 ;;
esac
dir="$2/openvpn"
mkdir -p "$dir"
curl -fsSL --retry 3 --retry-delay 5 -o "$dir/$msi" "https://swupdate.openvpn.org/community/releases/$msi"
actual="$(sha256sum "$dir/$msi" | cut -d' ' -f1)"
if [[ "$actual" != "$sha" ]]; then
  echo "::error::[openvpn] $msi checksum mismatch: $actual" >&2
  exit 1
fi
cat > "$dir/NOTICE.txt" <<NOTICE
$msi - the official OpenVPN community installer by OpenVPN Inc. (https://openvpn.net/community-downloads/),
licensed under the GNU General Public License v2 (https://github.com/OpenVPN/openvpn/blob/master/COPYING).
Source code: https://github.com/OpenVPN/openvpn and https://github.com/OpenVPN/openvpn-build
SHA-256: $sha
PattN-Proton installs it on request (msiexec /i $msi ADDLOCAL=OpenVPN,OpenVPN.Service,Drivers,Drivers.TAPWindows6,Drivers.OvpnDco /qn).
NOTICE
echo "[openvpn] bundled $dir/$msi (sha256 $sha)"
