# Third-party notices

Skyline Shell's own code is under the [MIT licence](LICENSE). The releases (installer and portable zip) also contain the
following components, each under its own licence. The same list ships with the app as `THIRD-PARTY-NOTICES.txt`.

| Component | Licence | Source |
|-----------|---------|--------|
| .NET 8 runtime and WPF (self-contained releases) | MIT | https://github.com/dotnet/runtime, https://github.com/dotnet/wpf |
| System.Management 8.0.0 | MIT | https://github.com/dotnet/runtime |
| C#/WinRT projections (WinRT.Runtime, Microsoft.Windows.SDK.NET) | MIT | https://github.com/microsoft/CsWinRT |
| BouncyCastle.Cryptography 2.4.0 (update signature checks) | MIT | https://github.com/bcgit/bc-csharp |

Build tools, not part of the installed app: [Inno Setup](https://jrsoftware.org/isinfo.php) (Inno Setup License).

Fonts: Skyline Shell uses the Segoe UI, Segoe Fluent Icons and Segoe MDL2 Assets fonts that come with Windows; no fonts are
included.

## Not included: macOS-style cursor pack

Skyline Shell can apply a macOS-style cursor scheme when a `Cursors` folder with the cursor files sits next to
`SkylineShell.exe`. The pack it was made for, "macOS Cursors for Windows" by antiden
(https://github.com/antiden/macOS-cursors-for-Windows), reproduces Apple's artwork and says it is released under the Apple
User Agreement, so redistribution is not allowed. It is therefore not in this repository or in any release, and the app
hides the cursor option when the folder is missing.
