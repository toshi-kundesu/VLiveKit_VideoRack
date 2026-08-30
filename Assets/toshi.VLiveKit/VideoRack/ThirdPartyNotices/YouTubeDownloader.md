# YouTube Downloader Third-Party Notice

The VLiveKit VideoRack YouTube Downloader invokes external command-line tools.
The downloader integration code in this package is separate from those tools.

## Managed tools

VideoRack does **not** bundle yt-dlp or Deno in the package. When the user chooses
`Install / Update Managed Tools`, the editor downloads the current official
release assets into the Unity project's `Library/VLiveKit/VideoRack/YouTubeDownloader`
cache. The cache is project-local and is not intended to be committed or
redistributed with the package.

### yt-dlp

- Project: yt-dlp
- Upstream repository: https://github.com/yt-dlp/yt-dlp
- Purpose: media extraction and download
- Integrity source: the release asset `SHA2-256SUMS`
- Upstream source license: Unlicense

The upstream project documents that some standalone/PyInstaller release binaries
contain components under additional licenses and that the resulting combined
executable is distributed under GPLv3+. Review the license information shipped
with the exact yt-dlp release before redistributing a cached executable. VLiveKit
only downloads and executes the tool as a separate process; it does not link the
binary into a VLiveKit assembly.

### Deno

- Project: Deno
- Upstream repository: https://github.com/denoland/deno
- Purpose: JavaScript runtime used by current yt-dlp YouTube extraction support
- Integrity source: the release asset-specific `.sha256sum` file
- License: MIT

Deno is downloaded and executed as a separate command-line program. Review the
upstream release and license when redistributing it outside the local project
cache.

## FFmpeg

The downloader uses VideoRack's existing FFmpeg executable for merging separate
video/audio streams and for audio extraction. See `ThirdPartyNotices/FFmpeg.md`
for the exact bundled build information and redistribution obligations.

## Security boundary

The VideoRack UI intentionally:

- accepts only HTTPS single-video URLs on YouTube-owned host names;
- disables yt-dlp user/system configuration files;
- disables yt-dlp plugin directories and remote components;
- explicitly selects the managed/custom Deno and FFmpeg executables;
- does not expose arbitrary command arguments, cookies, authentication, private
  video access, age-gate bypass, DRM bypass, or playlist downloading; and
- starts executables directly without routing the command through a shell.

These controls reduce accidental command/configuration injection, but users are
still responsible for maintaining the host machine and reviewing any custom
executables they choose in the advanced settings.

## Rights and service terms

Downloading online media can implicate copyright, contract, privacy, and service
terms. Use this feature only for media you own, media licensed for the intended
use, or media you have explicit permission to download. This notice is not legal
advice and does not grant rights to any media.
