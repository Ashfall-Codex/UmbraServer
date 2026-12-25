#!/usr/bin/env bash
# Régénère les bibliothèques Linux embarquées par le serveur de fichiers (prod x64, pré-prod arm64).
# Prérequis : rustup, cargo-zigbuild et Zig (voir README.md).
set -euo pipefail

cd "$(dirname "$0")"
GLIBC="2.28"
OUT="../UmbraSyncStaticFilesServer/native"

# Pas de chemin local (nom d'utilisateur) dans les binaires publiés.
export RUSTFLAGS="--remap-path-prefix=${CARGO_HOME:-$HOME/.cargo}=/cargo --remap-path-prefix=$PWD=/umbra-bc7"

build() {
    local target="$1" rid="$2"
    rustup target add "$target" >/dev/null 2>&1
    cargo zigbuild --release --locked --lib --target "${target}.${GLIBC}"
    mkdir -p "$OUT/$rid"
    cp "target/$target/release/libumbra_bc7.so" "$OUT/$rid/libumbra_bc7.so"
}

build x86_64-unknown-linux-gnu linux-x64
build aarch64-unknown-linux-gnu linux-arm64

shasum -a 256 "$OUT"/*/libumbra_bc7.so
