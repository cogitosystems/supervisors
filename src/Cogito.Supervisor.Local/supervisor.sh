#!/bin/sh
# Runs the supervisor beside this script with the arguments given: `sudo ./supervisor.sh install --data <folder> --key <key>`
# installs it as a systemd service, and `sudo ./supervisor.sh uninstall` removes it (see src/Cogito.Supervisor.Local/README.md in cogitosystems/supervisors).
exec "$(dirname "$(readlink -f "$0")")/cogito-supervisor" "$@"
