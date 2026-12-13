# SIPSorcery Softphone

A Windows and iPhone softphone built on SIPSorcery: SIP voice and video calls, several at once,
with a web page doing the media and the SIP library doing the rest. It's an app rather than a
library, so it lives here rather than with the libraries in `src`. A web version is at
[sipsorcery.com/softphone](https://www.sipsorcery.com/softphone/).

| Folder | What it is |
|---|---|
| [`desktop`](desktop/README.md) | The Windows app (WinForms and WebView2) and its page, `wwwroot`. Its [DESIGN.md](desktop/DESIGN.md), [TESTING.md](desktop/TESTING.md) and [PLUGINS.md](desktop/PLUGINS.md) say how it behaves, what's been tested and how plugins work. |
| [`shared`](shared) | The host the desktop and iPhone apps share: SIP, accounts, contacts, history, the media relay, plugins. |
| [`plugins`](plugins/SIPSorcery.Softphone.Plugins) | `SIPSorcery.Softphone.Plugins`: the named pipe's messages and a client, for programs that answer the softphone's calls. A sample is in [examples/SoftphonePlugins](../examples/SoftphonePlugins/AnsweringMachine/README.md). |
| [`ios`](ios/README.md) | The iPhone app: the desktop's page in a WKWebView, with native audio and video under CallKit. The [softphone-ios workflow](../.github/workflows/softphone-ios.yml) builds it and puts it on TestFlight. |
| [`web`](web/README.md) | The desktop's page in a browser, with SIP.js, for testing against the desktop app. |
| [`store`](store/README.md) | The desktop app packaged as MSIX for the Microsoft Store. |
| [`docs`](docs) | Notes that cover more than one of the apps. |

## Building it

From the repository's root, the desktop app and what it uses:

```bash
dotnet build SIPSorcery.Softphone.slnf
```

or run it from `desktop` with `dotnet run -c Release`. The projects reference the SIPSorcery
library in `src` directly, so they always build against the current code, and they take their
NuGet package versions from `src/Directory.Packages.props` (imported by this folder's
`Directory.Packages.props`, which adds the packages only the app uses).

The iPhone app isn't in the solution filter: it needs the iOS workload, and an app needs Xcode
too, so the softphone-ios workflow builds it on GitHub's macOS runner. See
[ios/README.md](ios/README.md#building).

The design history (the UX prototype the page grew from, and the logo) is in
[examples/Softphonev2](../examples/Softphonev2/README.md).
