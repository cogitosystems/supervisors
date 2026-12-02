#!/bin/sh
# The supervisor's installer (feature 0012, ADR-0017): installs an official `local` supervisor, checked.
#
#   curl -fsSL https://downloads.cogito2.ai/supervisor/install.sh | sudo sh -s -- --key <connection key> [--version <v>] [--data <folder>]
#
# It reads the supervisor index, picks the release named, or the latest, for this machine; downloads its archive; checks
# the archive's SHA-256 against the index, SHA256SUMS.sig against the bundle keys written in below (never a key served
# beside the archive, which comes from the same host), and every file against SHA256SUMS; moves it to
# /opt/cogito-supervisor/<version>/; and runs its `supervisor.sh install` with --data and every other argument it was
# given, --key among them. It refuses, having changed nothing, when any of that can't be done, naming why.
#
# It needs sh, curl, tar, openssl and sha256sum. Everything runs from main, at the end, so that the whole script is read
# before anything runs when it's piped to sh.

# Written in by the build (./build.sh inputs): where official supervisors are downloaded from, and the bundle keys,
# Cogito.Supervisor.Bundles' BundleKeys, any of which signs an official supervisor (ADR-0015).
DOWNLOADS='@DOWNLOADS@'
BUNDLE_KEYS='@BUNDLE_KEYS@'

VARIANT=local
FOLDER=/opt/cogito-supervisor

set -eu

refuse() {
    printf 'install.sh: %s\n' "$*" >&2
    exit 1
}

say() {
    printf 'install.sh: %s\n' "$*"
}

# The bundle keys, one PEM file each in $1.
write_keys() {
    count=0
    file=
    while IFS= read -r line; do
        if [ "$line" = '-----BEGIN PUBLIC KEY-----' ]; then
            count=$((count + 1))
            file="$1/key-$count.pem"
        fi

        if [ -n "$file" ]; then
            printf '%s\n' "$line" >>"$file"
        fi

        if [ "$line" = '-----END PUBLIC KEY-----' ]; then
            file=
        fi
    done <<KEYS
$BUNDLE_KEYS
KEYS

    [ "$count" -gt 0 ] || refuse "it carries no bundle key to check a supervisor with: it wasn't built by ./build.sh inputs."
}

