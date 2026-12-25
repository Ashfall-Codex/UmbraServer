# umbra-bc7

Encodeur BC7 natif du serveur de fichiers, appelé par `UmbraSyncStaticFilesServer/Utils/Bc7NativeEncoder.cs`.
Les noyaux SIMD viennent de l'ISPC Texture Compressor d'Intel, via le crate `intel_tex_2`.

`dotnet publish -r <rid>` copie `UmbraSyncStaticFilesServer/native/<rid>/libumbra_bc7.so` à côté du serveur.
Les binaires `linux-x64` (prod) et `linux-arm64` (pré-prod) sont commités : ni le déploiement ni l'image Docker n'ont besoin de Rust.

## Repli

Le worker utilise BCnEncoder.Net si :

- `Bc7ConversionUseNativeEncoder` vaut `false` dans la section `MareSynchronos` d'`appsettings.json` (relu sans redémarrage) ;
- la bibliothèque est absente, illisible ou d'une autre version d'ABI (avertissement au démarrage) ;
- l'encodage natif d'une texture échoue (avertissement, puis nouvel essai avec BCnEncoder.Net).

## Régénérer les binaires

Outils utilisés : Rust 1.94.0, cargo-zigbuild 0.25.1, Zig 0.17.1. glibc minimale : 2.28.

```bash
cargo test --release
./build-linux.sh
```

À outils identiques, les binaires obtenus sont identiques à l'octet près. Tout changement de signature demande
d'incrémenter `ABI_VERSION` (`src/lib.rs`) et `AbiVersion` (`Bc7NativeEncoder.cs`).
