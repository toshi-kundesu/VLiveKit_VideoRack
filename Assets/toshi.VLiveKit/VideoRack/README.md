# VLiveKit VideoRack

ライブイベント用の video asset を Unity Editor 上で準備・検証するための tool package です。

## Package

- Package name: `com.toshi.vlivekit.videorack`
- Version: `0.1.19`
- Unity: `2022.3`
- Repository: https://github.com/toshi-kundesu/VLiveKit_VideoRack
- Package root: `Assets/toshi.VLiveKit/VideoRack`

## 主な内容

- YouTube Downloader（権利・許諾のある単体動画向け）
- HAP Converter / Audio Converter
- LTC Audio Generator / Realtime LTC Audio Source / LTC Media Analyzer
- NDI Test Sender / NDI Test Receiver
- RenderTexture Chart Cropper
- Windows / macOS / Linux 向け FFmpeg 配置パス

## インストール

Unity の `Packages/manifest.json` の `dependencies` に追加します。

```json
{
  "dependencies": {
    "com.toshi.vlivekit.videorack": "https://github.com/toshi-kundesu/VLiveKit_VideoRack.git?path=/Assets/toshi.VLiveKit/VideoRack#main"
  }
}
```

VLiveKit sandbox では submodule として `Packages/VLiveKit_VideoRack` に配置し、`file:` 参照で読み込む運用も可能です。

## YouTube Downloader

Unity メニューの `toshi/VLiveKit/VideoRack/YouTube Downloader` から開きます。

### 初回セットアップ

1. `Install / Update Managed Tools` を押します。
2. VideoRack が公式 GitHub Releases から yt-dlp と Deno を取得します。
3. Release の SHA-256 情報で検証した後、次の project-local cache に配置します。

```text
Library/VLiveKit/VideoRack/YouTubeDownloader/<platform>/
```

`Library` 配下のため、managed tool は Unity package や Git 管理対象には入りません。FFmpeg は既存の VideoRack FFmpeg locator から解決します。必要な場合は Advanced settings で yt-dlp / Deno / FFmpeg の executable を個別に指定できます。

### 操作

1. 自身が権利を保有する、ライセンス済み、または明示的な許諾を得た動画であることを確認します。
2. 単体動画の YouTube URL と出力先を指定します。
3. 形式を選び、`Download` を押します。
4. 進捗・速度・ETA を確認し、必要なら `Cancel` で停止します。
5. 完了後に result を Explorer / Finder で表示できます。出力先が `Assets` 配下なら Asset Database を自動更新します。

### 形式

| Preset | 出力 | 用途・注意 |
|---|---|---|
| Unity MP4 | H.264 + AAC/M4A、最大1080p、MP4 | Unity `VideoPlayer` で扱いやすい互換性優先 |
| Best source quality | best video + best audio、MKV | VP9 / AV1 等になる可能性があり、Unity利用前に変換が必要な場合あり |
| Audio WAV | WAV | 非圧縮音声素材 |
| Audio MP3 | high-quality MP3 | 軽量な確認・編集素材 |

### 意図的な制限

安全性と用途の明確化のため、次の機能は実装していません。

- playlist / channel / search URL の一括取得
- browser cookies、login、private video access
- age-gate bypass、DRM bypass
- 任意の yt-dlp 追加引数
- yt-dlp の user/system config や外部 plugin の読み込み

Downloader は HTTPS の `youtube.com`、`youtube-nocookie.com`、`youtu.be` に属する単体動画 URL のみ受け付け、yt-dlp は shell を介さず起動します。

> **権利・利用条件:** ダウンロードできることと、利用・保存・再配布してよいことは同義ではありません。自身が所有する素材、対象用途のライセンスがある素材、または明示的な許諾がある素材に限定してください。YouTube その他のサービス規約、著作権、契約、プライバシー上の義務は利用者が確認してください。

詳細は `ThirdPartyNotices/YouTubeDownloader.md` を参照してください。

## FFmpeg

HAP / audio 変換、LTC media analysis、YouTube Downloader の merge / extraction で FFmpeg を使用します。

- Windows package では、npm package size 対策として分割された `ffmpeg.exe.part*.bytes` payload から `Library/VLiveKit/VideoRack/FFmpeg/...` に executable を復元できる構成です。
- macOS / Linux では package / project 側の所定配置、または各 tool の custom path を使用します。
- 配布時の build・license・Corresponding Source 情報は `ThirdPartyNotices/FFmpeg.md` を確認してください。

## Audio Converter

`toshi/VLiveKit/VideoRack/Audio Converter` から MP3 / WAV / OGG を相互変換できます。出力先、上書き、trim、sample rate、channel、必要に応じた advanced FFmpeg arguments を設定できます。

## LTC Audio Generator

`toshi/VLiveKit/VideoRack/LTC Audio Generator` から SMPTE LTC の 16-bit PCM WAV を生成できます。23.976、24、25、29.97 drop-frame、29.97 non-drop、30 fps、mono / stereo に対応し、生成後の簡易 decode self-check を行います。

## Realtime LTC Audio Source

`toshi/VLiveKit/VideoRack/Create Realtime LTC Audio Source` または `GameObject/VLiveKit/VideoRack/Realtime LTC Audio Source` から scene object を作成できます。free-run または `PlayableDirector` の時間に追従して LTC を `AudioSource` から realtime 出力します。

## NDI Test Sender

`toshi/VLiveKit/VideoRack/NDI Test Sender` から Play Mode に入らず moving test pattern を送信できます。生成した RenderTexture と `Klak.Ndi.NdiSender` を設定した scene rig も作成できます。KlakNDI は optional project dependency であり、この package は直接参照しません。

## NDI Test Receiver

`toshi/VLiveKit/VideoRack/NDI Test Receiver` から Play Mode に入らず NDI source を受信・preview できます。source 一覧更新、target RenderTexture、`Klak.Ndi.NdiReceiver`、preview quad を含む scene rig を作成できます。

## RenderTexture Chart Cropper

`VLiveKit/VideoRack/Video Output Chart` asset に source canvas と pixel region を定義し、`VLiveKit/VideoRack/Render Texture Chart Cropper` component で各 region を個別の RenderTexture に copy します。Edit Mode でも setup 確認に使用できます。

## License

この package 独自の code と asset は repository の `LICENSE` に従います。third-party executable / asset は別 license です。`ThirdPartyNotices` と各 upstream notice を確認してください。