# This variant's releases for rid $2 in the index $1: '<version> <path> <sha256>' a line. Each archive is a JSON object
# with no object inside it, so it's a line once the index is split at its braces.
releases_in() {
    # shellcheck disable=SC2020 # each brace becomes a line break
    tr -d '\r\n' <"$1" | tr '{}' '\n\n' \
        | grep "\"path\"[[:space:]]*:[[:space:]]*\"$VARIANT/[^\"]*/supervisor-$VARIANT-[^\"]*-$2\.tar\.gz\"" \
        | while IFS= read -r archive; do
            path=$(printf '%s\n' "$archive" | sed -n 's/.*"path"[[:space:]]*:[[:space:]]*"\([^"]*\)".*/\1/p')
            sum=$(printf '%s\n' "$archive" | sed -n 's/.*"sha256"[[:space:]]*:[[:space:]]*"\([0-9A-Fa-f]*\)".*/\1/p')
            version=${path#"$VARIANT"/}
            version=${version%%/*}
            if [ "$path" = "$VARIANT/$version/supervisor-$VARIANT-$version-$2.tar.gz" ] && [ -n "$sum" ]; then
                printf '%s %s %s\n' "$version" "$path" "$sum"
            fi
        done
}

main() {
    # --version and --data are the installer's; every other argument, --key among them, goes on to supervisor.sh install
    version=
    data=/var/lib/cogito/supervisor
    key=
    remaining=$#
    while [ "$remaining" -gt 0 ]; do
        argument=$1
        shift
        remaining=$((remaining - 1))
        case $argument in
            --version | --data | --key)
                if [ "$remaining" -eq 0 ] || [ -z "$1" ]; then
                    refuse "$argument needs a value."
                fi

                value=$1
                shift
                remaining=$((remaining - 1))
                case $argument in
                    --version) version=$value ;;
                    --data) data=$value ;;
                    --key)
                        key=given
                        set -- "$@" --key "$value"
                        ;;
                esac
                ;;
            *) set -- "$@" "$argument" ;;
        esac
    done

    [ -n "$key" ] || refuse "it needs --key <connection key>: add a supervisor in the web app to be shown one."

    # what it needs, before it changes anything
    [ "$(id -u)" = 0 ] || refuse "it must run as root: curl -fsSL $DOWNLOADS/supervisor/install.sh | sudo sh -s -- --key <connection key>."
    system=$(uname -s)
    [ "$system" = Linux ] || refuse "the supervisor runs on Linux, and this is $system."
    [ -d /run/systemd/system ] || refuse "this machine isn't running systemd, which runs the supervisor as a service."
    for tool in curl tar openssl sha256sum; do
        command -v "$tool" >/dev/null 2>&1 || refuse "$tool isn't installed: the installer needs curl, tar, openssl and sha256sum."
    done

    machine=$(uname -m)
    case $machine in
        x86_64 | amd64) rid=linux-x64 ;;
        aarch64 | arm64) rid=linux-arm64 ;;
        *) refuse "there's no supervisor for $machine: only for x86_64 (linux-x64) and aarch64 (linux-arm64)." ;;
    esac

    work=$(mktemp -d)
    trap 'rm -rf "$work"' EXIT
    trap 'exit 1' HUP INT TERM
    mkdir "$work/keys" "$work/archive"
    write_keys "$work/keys"

    # the release: the version named, or the latest that isn't a pre-release
    index="$DOWNLOADS/supervisor/index.json"
    curl -fsSL --retry 3 -o "$work/index.json" "$index" || refuse "it couldn't read $index."
    releases_in "$work/index.json" "$rid" >"$work/releases"
    if [ -n "$version" ]; then
        release=
        while read -r candidate rest; do
            if [ "$candidate" = "$version" ]; then
                release="$candidate $rest"
            fi
        done <"$work/releases"
        [ -n "$release" ] || refuse "there's no $VARIANT supervisor $version for $rid in $index."
    else
        release=$(grep -E '^[0-9]+\.[0-9]+\.[0-9]+ ' "$work/releases" | sort -t . -k 1,1n -k 2,2n -k 3,3n | tail -n 1) || true
        [ -n "$release" ] || refuse "there's no $VARIANT supervisor for $rid in $index."
    fi

    read -r version path expected <<RELEASE
$release
RELEASE
    expected=$(printf '%s' "$expected" | tr 'A-F' 'a-f')

    # the archive, as the index lists it
    address="$DOWNLOADS/supervisor/$path"
    archive="$work/${path##*/}"
    say "Downloading the $VARIANT supervisor $version for $rid from $address."
    curl -fsSL --retry 3 -o "$archive" "$address" || refuse "it couldn't download $address."
    actual=$(sha256sum "$archive" | cut -d ' ' -f 1)
    [ "$actual" = "$expected" ] || refuse "${path##*/}'s SHA-256 is $actual, not $expected as the index lists it."

    # files and folders alone, into a folder of the installer's own; the archive's names, listed once
    tar -tvzf "$archive" >"$work/entries" || refuse "${path##*/} isn't a gzipped tar archive."
    if grep -qv '^[-d]' "$work/entries"; then
        refuse "${path##*/} holds something other than files and folders (a link?): an official archive holds files alone."
    fi

    tar -tzf "$archive" | sed 's|^\./||' | grep -v '/$' | grep -v '^$' >"$work/names" || true
    tar -xzf "$archive" -C "$work/archive" --no-same-owner || refuse "${path##*/} couldn't be extracted."
    staged="$work/archive"

    # signed by a bundle key this installer carries, and every file as SHA256SUMS lists it, and none it doesn't list
    [ -f "$staged/SHA256SUMS" ] && [ -f "$staged/SHA256SUMS.sig" ] \
        || refuse "${path##*/} has no SHA256SUMS and SHA256SUMS.sig: it isn't signed, so it isn't an official supervisor."
    verified=
    for pem in "$work"/keys/*.pem; do
        if openssl dgst -sha256 -verify "$pem" -signature "$staged/SHA256SUMS.sig" "$staged/SHA256SUMS" >/dev/null 2>&1; then
            verified=yes
            break
        fi
    done
    [ -n "$verified" ] || refuse "${path##*/}'s signature doesn't verify with the bundle keys this installer carries: it isn't an official supervisor."

    if ! failed=$(cd "$staged" && sha256sum -c --strict --quiet SHA256SUMS 2>&1); then
        refuse "${path##*/} doesn't match its SHA256SUMS: $failed"
    fi

    sed 's/^[0-9A-Fa-f]\{64\} [ *]//; s|^\./||' "$staged/SHA256SUMS" >"$work/listed"
    while IFS= read -r name; do
        case $name in
            SHA256SUMS | SHA256SUMS.sig) ;;
            *) grep -Fqx -- "$name" "$work/listed" || refuse "${path##*/} holds $name, which its SHA256SUMS doesn't list." ;;
        esac
    done <"$work/names"

    [ -x "$staged/supervisor.sh" ] || refuse "${path##*/} has no supervisor.sh to install it with."

    # checked: moved into place, and installed by its own supervisor.sh
    target="$FOLDER/$version"
    mkdir -p "$FOLDER"
    rm -rf "$target"
    mv "$staged" "$target"
    chmod 755 "$FOLDER" "$target"
    say "Checked the $VARIANT supervisor $version (signed with a bundle key, every file as SHA256SUMS lists it), and put it in $target."

    status=0
    "$target/supervisor.sh" install --data "$data" "$@" || status=$?
    exit "$status"
}

main "$@"
