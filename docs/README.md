# Documentation

Current for Reminders for Windows v1.4.2.

## Using the app

| Guide | Contents |
| --- | --- |
| [Getting started](getting-started.md) | Requirements, setup, sync, Settings and recovery |
| [Sign-in options](authentication.md) | Apple-hosted verification, native SMS, remembered sessions and app-specific-password limits |
| [Local test account](demo-account.md) | Persistent sample data without an Apple Account |
| [v1.4.2 release notes](releases/v1.4.2.md) | Changes, downloads, updates and compatibility |
| [Privacy policy](../PRIVACY.md) | Data access, local storage and removal choices |

Install from the Microsoft Store listing or use the GitHub release's matching
x64/ARM64 `Setup.exe`. Portable ZIPs contain the complete app folder. The separate
unsigned MSIX downloads are for publisher upload to Partner Center and require
signing before direct installation.

Tags are view/filter only. Repeating tasks can be created and edited for supported
schedules. Selective unsynced-change recovery is under Settings → Sync & storage.

## Development and distribution

| Guide | Contents |
| --- | --- |
| [Contributing](../CONTRIBUTING.md) | Development setup, checks, translations, and pull requests |
| [Code of Conduct](../CODE_OF_CONDUCT.md) | Community standards and private reporting |
| [Native Windows frontend](native-windows-frontend.md) | Current controls, pane behavior, demo previews and manual UI checks |
| [iCloud 备忘录第二、三阶段开发计划](icloud-notes-roadmap.md) | 富文本、清单、图片、表格、历史版本、冲突处理、附件上传与共享的实施顺序和验收标准 |
| [Continuous integration](ci.md) | Tests, packaging, release tags and artifact boundaries |
| [Website](../website/README.md) | Local development, shared policies and icon, release data, and Vercel setup |
| [Microsoft Store distribution](microsoft-store.md) | Package identity, signing, Store submission and packaged launch |
| [Feature validation](feature-validation.md) | Current automated evidence and remaining live checks |
| [Security verification](../SECURITY_AUDIT.md) | Commands and areas needing independent/live review |

## Protocol research

| Reference | Contents |
| --- | --- |
| [iCloud protocol findings](protocol-findings.md) | Record/sync invariants, authentication and recovery behavior |
| [SRP vectors](srp-reference-vectors.md) | Independent cryptographic fixtures and unresolved edge cases |
| [Tag-sync research](tag-sync-research.md) | Evidence for keeping tag writes disabled |

Research pages identify observed behavior and its limits. They are not a public
Apple API contract. Report issues with the app version and relevant diagnostics,
after removing credentials, tokens and personal reminder contents.
