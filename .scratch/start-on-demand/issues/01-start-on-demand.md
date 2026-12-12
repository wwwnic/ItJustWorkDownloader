# 01 Chrome starts the App when the Extension needs it

Status: resolved

Spec: `../spec.md`. One ticket: App (Native Host mode, launcher, registration, learning the Extension id, start error file) + Extension (launch.js, ensureApp, popup / capture / download list) + real Chrome check.

## Comments

### Done (2026-12-12)

- App: `Startup/NativeHost.cs`, `Startup/AppLauncher.cs`, `Startup/ChromeRegistration.cs`; `Program.cs` runs the Native Host when Chrome starts the exe; `AppSettings.ChromeExtensions`; CORS allows `X-Extension`.
- Extension 0.5.0: `launch.js`, `ensureApp` in background.js, popup "Starting the App…", settings page link.
- Tests: App 350/350 (25 new in StartOnDemandTests + preflight), Extension 123/123 (8 new in launch.test.js), real Chrome `e2e/run.mjs` 18/18 four runs, already-downloaded e2e 26/26.
- Measured (Linux, Chrome for Testing 160): popup opened with the App closed → App answering and the popup's list shown in ~1.6 s; Native Host round trip ~1.2 s.
- Found in real Chrome: no Origin header on the Extension's GET requests → `X-Extension` header. `.status.starting { display: flex }` beat `hidden` → class reset when hiding.
- Not checked (no Windows here): registry key, `CreateProcess` launch (minimized console, job breakaway), Chrome on Windows starting the exe.
