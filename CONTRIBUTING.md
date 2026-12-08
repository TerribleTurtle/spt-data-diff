# Contributing to spt-data-diff

Bug fixes, tests, and pull requests are welcome. This project is independently maintained, so issues and pull requests are reviewed as time permits.

## Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- Optional: a local SPT 3.11-4.1 (`3.11.x`, `4.0.x`, `4.1.x`, or experimental Bleeding Edge) installation for read-only live `SPT_Data` parity tests

## Build and test

Run the full Release build, test suite, and tool package check from the repository root:

```powershell
dotnet build .\SptDataDiff.slnx -c Release
dotnet test .\SptDataDiff.slnx -c Release --no-build
dotnet pack .\src\SptDataDiff.Cli\SptDataDiff.Cli.csproj -c Release --no-build -o .\artifacts
```

Without a local SPT install, the live smoke test skips cleanly while all synthetic unit, diff, schema, and CLI tests run.

### Live SPT parity tests (optional)

To run the read-only live `SPT_Data` parity tests (`LiveSptSmokeTests`), set `SPT_DATA_DIR` (plus optional `SPT_50_DATA_DIR` for cross-version parity and `SPT_MOD_SCAN_DIR` for live mod impact verification; each path auto-resolves SPT 3.11-4.1 and Bleeding Edge install folders, `SPT_Data`, `SPT_Data\Server`, `SPT_Runtime\SPT_Data`, or `database\`) in your shell or a local gitignored `.env` file:

```powershell
$env:SPT_DATA_DIR = "C:\Path\To\SPT_311_Or_4x"
$env:SPT_50_DATA_DIR = "C:\Path\To\SPT_Target"
$env:SPT_MOD_SCAN_DIR = "C:\Path\To\YourMod"
dotnet test .\SptDataDiff.slnx -c Release
```

Live smoke tests never write inside `SPT_Data`. Temporary `.json.gz` snapshots go to your system temp directory and are deleted after the test finishes.

## Code and data rules

- Keep `SptDataDiff.Core` and `SptDataDiff.Cli` on pure .NET 10 BCL with zero third-party runtime NuGet packages.
- Solution-wide `Directory.Build.props` enables nullable reference types, `latest-recommended` analyzers, and `TreatWarningsAsErrors`.
- Never commit BSG or SPT game files, `en.json` locales, `.json.gz` snapshots, `.env` files, or real BSG MongoIds. Use synthetic 24-hex IDs such as `10000000000000000000xxxx` in test fixtures.
- Keep `examples/mod.watch.jsonc` byte-identical to `spt-data-diff init .` and preserve `schemas/*.v1.schema.json` alongside `schemas/*.v2.schema.json`.
- Add or update tests for bug fixes, parser edge cases, and diff rules.

## Pull requests and releases

1. Branch off `main` using `feat/*`, `fix/*`, `docs/*`, or `chore/*`.
2. Run the build, test, and pack commands locally before pushing.
3. Open a pull request against `main` using the PR template and wait for CI (`ubuntu-24.04` and `windows-latest`) to pass.

To configure NuGet.org Trusted Publishing once (maintainers):

1. On NuGet.org under **Trusted Publishing**, add a GitHub Actions policy for package owner (your NuGet.org username), repository owner `TerribleTurtle`, repository `spt-data-diff`, and workflow file `release.yml` (leave **Environment** blank).
2. In GitHub repository **Settings -> Secrets and variables -> Actions -> Variables**, add `NUGET_USER` set to your NuGet.org profile username (not your email address). A `NUGET_API_KEY` repository secret is also supported as a fallback when `NUGET_USER` is unset.

To cut a release (maintainers):

1. Update `<Version>` in `Directory.Build.props` and add a matching `## [X.Y.Z]` section at the top of `CHANGELOG.md`.
2. Merge to `main` and confirm CI passes.
3. Push an annotated tag matching `Directory.Build.props`:

```powershell
git tag -a v0.6.0 -m "Release v0.6.0"
git push origin v0.6.0
```

The release workflow validates tag parity against `Directory.Build.props`, runs tests on Ubuntu and Windows, publishes single-file zips (`win-x64`, `linux-x64`, `osx-arm64`) and `SptDataDiff.Cli.<version>.nupkg`, generates `checksums.txt` and build provenance attestations, creates the GitHub Release from `CHANGELOG.md`, pushes `SptDataDiff.Cli.<version>.nupkg` to NuGet.org via OIDC Trusted Publishing (`NUGET_USER`, or `NUGET_API_KEY` fallback), and scans release archives on VirusTotal (when `VT_API_KEY` is configured). If a GitHub Release already exists, running the `Release` workflow manually from `main` with `overwrite` unchecked retries only the NuGet.org push.
