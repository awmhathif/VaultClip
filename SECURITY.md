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

## Reporting a Vulnerability

Please open a private security advisory on GitHub (**Security → Advisories → Report a vulnerability**) rather than posting exploit details in a public issue.
