# Release highlights

When a release adds a user-facing feature worth announcing, update the **What's new** dialog in `src/Reminders.WinUI/MainWindow.WhatsNew.cs` and advance `WhatsNewRevision` when the new highlights are ready to ship. Keep the revision unchanged for fixes that do not change the highlights.

Before tagging a release, verify that the dialog describes the changes being shipped. Replacing older highlights with current fixes also requires advancing the revision so returning users see the updated text.

Keep each highlight short and localize its resource keys in all bundled `Strings/*/Resources.resw` catalogs. Reuse the app's settings controls or link to the relevant settings page when a feature is configurable. Keep the dialog usable offline and leave sign-in, sign-out, or account migration to the user's explicit action.

Run the backend tests to check catalog parity and revision handling. When testing a release on Windows, open it against preferences from the previous release, dismiss the dialog, and reopen the app to check that it appears once. A fresh profile should start with the welcome flow.

# 发布流程

本项目中，“帮我发布一下”表示将当前项目改动提交并推送到 origin，沿用项目版本规则递增补丁版本（用户指定版本时采用指定版本），同步应用与 MSIX 版本，并运行测试。将发布提交纳入 origin/main，推送对应的 v 版本标签。所有构建均在 GitHub Actions 上运行，发布附件只使用对应提交的工作流产物。若推送标签后未自动触发构建，从 GitHub Actions 手动触发对应提交的 Windows 构建。遇到 CI 构建或产物下载失败时，在 GitHub Actions 中排查和重试，禁止使用本机构建替代。核对 x64 和 ARM64 的安装包、便携版、MSIX 及发布说明后，公开 GitHub Release，并确认下载可见。
