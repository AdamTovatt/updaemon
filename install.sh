#!/bin/bash
# Installs the latest updaemon.
#   curl -fsSL https://raw.githubusercontent.com/AdamTovatt/updaemon/master/install.sh | sudo bash   # system-wide
#   curl -fsSL https://raw.githubusercontent.com/AdamTovatt/updaemon/master/install.sh | bash        # for you only
# Run as root, it installs for the system; otherwise for the user running it. Running it again
# installs the latest version the same way, also over an updaemon 0.x install. It turns on the
# hourly update timer, unless it is on already or was turned off. The build is downloaded to a
# temporary folder (in $TMPDIR, /tmp by default) and puts itself in place from there.
set -euo pipefail

REPO=https://github.com/AdamTovatt/updaemon

case "$(uname -s)-$(uname -m)" in
  Linux-aarch64|Linux-arm64) RID=linux-arm64 ;;
  Linux-x86_64)              RID=linux-x64 ;;
  Darwin-arm64)              RID=osx-arm64 ;;
  *)
    echo "Unsupported platform: $(uname -s) $(uname -m)" >&2
    echo "Supported: Linux (arm64, x64), macOS (Apple Silicon)." >&2
    exit 1
    ;;
esac

# The /releases/latest redirect names the latest version; unlike the API, it has no rate limit.
latest_url=$(curl -fsSLI -o /dev/null -w '%{url_effective}' "$REPO/releases/latest")
VERSION=${latest_url##*/tag/v}
# Releases are tagged v and three numbers, as updaemon reads them too.
if ! [[ "$VERSION" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]]; then
  echo "Could not read the latest version from $latest_url" >&2
  exit 1
fi

# Install only a build that matches its line in the release's SHA256SUMS, read before anything is
# downloaded or written.
if ! sums=$(curl -fsSL "$REPO/releases/download/v$VERSION/SHA256SUMS"); then
  echo "updaemon $VERSION was not installed: its release has no SHA256SUMS to verify it against." >&2
  exit 1
fi
# release.yml writes it with plain `sha256sum *`: lowercase hashes, bare names, no '*'.
expected=$(awk -v name="Updaemon-$RID" '$2 == name { print $1; exit }' <<<"$sums")
if [ -z "$expected" ]; then
  echo "updaemon $VERSION was not installed: SHA256SUMS has no line for Updaemon-$RID." >&2
  exit 1
fi

# Everything is downloaded into a folder of its own, which goes when the script ends, however it ends.
tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT
download="$tmp/updaemon"
printed_file="$tmp/printed"

# Prints what '$1 --version' printed, giving up after 10 seconds: a build that hangs is not
# installed. Its output goes through a file, which a process it left behind cannot hold open.
smoke_run() {
  "$1" --version >"$printed_file" 2>&1 &
  local pid=$!
  ( sleep 10; kill -9 "$pid" ) >/dev/null 2>&1 &
  local watchdog=$!
  wait "$pid" || true
  kill "$watchdog" 2>/dev/null || true
  cat "$printed_file"
}

# Whether any file in the folder $1 can be run: none can on a filesystem mounted noexec.
can_run_in() {
  printf '#!/bin/sh\n' >"$1/probe"
  chmod 755 "$1/probe"
  "$1/probe" 2>/dev/null
}

asset="$REPO/releases/download/v$VERSION/Updaemon-$RID"
if ! curl -fsSL -o "$download" "$asset"; then
  echo "No updaemon $VERSION build for $RID at $asset" >&2
  exit 1
fi

case "$RID" in
  osx-*) actual=$(shasum -a 256 "$download" | cut -d' ' -f1) ;;
  *)     actual=$(sha256sum "$download" | cut -d' ' -f1) ;;
esac
if [ "$actual" != "$expected" ]; then
  echo "updaemon $VERSION was not installed: Updaemon-$RID does not match its SHA-256 in SHA256SUMS; the download is corrupt or was tampered with." >&2
  exit 1
fi
chmod 755 "$download"

# Install only a build that runs.
printed=$(smoke_run "$download")
if [ "$printed" != "$VERSION" ]; then
  if ! can_run_in "$tmp"; then
    echo "updaemon $VERSION was not installed: files in $tmp cannot be run. Set TMPDIR to a folder where they can, then run this again; through sudo, as 'sudo TMPDIR=<folder> bash'." >&2
  else
    echo "updaemon $VERSION did not run here: 'updaemon --version' printed '$printed'." >&2
  fi
  exit 1
fi

# The build knows where this scope keeps updaemon: it copies itself there, runs the copy and links
# the updaemon command to it. It says where, and if that is not on PATH.
"$download" self-install

# Last, so a timer that cannot be set leaves nothing above unsaid. On by default; one that is set
# keeps its interval, and one turned off stays off. Run from the downloaded copy, the same version
# self-install just put in place: this script does not know where the scope's updaemon command
# is, and under sudo, or without ~/.local/bin on PATH, 'updaemon' may not find it. Like any
# command, it first upgrades what an older updaemon left. Exit 3: this user's service manager
# cannot be reached (updaemon has said why); updaemon itself is installed, so that is only a
# warning.
timer_status=0
"$download" timer 1h --keep || timer_status=$?
if [ "$timer_status" -eq 3 ]; then
  echo "Warning: updaemon is installed, but the update timer is not on. Once the above is fixed, turn it on with 'updaemon timer 1h'." >&2
elif [ "$timer_status" -ne 0 ]; then
  echo "updaemon is installed, but the update timer was not turned on. Turn it on with 'updaemon timer 1h'." >&2
  exit 1
fi
