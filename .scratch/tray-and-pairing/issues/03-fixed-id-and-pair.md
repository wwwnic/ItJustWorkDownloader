# 03: Fixed Extension id, Native Host gives the token

Spec: `.scratch/tray-and-pairing/spec.md` (part 3)

**What to build:** A public `key` in `extension/manifest.json` so the Extension's id is the same everywhere; the App knows that id (`ChromeRegistration.BuiltInExtensionIds`) and always lists it in `allowed_origins`. The Native Host answers `{type: "pair"}` with the token and port from the settings file, without starting the App, and only for an allowed caller origin.

**Blocked by:** none

**Status:** needs-info (spec open question 5)

- [ ] RSA 2048 key generated once; public key (base64 DER) in the manifest; private key not committed
- [ ] `BuiltInExtensionIds` = the id computed from the key; `allowed_origins` = built-in + learned, no duplicates
- [ ] Test: id computed from `extension/manifest.json`'s `key` equals the built-in id
- [ ] `pair` → `{status: "paired", token, port}`; no settings file / no token → `failed` "The App hasn't run yet. Start it once."; caller origin not allowed → `failed`; never launches, never creates the settings file, never logs the token
- [ ] Learning from `X-Extension` kept
- [ ] Tests through `NativeHost` with fakes (and a real settings file in a temp folder)
- [ ] GLOSSARY: Pairing; Native Host entry updated
