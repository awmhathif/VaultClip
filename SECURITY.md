# Security Policy

## Architecture Summary

- **Cipher:** AES-256-GCM authenticated encryption (unique 96-bit random nonce, 128-bit authentication tag, per-record AAD).
- **Encrypted at rest:** `index.vci`, `data/pack-*.vcp`, `blobs/**/*.vcb`, `thumbs/**/*.vct`, and exported `*.vcbak` backups.
- **Plaintext:** `config.json` contains non-sensitive application preferences only (no clipboard data). `logs/vaultclip.log` writes error types/messages only.
- **Key protection:**
  - Default: Windows DPAPI (`CurrentUser` scope + entropy).
  - Optional: Master passphrase derived via PBKDF2-HMAC-SHA256 (`310,000` iterations) with key memory zeroization on lock.
- **Network:** Zero network calls, zero telemetry, zero cloud sync.

## Known Tradeoffs

- In default DPAPI mode (no passphrase set), any process running under your logged-in Windows user account can request DPAPI decryption of `vault.key`. Enable a **Vault Passphrase** under **Settings → Security & Privacy** if you want protection when VaultClip is locked.
- Windows' own built-in Clipboard History (`Win+V`) maintains a separate copy unless paused via **Settings → Shortcuts → Pause Windows built-in Clipboard History**.

## Release Verification & Antivirus False Positives

- **Reproducible CI builds:** Tagged releases are built directly on GitHub Actions (`windows-latest`, `.NET 10 LTS`) via [`.github/workflows/release.yml`](.github/workflows/release.yml) with **GitHub Artifact Build Provenance Attestation**.
- **Standard packaging:** Uses a standard **Inno Setup 6** installer (`VaultClip-vX.Y.Z-Setup.exe`) plus a plain **portable ZIP** (`VaultClip-vX.Y.Z-win-x64-portable.zip`) and `SHA256SUMS.txt`. No custom self-extracting stub or hidden `cmd.exe` commands are used.
- **Verify any download:**
  ```powershell
  Get-FileHash .\VaultClip-v1.1.1-Setup.exe -Algorithm SHA256
  gh attestation verify .\VaultClip-v1.1.1-Setup.exe -R awmhathif/VaultClip
  ```
- **Why heuristic scanners may warn:** Releases are currently unsigned. Because VaultClip registers a low-level keyboard hook (`WH_KEYBOARD_LL`) for `Win+V` replacement and accesses clipboard APIs (`OpenClipboard`, `AddClipboardFormatListener`, `SendInput`), some machine-learning antivirus heuristics (such as Defender's `!ml` detections) can occasionally flag it falsely. You can always use the portable ZIP, verify provenance, or build from source.

## Reporting a Vulnerability

Please open a private security advisory on GitHub (**Security → Advisories → Report a vulnerability**) rather than posting exploit details in a public issue.
