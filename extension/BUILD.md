# Building Gentle Stream

<!-- En anglais : ce fichier est lu par les relecteurs d'addons.mozilla.org, qui demandent de quoi reconstruire
     le code compilé (le WASM). -->

All JavaScript, HTML and CSS files are hand-written and shipped as they are: no bundler, no minifier, no
transpiler. The only compiled file is `sound-guard.wasm`, built from the C++ sources listed below.

## Sources of `sound-guard.wasm`

- `obs/sound-guard-plugin/src/sound-guard-core.{hpp,cpp}`: the audio processing (the same code as the Sound Guard
  OBS filter).
- `obs/sound-guard-plugin/src/sound-guard-treatments.{hpp,cpp}`: the treatments and their four levels.
- `extension/wasm/sound-guard-wasm.cpp`: the C functions called by `sound-guard-processor.js`.
- `extension/wasm/build.fsx`: the build script (compiler flags, exported functions).

## Requirements

- Emscripten **4.0.7** (`emcc --version`), installed with emsdk:
  ```sh
  git clone https://github.com/emscripten-core/emsdk.git
  cd emsdk && ./emsdk install 4.0.7 && ./emsdk activate 4.0.7 && source ./emsdk_env.sh
  ```
- .NET SDK 8 or later, for `dotnet fsi` (runs the F# build scripts).

Tested on macOS 15 (arm64).

## Build

From the root of the source archive (or of the repository), with `EMSDK` set by `emsdk_env.sh`:

```sh
dotnet fsi extension/wasm/build.fsx
```

This writes `extension/sound-guard.wasm`. It calls:

```
em++ -std=c++17 -O3 -fno-exceptions -sSTANDALONE_WASM --no-entry -sALLOW_MEMORY_GROWTH=1
     -sEXPORTED_FUNCTIONS=[...] -I obs/sound-guard-plugin/src
     obs/sound-guard-plugin/src/sound-guard-core.cpp obs/sound-guard-plugin/src/sound-guard-treatments.cpp
     extension/wasm/sound-guard-wasm.cpp -o extension/sound-guard.wasm
```

`dotnet fsi extension/package.fsx` rebuilds the WASM and writes both archives (extension and sources) to
`extension/dist/`.

## License

GPL-2.0-or-later (`extension/LICENSE`).
