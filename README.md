# VaultClip

Fast, encrypted, ultra-low-RAM clipboard manager for Windows built on **`.NET 10 LTS`** with **`Win + V`** replacement, full multi-format capture, automatic encrypted folder creation, and 4 restrained non-slop themes.

## Download & Install

Grab the latest release from the [Releases](https://github.com/awmhathif/VaultClip/releases/latest) page:

- **Installer (recommended):** `VaultClip-vX.Y.Z-Setup.exe` — standard **Inno Setup** per-user installer (bundles `.NET 10 LTS` for Windows 10/11 64-bit, zero prerequisites, no admin rights required, clean Apps & Features uninstaller).
- **Portable ZIP:** `VaultClip-vX.Y.Z-win-x64-portable.zip` — extract anywhere and run `VaultClip.exe`.
- **Checksums:** `SHA256SUMS.txt` (every release is built on GitHub Actions with **build provenance attestation**).

```powershell
# Verify downloaded installer authenticity (optional)
gh attestation verify VaultClip-v1.1.1-Setup.exe -R awmhathif/VaultClip
```

> **Note:** Releases are currently unsigned, so Windows SmartScreen may show an *Unknown publisher* prompt, and some heuristic/ML antivirus scanners (`!ml`) can occasionally trigger false positives due to the `Win+V` global keyboard hook (`WH_KEYBOARD_LL`) and clipboard APIs. See [SECURITY.md](SECURITY.md), use the portable ZIP, verify provenance above, or build directly from source.

## Features

- **Zero-Plaintext Encryption at Rest**
  - Every clip payload, metadata index entry, preview, image, and thumbnail is encrypted with **AES-256-GCM** (unique 96-bit random nonce, 128-bit tag, and per-record AAD).
  - Default **Windows DPAPI** (`CurrentUser`) key protection for instant `Win + V` unlock; optional **Master Passphrase** mode via **PBKDF2-HMAC-SHA256 (310,000 iterations)** with RAM zeroization on lock and idle auto-lock.
  - **100% offline** — zero telemetry, zero cloud sync, zero external NuGet dependencies, zero Chromium/WebView2.
- **`Win + V` Replacement & Shortcuts**
  - `Win + V` — Quick Popup near caret, mouse, or screen center (does not restart Explorer or trigger the Start menu).
  - `Ctrl + Shift + V` — Backup global Quick Popup shortcut (customizable).
  - `Ctrl + Alt + V` — Full 3-pane manager & inline editor.
  - Inside Quick Popup: `Enter` paste · `Shift + Enter` paste plain text · `Ctrl/Alt + 1–9` instant paste · `Ctrl + P` pin · `Tab` cycle filters · `Ctrl + F` open full window · `Esc` dismiss.
- **Captures Everything & Pastes Faithfully**
  - Unicode text, HTML, RTF, lossless PNG/DIB images (with thumbnails & dimensions), Explorer file/folder drops (`CF_HDROP`), color codes (`#HEX`, `rgb()` with `HEX`/`RGB`/`HSL` chips), URLs, code/JSON (with inline editing & JSON formatter), and optional custom binary formats.
  - Respects Windows privacy flags (`ExcludeClipboardContentFromMonitorProcessing`, `CanIncludeInClipboardHistory = 0`), excludes common password managers by default, and masks detected API keys, private keys, and Luhn-valid card numbers.
- **4 Non-Slop Themes** (switch anytime under **Settings → Appearance → Theme**)
  - **Quiet Graphite** *(default)* — serene tonal dark, zero row borders, pill search & controls.
  - **Paper Index** — warm archival paper, horizontal `1px` ledger rules, cobalt active tick, serif headings.
  - **Field Unit** — matte Braun-inspired bone housing, recessed clip well, signal-orange LED dot.
  - **Nocturne Amber** — matte instrument deck, etched `1px` hairlines, phosphor-amber lock bar.
- **Subtle Copy Confirmation Sound**
  - Zero-dependency in-memory PCM WAV cues played asynchronously via `winmm.dll` (soft tick on capture, crisp snap on copy/paste out), with toggle and **Test** button in Settings.
- **Low RAM & Scalable Storage**
  - Idle tray Working Set: **~4.5–5.2 MB** (`~31 MB` private commit).
  - Default history is **Unlimited** (configurable by count, GB, or age; pinned items never auto-expire).
  - Automatically creates `%LOCALAPPDATA%\VaultClip\`:
    - `vault.key` — DPAPI or passphrase-wrapped 256-bit DEK
    - `index.vci` — AES-256-GCM encrypted metadata & folders index (atomic writes + `.bak`)
    - `config.json` — Non-sensitive preferences only
    - `data\pack-XXXX.vcp` — Append-only encrypted packs (≤ 128 KB clips) with compaction
    - `blobs\<xx>\<id>.vcb` — Sharded encrypted blobs (images & large clips)
    - `thumbs\<xx>\<id>.vct` — Encrypted thumbnail previews (bounded LRU cache)
    - `logs\vaultclip.log` — Error-only log (never logs clipboard content)
  - Supports passphrase-encrypted `.vcbak` backup export/import.

## Build From Source

Requires Windows 10/11 and the **.NET 10 SDK**.

```powershell
# Build Release & run automated crypto/storage test suite
dotnet build VaultClip.sln -c Release
dotnet run --project tests\VaultClip.Tests\VaultClip.Tests.csproj -c Release

# Package portable ZIP, Inno Setup installer (if installed), and SHA256SUMS.txt
powershell -ExecutionPolicy Bypass -File installer\Build-Installer.ps1
```

## Security

See [SECURITY.md](SECURITY.md) for the encryption overview, DPAPI vs. passphrase tradeoffs, and vulnerability reporting.

## License

Licensed under the [MIT License](LICENSE).
