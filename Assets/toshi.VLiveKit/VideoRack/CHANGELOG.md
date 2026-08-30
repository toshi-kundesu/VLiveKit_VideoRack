# Changelog

All notable changes to VLiveKit VideoRack are documented here.

## [0.1.19] - 2026-08-30

### Added

- Added `toshi/VLiveKit/VideoRack/YouTube Downloader`, a dedicated Unity Editor
  workflow for downloading authorized single-video YouTube sources.
- Added Unity-compatible H.264/AAC MP4, best-source-quality MKV, WAV, and MP3
  presets.
- Added live download progress, transfer speed, ETA, cancellation, output reveal,
  and automatic Asset Database refresh for results written under `Assets`.
- Added managed yt-dlp and Deno installation/update in the project `Library`
  cache, using official GitHub Release assets and SHA-256 verification.
- Added custom executable overrides for yt-dlp, Deno, and FFmpeg.
- Added third-party and rights documentation for the downloader toolchain.

### Security and scope

- Restricted input to HTTPS single-video URLs on YouTube-owned host names.
- Disabled playlists, yt-dlp user/system configuration, plugin directories, and
  remote components.
- Deliberately omitted arbitrary yt-dlp arguments, browser cookies,
  authentication/private-video support, age-gate bypass, and DRM bypass.
- Executables are invoked directly without a command shell.

## [0.1.18] - 2026-08-15

- Published VideoRack package version 0.1.18.
