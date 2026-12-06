# Softphone v2 – moved

The softphone is now in [src/SIPSorcery.Softphone](../../src/SIPSorcery.Softphone/desktop/README.md),
since it's published as an app (the Microsoft Store package is in its `store` folder):

- `desktop`: the Windows app (WinForms and WebView2) and its page.
- `store`: the MSIX package for the Microsoft Store.
- `web`: the same page in a browser, with SIP.js, for testing.

What's left here is its design history:

- [`prototype/web`](prototype/web/README.md): the UX prototype the app's page grew from (static
  HTML, CSS and JavaScript with a mock call engine).
- `Designs`: the logo.
