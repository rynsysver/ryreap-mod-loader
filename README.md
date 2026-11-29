# Ryreap Mod Loader

[![CI](https://github.com/rynsysver/ryreap-mod-loader/actions/workflows/ci.yml/badge.svg)](https://github.com/rynsysver/ryreap-mod-loader/actions/workflows/ci.yml)

Data-only .NET 8 WPF foundation for pack manifests, SHA-256 verification, local profile storage, and a three-pane MVVM shell. No injection, anti-cheat interaction, launcher modification, game-file application, or game launching is included.

`Samples/pack.json` demonstrates the manifest shape. A real pack file is resolved relative to the manifest folder; traversal outside that folder is rejected. `ProfileStore` saves profiles atomically as JSON.

Profile data is stored in `%LocalAppData%\Ryreap Mod Loader\profiles.json`; packs are discovered below `%LocalAppData%\Ryreap Mod Loader\Packs`, one `pack.json` per pack folder.

Use **Install pack** to choose a `.zip` archive or a folder containing `pack.json`. The installer stages the source, rejects unsafe paths and unlisted files, checks every declared file's size and SHA-256, and only then copies the pack into Ryreap's local pack library. `Samples\Ryreap-Sample-Cosmetic-Pack.zip` is a valid test archive.

## Building packs

`Tools\RyreapPackBuilder` is a command-line tool that turns a folder of assets into a valid `pack.json` and `.zip`
(correct paths, sizes and SHA-256 hashes), checked with the app's own installer before anything is written.
See [Tools/RyreapPackBuilder/README.md](Tools/RyreapPackBuilder/README.md) for usage and a full example.

## Automatic checks

Every pull request is built and tested on GitHub Actions. See [docs/CI.md](docs/CI.md).
