# AgentsWinBar

If you were asked to install the app (not develop it), follow INSTALL.md instead.

Windows 11 WinUI 3 tray app for AI coding tool usage monitoring (Claude, Codex, Gemini). Reads each provider's Windows sign-in read-only and calls its usage endpoint natively (Services/Native/); the older WSL + [CodexBar CLI](https://github.com/steipete/CodexBar) route remains as an opt-in per provider.

## Stack

.NET 10, WinUI 3, Windows App SDK, MVVM (CommunityToolkit.Mvvm), H.NotifyIcon.WinUI, MSTest/Moq/AwesomeAssertions

## Commands

```bash
dotnet build AgentsWinBar.csproj -c Release -p:Platform=x64 -p:PublishReadyToRun=false   # Build
dotnet test AgentsWinBar.Tests.Unit -c Debug -p:Platform=x64      # Test
dotnet restore AgentsWinBar.sln                                   # Restore
```

## Structure

```
Services/       - Business logic (IWslService, ICodexBarService)
Models/         - Data models, DTOs
ViewModels/     - MVVM ViewModels
Views/          - XAML pages
Helpers/        - Utility classes
```

## Code Style

- **All deliverables in English** (code, comments, commits, docs)
- **Async**: Use `SafeFireAndForget()`, no bare `async void` except event handlers
- **Logging**: `ILogger<T>`, not `Debug.WriteLine`
- **Security**: Use `ProviderConstants.ValidateAndNormalize()` for provider names

## Testing

Required for Services/, Models/, Helpers/ changes. See [.claude/rules/testing.md](.claude/rules/testing.md) for details.

## Shipping

Push finished work straight to `main`; open a pull request only when the owner asks for one. Before pushing, run the validation checklist in [.claude/rules/pr-workflow.md](.claude/rules/pr-workflow.md).

Commit and PR titles start with `Add:`, `Fix:`, `Update:`, `Refactor:`, `Test:`, `Docs:` or `Remove:`.

**Release:** move the `[Unreleased]` changelog entries under `## [x.y.z] - <date>`, add the compare links at the bottom of CHANGELOG.md, commit `Docs: Release x.y.z changelog`, then push an annotated tag `vx.y.z` with the message `AgentsWinBar x.y.z`. The release workflow builds and publishes it; it only takes `vX.Y.Z` tags.

## Security

Read [.claude/rules/security.md](.claude/rules/security.md) before modifying Services/Models.

Critical rules:
- NO GPL dependencies (MIT incompatible)
- NO hardcoded secrets
- ALWAYS validate provider input

## Important Files

- `Services/CodexBarService.cs` - Core usage data fetching
- `Models/ProviderConfig.cs` - Provider validation (security-critical)
- `MainWindow.xaml.cs` - System tray, window animation
- `ViewModels/MainViewModel.cs` - Main UI state

## CI/CD

Workflows: build, test, licenses, pr-title, stale

Build, test and licenses run on every push to `main` (and on PRs). Check the run after pushing and fix a failure straight away. PRs, when used, are squash-merged.

## References

- Setup: [CONTRIBUTING.md](CONTRIBUTING.md#development-setup)
- Architecture: [CONTRIBUTING.md](CONTRIBUTING.md#project-structure)
- Security Policy: [SECURITY.md](SECURITY.md)
- PR Template: [.github/pull_request_template.md](.github/pull_request_template.md)
- Changelog: [CHANGELOG.md](CHANGELOG.md)
