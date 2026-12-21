#!/bin/bash
DIR="$(cd "$(dirname "$0")" && pwd)"
exec /bin/bash "${DIR}/guest-agent/install-svguest.sh" --gui