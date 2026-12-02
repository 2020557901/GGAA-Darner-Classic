# Build the Darner GGAA Classic executable

This package contains the Darner source at upstream commit `179a7bd62ac2002436c5af2d3fb2c1cd1a4a45b7` with the GGAA changes applied. The `portable-patch` folder contains the installer, launcher, default key bindings, and setup documentation corresponding to the binary release.

On Windows x64, install the Rust toolchain and Visual Studio C++ build tools with the Windows SDK. From this directory, run:

```powershell
cargo build --release --locked -p darner
```

The executable is created at `target/release/darner.exe`. The portable patch installs the executable as `darner-input.exe`. Vendor-supplied GPU DLLs are runtime components and are not required for this build.

The public build uses the Release profile with build-machine paths remapped through Rust's `--remap-path-prefix`. The release build label is set through `DARNER_BUILD_NAME=GGAA-Darner-Classic-v0.1.0-preview.1`. The MSVC linker is passed `/PDBALTPATH:darner.pdb`. The packaged `portable-patch/Remove-BuildPath.ps1` replaces the embedded `darner-core` manifest directory with a neutral path of the same length. It takes the original executable, the output executable, and the absolute `crates/darner-core` build path. Darner still checks the `.darner-root` marker in the ancestors of resource paths. A build on another machine may have a different file hash. See `LICENSE` and `CREDITS.md` for licensing and attribution.
