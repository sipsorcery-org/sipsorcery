# Softphone v2 – moved

The softphone is now in [softphone](../../softphone/README.md) at the repository's root, since
it's published as an app (the Microsoft Store package is in its `store` folder):

- `desktop`: the Windows app (WinForms and WebView2) and its page.
- `shared`: the host the desktop and iPhone apps share.
- `plugins`: the package for writing plugins.
- `ios`: the iPhone app.
- `store`: the MSIX package for the Microsoft Store.
- `web`: the same page in a browser, with SIP.js, for testing.

What's left here is its design history:

- [`prototype/web`](prototype/web/README.md): the UX prototype the app's page grew from (static
  HTML, CSS and JavaScript with a mock call engine).
- `Designs`: the logo.
