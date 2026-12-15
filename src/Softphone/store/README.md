# Softphone v2 – Microsoft Store package

The desktop softphone ([../desktop](../desktop/README.md)) packaged as MSIX for the Microsoft
Store. It's the same app with nothing taken out: a self-contained .NET build (the Store doesn't
install .NET), its page, and the package's manifest and images.

| File | What it is |
|---|---|
| `build-msix.ps1` | Builds the package: publish, lay out, index the images, pack, and sign if asked. |
| `Package.appxmanifest` | The manifest, with `$...$` tokens the script fills in (identity, name, version). |
| `Assets/` | The tile and icon images, every scale and size Windows asks for. Made by `make-assets.py`. |
| `listing-images/` | Partner Center's two Store listing logos (1:1 app tile icon, 1:1 box art). Also made by `make-assets.py`. |
| `make-assets.py` | Draws `../desktop/softphone.svg` with headless Edge and cuts every image from it. Run it again if the icon changes. |
| [`PRIVACY.md`](PRIVACY.md) | The privacy policy, for the Windows app and the iPhone's. The Store needs one at a public URL, because the app uses the microphone and camera; so does the App Store, for every app. Both stores link to this file on GitHub, so it stays here. |

## Building it

```powershell
./build-msix.ps1
```

needs the .NET SDK and the Windows SDK (for `makeappx`, `makepri` and `signtool`). It writes
`bin/<Name>_<Version>_x64.msix`, about 54 MB. With no arguments it's a test build with a
placeholder identity (`SIPSorcery.Softphone.Dev`, `CN=SIPSorcery Dev`), and unsigned.

A Store build needs the identity Partner Center gives when the app's name is reserved (the app's
*Product identity* page) and a version above the last one submitted:

```powershell
./build-msix.ps1 -Name <Package/Identity/Name> -Publisher "<Package/Identity/Publisher>" -PublisherDisplayName "<Package/Properties/PublisherDisplayName>" -DisplayName "<the reserved name>" -Version 0.1.0.0
```

and is uploaded unsigned: the Store signs it. The version's last number must be 0. Without
`-Version` it's the `.csproj`'s `<Version>` minus its suffix (`0.0.1-preview` gives `0.0.1.0`).

### Installing a test build

Windows only installs a signed package from a publisher it trusts, so a test build needs one of:

- **A test certificate.** Make one whose subject is the build's publisher, sign with it, and trust
  it on the test PC (the last step needs an administrator, and makes the PC trust anything
  signed with that key, so keep the `.pfx` to yourself and remove the trust afterwards):

  ```powershell
  $cert = New-SelfSignedCertificate -Type Custom -Subject "CN=SIPSorcery Dev" -KeyUsage DigitalSignature -FriendlyName "Softphone test package" -CertStoreLocation Cert:\CurrentUser\My -TextExtension @("2.5.29.37={text}1.3.6.1.5.5.7.3.3", "2.5.29.19={text}")
  ```

  ```powershell
  Export-PfxCertificate -Cert $cert -FilePath bin\test.pfx -Password (ConvertTo-SecureString -String "test" -Force -AsPlainText)
  ```

  ```powershell
  ./build-msix.ps1 -CertificatePath bin\test.pfx -CertificatePassword test
  ```

  then export the certificate without its key:

  ```powershell
  Export-Certificate -Cert (Get-ChildItem Cert:\CurrentUser\My | Where-Object Subject -eq "CN=SIPSorcery Dev" | Select-Object -First 1) -FilePath bin\test.cer
  ```

  and in a PowerShell window run as administrator (it starts in `System32`, so `cd` to this
  folder first), make it one of the PC's trusted roots, and a trusted publisher of apps:

  ```powershell
  Import-Certificate -FilePath bin\test.cer -CertStoreLocation Cert:\LocalMachine\Root
  ```

  ```powershell
  Import-Certificate -FilePath bin\test.cer -CertStoreLocation Cert:\LocalMachine\TrustedPeople
  ```

  Both have to be the local machine's stores: Windows installs packages from a system service,
  which doesn't look at your own, where double-clicking a `.cer` or `.pfx` puts it. And Trusted
  People on its own isn't enough on Windows 11 (seen on build 26200). Short of either, installing
  fails with 0x800B0109 ("The root certificate of the signature in the app package or bundle
  must be trusted").

  Then double-click the `.msix`. To take the trust away afterwards (as administrator):
  `Get-ChildItem Cert:\LocalMachine\Root, Cert:\LocalMachine\TrustedPeople | Where-Object Subject -eq "CN=SIPSorcery Dev" | Remove-Item`.
- **Developer Mode** (Settings, System, For developers), then register the unsigned layout:
  `Add-AppxPackage -Register bin\layout\AppxManifest.xml`.

Remove it with `Get-AppxPackage *Softphone* | Remove-AppxPackage`.

The Windows App Certification Kit runs the Store's automated checks on an installed package:
`appcert.exe test -appxpackagepath bin\<package>.msix -reportoutputpath bin\wack.xml` (in
`C:\Program Files (x86)\Windows Kits\10\App Certification Kit`).

## How the package differs from running the exe

- **Where data goes.** The app keeps everything in `%LOCALAPPDATA%\SIPSorcery\Softphonev2`.
  In the package, Windows sends what it writes there to the package's own copy, under
  `%LOCALAPPDATA%\Packages\<package family name>\LocalCache\Local\SIPSorcery\Softphonev2`, and
  removes it when the app is uninstalled. That's where the log is, too.
- **Firewall.** The manifest adds inbound UDP and TCP rules for `Softphone.exe` on install (and
  takes them away on uninstall), so incoming calls and media get through without Windows
  Firewall asking on the first call. If certification ever objects to them, take the extension
  out: Windows then asks the first time instead.
- **Microphone and camera.** The manifest declares both, so the app has its own switches under
  Settings, Privacy & security, and Windows asks once.
- **WebView2.** The package doesn't carry the WebView2 Runtime. Windows 11 always has it and
  nearly every Windows 10 PC does; on one that doesn't, the app says so and offers Microsoft's
  download page (`Program.cs`) instead of failing.
- **`softphone` on the command line.** The package registers `softphone` as an alias, so Run or
  a terminal can start the packaged app with its switches, which the Start menu can't pass:
  `softphone --profile b` starts a second softphone, so one PC can call itself.
- **x64 only.** Windows 11 on Arm runs it emulated. An Arm64 package is a second publish and a
  bundle; not done yet.

## Getting it into the Store

What any build needs is here: the package, the script that builds it, its images and the
privacy policy. The Store listing, its screenshots, the certification notes and the steps in
Partner Center are kept outside this repository, with the App Store's.

## Before it's listed publicly

Things a Store user would trip over, still to do:

- **`sip:` and `tel:` links.** The package could make the app their handler (a `uap:Protocol`
  extension). A later launch already hands `--dial` to the running copy, so what's left is taking
  a bare `sip:` or `tel:` address on the command line as `--dial` does.
- **The version** in Settings is `0.0.1-preview`. It should match the package's version.
