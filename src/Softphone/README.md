# SIPSorcery Softphone

A Windows and iPhone softphone built on SIPSorcery: SIP voice and video calls, several at once,
with a web page doing the media and the SIP library doing the rest. A web version is at
[sipsorcery.com/softphone](https://www.sipsorcery.com/softphone/).

| Folder | What it is |
|---|---|
| [`desktop`](desktop/README.md) | The Windows app (WinForms and WebView2) and its page, `wwwroot`. Its [DESIGN.md](desktop/DESIGN.md), [TESTING.md](desktop/TESTING.md) and [PLUGINS.md](desktop/PLUGINS.md) say how it behaves, what's been tested and how plugins work. |
| [`shared`](shared) | The host the desktop and iPhone apps share: SIP, accounts, contacts, history, the media relay, plugins. |
| [`plugins`](plugins/SIPSorcery.Softphone.Plugins) | `SIPSorcery.Softphone.Plugins`: the named pipe's messages and a client, for programs that answer the softphone's calls, with their audio and video. Samples are in examples/SoftphonePlugins: an [answering machine](../../examples/SoftphonePlugins/AnsweringMachine/README.md), an [OpenAI Realtime voice agent](../../examples/SoftphonePlugins/OpenAIRealtime/README.md), a [test card](../../examples/SoftphonePlugins/TestCard/README.md) that answers with video, and a [talking avatar](../../examples/SoftphonePlugins/AgentAvatar/README.md) on SIPSorcery.RealtimeAgents. |
| [`ios`](ios/README.md) | The iPhone app: the desktop's page in a WKWebView, with native audio and video under CallKit. The [softphone-ios workflow](../../.github/workflows/softphone-ios.yml) builds it and puts it on TestFlight. |
| [`web`](web/README.md) | The desktop's page in a browser, with SIP.js, for testing against the desktop app. |
| [`store`](store/README.md) | The desktop app packaged as MSIX for the Microsoft Store. |
| [`docs`](docs) | Notes that cover more than one of the apps. |

## Building it

From the repository's root, the desktop app and what it uses:

```bash
dotnet build SIPSorcery.Softphone.slnf
```

or run it from `desktop` with `dotnet run -c Release`. The projects reference the SIPSorcery
library in `src/SIPSorcery` directly, so they always build against the current code, and take
their NuGet package versions from `src/Directory.Packages.props`, as the libraries do.

The iPhone app isn't in the solution filter: it needs the iOS workload, and an app needs Xcode
too, so the softphone-ios workflow builds it on GitHub's macOS runner. See
[ios/README.md](ios/README.md#building).

## Releasing

Both apps have one version, `SoftphoneVersion` in [`Version.props`](Version.props): the Windows
exe and its Store package (`1.0.1` is `1.0.1.0` there), and the iPhone app. A release is a tag on
the commit that sets it:

1. Change the version in `Version.props`, by a pull request like any change, and merge it.
2. Tag the merged commit on master and push the tag:

   ```powershell
   git tag softphone-v1.0.1 <commit>
   ```

   ```powershell
   git push origin softphone-v1.0.1
   ```

The tag starts two workflows, which each check first that it's `Version.props`'s version:

- [softphone-windows](../../.github/workflows/softphone-windows.yml) builds the MSIX and uploads it
  to Partner Center as a draft submission, which you submit with the same workflow's *Run workflow*
  ([store/README.md](store/README.md#releasing) has how, and what it needs set up).
- [softphone-ios](../../.github/workflows/softphone-ios.yml) builds, signs and uploads the iPhone app
  to App Store Connect, where you add the build to the version and submit it for review.

Submitting is left to you in both stores. A tag that doesn't start with `softphone-` isn't the
app's: `v*` tags publish the library's NuGet packages. Re-running a tag's run uploads again (the
iPhone build gets a new build number). A change after a version is released needs a higher one:
the App Store takes no more builds of a released version, and Store customers only get a higher
one. The tools are the runners' current ones (the .NET SDK, the iOS
workload and the Xcode it asks for, the Windows SDK), and each run's log names them, so a tag can be
built again from the same code but not always with the same tools.

The design history (the UX prototype the page grew from, and the logo) is in
[examples/Softphonev2](../../examples/Softphonev2/README.md).
