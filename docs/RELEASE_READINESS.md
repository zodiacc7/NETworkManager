# Release readiness

## Current verified state (2026-12-26)

The public `main` branch contains the initial repository structure and documentation only. The Python and Rust implementation directories currently contain placeholder README files; the source archives have not been committed. The repository has no published GitHub Releases and no version tags.

Do not publish a production release from this repository state.

## Required work before the first release

- [ ] Import the reviewed Python source into `python-version/` (source only; exclude caches, local settings, credentials, and generated files).
- [ ] Import the Rust project into `rust-version/` (Cargo manifest, build script, resources, and `src/`; exclude the prebuilt executable from Git history).
- [ ] Reconcile the fixes and regression tests against the exact source archives. The prior review package is not present in the current runtime, so its contents must be re-created or supplied again before treating those fixes as committed.
- [ ] Run Python syntax checks and unit tests.
- [ ] Run `cargo fmt --check`, `cargo clippy --all-targets -- -D warnings`, and `cargo test` on a Windows runner; also build the GUI executable.
- [ ] Verify the application manifest, icon/resources, configuration defaults, and clean-machine startup.
- [ ] Review dependency licenses and add a project license before distributing binaries.
- [ ] Add release notes describing supported Windows versions, known limitations, checksums, and upgrade instructions.

## Suggested first-release procedure

1. Merge the reviewed source and CI changes into `main`.
2. Require all CI jobs to pass on a clean commit.
3. Create and push an annotated version tag such as `v1.0.0` only after deciding the actual version.
4. Build the Windows executable from that tagged source in GitHub Actions.
5. Attach the generated executable and a source archive to a GitHub Release; publish checksums (SHA-256).
6. Verify the release page and download assets from a clean browser session.

## Candidate artifacts currently available outside this repository

- `NETworkManager-ProxyScanner-Pro.zip` — Python source archive.
- `NETworkManager-Rust-Windows.zip` — Rust source plus a prebuilt Windows executable.

These filenames are informational only; they are not GitHub release assets. Rebuild binaries from reviewed source rather than treating an old executable as a reproducible release.

## Security / publication gate

Only scan systems for which the operator has explicit authorization. Before exposing any web service, verify authentication, CORS allowlists, and loopback-only defaults. Never publish secrets, local configuration, debug logs, or personal data.
