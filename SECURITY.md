# Security Policy

## Supported Versions

Security updates target the latest tagged release on `main`:

| Version | Supported |
| --- | --- |
| `1.9.x` | Yes |
| `< 1.9` | Upgrade to latest |

## Reporting a Vulnerability

Please **do not** open a public GitHub issue for security bugs, credential leaks, or capture-bypass findings.

Instead, report privately via [GitHub Security Advisories](https://github.com/Psnastudent/dot/security/advisories/new) with:

- Steps to reproduce or a minimal proof of concept
- Windows version and build number (`winver`)
- Affected component (for example `WindowPrivacy`, `GoogleService`, `ProviderBrowserPolicy`, `ScreenSafety`, or `SkydiveOrchestrator`)

## Security & Privacy Model

- **Capture exclusion (`Private: ON`)**: Dot applies `SetWindowDisplayAffinity` (`WDA_EXCLUDEFROMCAPTURE`) to top-level windows and popups and verifies with `GetWindowDisplayAffinity`. Note that Microsoft documents platform/recorder limits—always test in a preview call before sharing your screen.
- **On-device encryption & credentials**: Saved facts in local SQLite (`dot.sqlite`), preferences, and OAuth vaults use Windows DPAPI (`DataProtectionScope.CurrentUser`) or Windows Credential Manager (`advapi32` / `CredWrite`).
- **Explicit human confirmation**: Destructive, outbound, or purchase-style desktop/communication actions (WhatsApp messages, Gmail sends, Calendar writes, and provider image attachments) require confirmation enforced in C# code.
- **Virtual browser origin allowlist**: Embedded WebView2 tabs (`ProviderBrowserPolicy`) restrict navigation and composer injection strictly to verified chat routes for ChatGPT, Gemini, and Claude.
- **Unprivileged app allowlist**: Dot launches only allowlisted desktop executables and never executes arbitrary shell strings from untrusted screen/web/email text.
