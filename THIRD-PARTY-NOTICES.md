# Third-party notices

The [project's MIT license](LICENSE) applies to the 2026 rewrite. The following materials retain their upstream terms.

- The repo vendors the older open-source [Avalonia TreeDataGrid](https://github.com/AvaloniaUI/Avalonia.Controls.TreeDataGrid) with local changes for the current Avalonia version. See the [retained MIT notice](vendor/Avalonia.Controls.TreeDataGrid.LICENSE.md).
- The app's [Avalonia icon](src/PowerShellAnalyzer.App/Assets/avalonia-logo.ico) comes from the [Avalonia .NET templates](https://github.com/AvaloniaUI/avalonia-dotnet-templates). The template's MIT notice is reproduced below.
- The Inter font inside the MIT-licensed Avalonia.Fonts.Inter package is distributed under the [SIL Open Font License 1.1](https://github.com/rsms/inter/blob/master/LICENSE.txt).
- The [Get-Process test fixture](tests/PowerShellAnalyzer.Tests/Fixtures/get-process-learn.html) is a shortened adaptation of Microsoft's [PowerShell 7.5 Get-Process documentation](https://learn.microsoft.com/en-us/powershell/module/microsoft.powershell.management/get-process?view=powershell-7.5). Its documentation text is from Microsoft and contributors under [CC BY 4.0](https://github.com/MicrosoftDocs/PowerShell-Docs/blob/main/LICENSE.md), and its code examples are under [Microsoft's MIT license](https://github.com/MicrosoftDocs/PowerShell-Docs/blob/main/LICENSE-CODE.md).
- Avalonia's optional separate DevTools executable is governed by its vendor terms. The diagnostics bridge is listed below. [Avalonia licensing FAQ](https://docs.avaloniaui.net/tools/faq)

## Restored NuGet packages

This is a snapshot of the `net11.0` application and test restore on Apple Silicon macOS, including direct and transitive packages. Package links go to version-specific NuGet pages. License expressions are taken from package manifests. A named license file is shipped inside the listed package. Platform-specific and native distributions may have additional notices in their upstream packages.

To inspect the resolved graph for your target, run `dotnet package list --project PowerShellAnalyzer26.sln --include-transitive` from the repository root.

| Package | Resolved version | Declared license |
| --- | --- | --- |
| [Avalonia.Angle.Windows.Natives](https://www.nuget.org/packages/Avalonia.Angle.Windows.Natives/2.1.27548.20260419) | 2.1.27548.20260419 | Package file `LICENSE` |
| [Avalonia.AvaloniaEdit](https://www.nuget.org/packages/Avalonia.AvaloniaEdit/12.0.0) | 12.0.0 | `MIT` |
| [Avalonia.BuildServices](https://www.nuget.org/packages/Avalonia.BuildServices/12.0.0) | 12.0.0 | `MIT` |
| [Avalonia.Controls.ColorPicker](https://www.nuget.org/packages/Avalonia.Controls.ColorPicker/12.1.1) | 12.1.1 | `MIT` |
| [Avalonia.Controls.DataGrid](https://www.nuget.org/packages/Avalonia.Controls.DataGrid/12.1.2) | 12.1.2 | `MIT` |
| [Avalonia.Controls.WebView](https://www.nuget.org/packages/Avalonia.Controls.WebView/12.1.2) | 12.1.2 | `MIT` |
| [Avalonia.Desktop](https://www.nuget.org/packages/Avalonia.Desktop/12.2.0) | 12.2.0 | `MIT` |
| [Avalonia.Fonts.Inter](https://www.nuget.org/packages/Avalonia.Fonts.Inter/12.2.0) | 12.2.0 | `MIT` |
| [Avalonia.FreeDesktop.AtSpi](https://www.nuget.org/packages/Avalonia.FreeDesktop.AtSpi/12.2.0) | 12.2.0 | `MIT` |
| [Avalonia.FreeDesktop](https://www.nuget.org/packages/Avalonia.FreeDesktop/12.2.0) | 12.2.0 | `MIT` |
| [Avalonia.HarfBuzz](https://www.nuget.org/packages/Avalonia.HarfBuzz/12.2.0) | 12.2.0 | `MIT` |
| [Avalonia.Headless.XUnit](https://www.nuget.org/packages/Avalonia.Headless.XUnit/12.2.0) | 12.2.0 | `MIT` |
| [Avalonia.Headless](https://www.nuget.org/packages/Avalonia.Headless/12.2.0) | 12.2.0 | `MIT` |
| [Avalonia.Native](https://www.nuget.org/packages/Avalonia.Native/12.2.0) | 12.2.0 | `MIT` |
| [Avalonia.Remote.Protocol](https://www.nuget.org/packages/Avalonia.Remote.Protocol/12.2.0) | 12.2.0 | `MIT` |
| [Avalonia.Skia](https://www.nuget.org/packages/Avalonia.Skia/12.2.0) | 12.2.0 | `MIT` |
| [Avalonia.Themes.Fluent](https://www.nuget.org/packages/Avalonia.Themes.Fluent/12.2.0) | 12.2.0 | `MIT` |
| [Avalonia.Win32](https://www.nuget.org/packages/Avalonia.Win32/12.2.0) | 12.2.0 | `MIT` |
| [Avalonia.X11](https://www.nuget.org/packages/Avalonia.X11/12.2.0) | 12.2.0 | `MIT` |
| [Avalonia](https://www.nuget.org/packages/Avalonia/12.2.0) | 12.2.0 | `MIT` |
| [AvaloniaUI.DiagnosticsSupport](https://www.nuget.org/packages/AvaloniaUI.DiagnosticsSupport/2.2.3) | 2.2.3 | [Avalonia vendor terms](https://docs.avaloniaui.net/tools/faq#can-everybody-build-project-referencing-avaloniauidiagnosticssupport-even-without-a-license) (no NuGet license field) |
| [bodong.Avalonia.PropertyGrid](https://www.nuget.org/packages/bodong.Avalonia.PropertyGrid/12.1.1.1) | 12.1.1.1 | `MIT` |
| [bodong.PropertyModels](https://www.nuget.org/packages/bodong.PropertyModels/12.0.0) | 12.0.0 | `MIT` |
| [CommunityToolkit.Mvvm](https://www.nuget.org/packages/CommunityToolkit.Mvvm/8.4.0) | 8.4.0 | `MIT` |
| [coverlet.collector](https://www.nuget.org/packages/coverlet.collector/6.0.2) | 6.0.2 | `MIT` |
| [HarfBuzzSharp.NativeAssets.Linux](https://www.nuget.org/packages/HarfBuzzSharp.NativeAssets.Linux/8.3.1.3) | 8.3.1.3 | `MIT` |
| [HarfBuzzSharp.NativeAssets.macOS](https://www.nuget.org/packages/HarfBuzzSharp.NativeAssets.macOS/8.3.1.3) | 8.3.1.3 | `MIT` |
| [HarfBuzzSharp.NativeAssets.WebAssembly](https://www.nuget.org/packages/HarfBuzzSharp.NativeAssets.WebAssembly/8.3.1.3) | 8.3.1.3 | `MIT` |
| [HarfBuzzSharp.NativeAssets.Win32](https://www.nuget.org/packages/HarfBuzzSharp.NativeAssets.Win32/8.3.1.3) | 8.3.1.3 | `MIT` |
| [HarfBuzzSharp](https://www.nuget.org/packages/HarfBuzzSharp/8.3.1.3) | 8.3.1.3 | `MIT` |
| [HtmlAgilityPack](https://www.nuget.org/packages/HtmlAgilityPack/1.11.71) | 1.11.71 | `MIT` |
| [Humanizer.Core](https://www.nuget.org/packages/Humanizer.Core/2.14.1) | 2.14.1 | `MIT` |
| [Json.More.Net](https://www.nuget.org/packages/Json.More.Net/2.1.1) | 2.1.1 | `MIT` |
| [JsonPointer.Net](https://www.nuget.org/packages/JsonPointer.Net/5.3.1) | 5.3.1 | `MIT` |
| [JsonSchema.Net](https://www.nuget.org/packages/JsonSchema.Net/7.4.0) | 7.4.0 | `MIT` |
| [LiveChartsCore.SkiaSharpView.Avalonia](https://www.nuget.org/packages/LiveChartsCore.SkiaSharpView.Avalonia/2.2.0) | 2.2.0 | `MIT` |
| [LiveChartsCore.SkiaSharpView](https://www.nuget.org/packages/LiveChartsCore.SkiaSharpView/2.2.0) | 2.2.0 | `MIT` |
| [LiveChartsCore](https://www.nuget.org/packages/LiveChartsCore/2.2.0) | 2.2.0 | `MIT` |
| [Markdig.Signed](https://www.nuget.org/packages/Markdig.Signed/1.3.2) | 1.3.2 | `BSD-2-Clause` |
| [MicroCom.Runtime](https://www.nuget.org/packages/MicroCom.Runtime/0.11.7) | 0.11.7 | `MIT` |
| [Microsoft.ApplicationInsights](https://www.nuget.org/packages/Microsoft.ApplicationInsights/2.23.0) | 2.23.0 | `MIT` |
| [Microsoft.Bcl.AsyncInterfaces](https://www.nuget.org/packages/Microsoft.Bcl.AsyncInterfaces/11.0.0) | 11.0.0 | `MIT` |
| [Microsoft.CodeAnalysis.Analyzers](https://www.nuget.org/packages/Microsoft.CodeAnalysis.Analyzers/5.9.0) | 5.9.0 | `MIT` |
| [Microsoft.CodeAnalysis.Common](https://www.nuget.org/packages/Microsoft.CodeAnalysis.Common/5.9.0) | 5.9.0 | `MIT` |
| [Microsoft.CodeAnalysis.CSharp](https://www.nuget.org/packages/Microsoft.CodeAnalysis.CSharp/5.9.0) | 5.9.0 | `MIT` |
| [Microsoft.CodeCoverage](https://www.nuget.org/packages/Microsoft.CodeCoverage/18.12.0) | 18.12.0 | `MIT` |
| [Microsoft.Extensions.Configuration.Binder](https://www.nuget.org/packages/Microsoft.Extensions.Configuration.Binder/11.0.0) | 11.0.0 | `MIT` |
| [Microsoft.Extensions.Configuration.CommandLine](https://www.nuget.org/packages/Microsoft.Extensions.Configuration.CommandLine/11.0.0) | 11.0.0 | `MIT` |
| [Microsoft.Extensions.Configuration.EnvironmentVariables](https://www.nuget.org/packages/Microsoft.Extensions.Configuration.EnvironmentVariables/11.0.0) | 11.0.0 | `MIT` |
| [Microsoft.Extensions.Configuration.FileExtensions](https://www.nuget.org/packages/Microsoft.Extensions.Configuration.FileExtensions/11.0.0) | 11.0.0 | `MIT` |
| [Microsoft.Extensions.Configuration.Json](https://www.nuget.org/packages/Microsoft.Extensions.Configuration.Json/11.0.0) | 11.0.0 | `MIT` |
| [Microsoft.Extensions.Configuration.UserSecrets](https://www.nuget.org/packages/Microsoft.Extensions.Configuration.UserSecrets/11.0.0) | 11.0.0 | `MIT` |
| [Microsoft.Extensions.Configuration](https://www.nuget.org/packages/Microsoft.Extensions.Configuration/11.0.0) | 11.0.0 | `MIT` |
| [Microsoft.Extensions.DependencyInjection](https://www.nuget.org/packages/Microsoft.Extensions.DependencyInjection/11.0.0) | 11.0.0 | `MIT` |
| [Microsoft.Extensions.Diagnostics](https://www.nuget.org/packages/Microsoft.Extensions.Diagnostics/11.0.0) | 11.0.0 | `MIT` |
| [Microsoft.Extensions.FileProviders.Physical](https://www.nuget.org/packages/Microsoft.Extensions.FileProviders.Physical/11.0.0) | 11.0.0 | `MIT` |
| [Microsoft.Extensions.FileSystemGlobbing](https://www.nuget.org/packages/Microsoft.Extensions.FileSystemGlobbing/11.0.0) | 11.0.0 | `MIT` |
| [Microsoft.Extensions.Hosting](https://www.nuget.org/packages/Microsoft.Extensions.Hosting/11.0.0) | 11.0.0 | `MIT` |
| [Microsoft.Extensions.Logging.Configuration](https://www.nuget.org/packages/Microsoft.Extensions.Logging.Configuration/11.0.0) | 11.0.0 | `MIT` |
| [Microsoft.Extensions.Logging.Console](https://www.nuget.org/packages/Microsoft.Extensions.Logging.Console/11.0.0) | 11.0.0 | `MIT` |
| [Microsoft.Extensions.Logging.Debug](https://www.nuget.org/packages/Microsoft.Extensions.Logging.Debug/11.0.0) | 11.0.0 | `MIT` |
| [Microsoft.Extensions.Logging.EventLog](https://www.nuget.org/packages/Microsoft.Extensions.Logging.EventLog/11.0.0) | 11.0.0 | `MIT` |
| [Microsoft.Extensions.Logging.EventSource](https://www.nuget.org/packages/Microsoft.Extensions.Logging.EventSource/11.0.0) | 11.0.0 | `MIT` |
| [Microsoft.Extensions.Logging](https://www.nuget.org/packages/Microsoft.Extensions.Logging/11.0.0) | 11.0.0 | `MIT` |
| [Microsoft.Extensions.ObjectPool](https://www.nuget.org/packages/Microsoft.Extensions.ObjectPool/11.0.0) | 11.0.0 | `MIT` |
| [Microsoft.Extensions.Options.ConfigurationExtensions](https://www.nuget.org/packages/Microsoft.Extensions.Options.ConfigurationExtensions/11.0.0) | 11.0.0 | `MIT` |
| [Microsoft.IO.RecyclableMemoryStream](https://www.nuget.org/packages/Microsoft.IO.RecyclableMemoryStream/3.0.1) | 3.0.1 | `MIT` |
| [Microsoft.Management.Infrastructure.CimCmdlets](https://www.nuget.org/packages/Microsoft.Management.Infrastructure.CimCmdlets/7.7.0) | 7.7.0 | `MIT` |
| [Microsoft.Management.Infrastructure.Runtime.Unix](https://www.nuget.org/packages/Microsoft.Management.Infrastructure.Runtime.Unix/3.0.0) | 3.0.0 | `MIT` |
| [Microsoft.Management.Infrastructure.Runtime.Win](https://www.nuget.org/packages/Microsoft.Management.Infrastructure.Runtime.Win/3.0.0) | 3.0.0 | Package file `LICENSE.txt` |
| [Microsoft.Management.Infrastructure](https://www.nuget.org/packages/Microsoft.Management.Infrastructure/3.0.0) | 3.0.0 | `MIT` |
| [Microsoft.NET.Test.Sdk](https://www.nuget.org/packages/Microsoft.NET.Test.Sdk/18.12.0) | 18.12.0 | `MIT` |
| [Microsoft.PowerShell.Commands.Diagnostics](https://www.nuget.org/packages/Microsoft.PowerShell.Commands.Diagnostics/7.7.0) | 7.7.0 | `MIT` |
| [Microsoft.PowerShell.Commands.Management](https://www.nuget.org/packages/Microsoft.PowerShell.Commands.Management/7.7.0) | 7.7.0 | `MIT` |
| [Microsoft.PowerShell.Commands.Utility](https://www.nuget.org/packages/Microsoft.PowerShell.Commands.Utility/7.7.0) | 7.7.0 | `MIT` |
| [Microsoft.PowerShell.ConsoleHost](https://www.nuget.org/packages/Microsoft.PowerShell.ConsoleHost/7.7.0) | 7.7.0 | `MIT` |
| [Microsoft.PowerShell.CoreCLR.Eventing](https://www.nuget.org/packages/Microsoft.PowerShell.CoreCLR.Eventing/7.7.0) | 7.7.0 | `MIT` |
| [Microsoft.PowerShell.MarkdownRender](https://www.nuget.org/packages/Microsoft.PowerShell.MarkdownRender/7.2.1) | 7.2.1 | `MIT` |
| [Microsoft.PowerShell.Native](https://www.nuget.org/packages/Microsoft.PowerShell.Native/700.0.2) | 700.0.2 | `MIT` |
| [Microsoft.PowerShell.SDK](https://www.nuget.org/packages/Microsoft.PowerShell.SDK/7.7.0) | 7.7.0 | `MIT` |
| [Microsoft.PowerShell.Security](https://www.nuget.org/packages/Microsoft.PowerShell.Security/7.7.0) | 7.7.0 | `MIT` |
| [Microsoft.Security.Extensions](https://www.nuget.org/packages/Microsoft.Security.Extensions/1.4.0) | 1.4.0 | `MIT` |
| [Microsoft.Testing.Extensions.Telemetry](https://www.nuget.org/packages/Microsoft.Testing.Extensions.Telemetry/1.9.1) | 1.9.1 | `MIT` |
| [Microsoft.Testing.Extensions.TrxReport.Abstractions](https://www.nuget.org/packages/Microsoft.Testing.Extensions.TrxReport.Abstractions/1.9.1) | 1.9.1 | `MIT` |
| [Microsoft.Testing.Platform.MSBuild](https://www.nuget.org/packages/Microsoft.Testing.Platform.MSBuild/1.9.1) | 1.9.1 | `MIT` |
| [Microsoft.Testing.Platform](https://www.nuget.org/packages/Microsoft.Testing.Platform/1.9.1) | 1.9.1 | `MIT` |
| [Microsoft.TestPlatform.ObjectModel](https://www.nuget.org/packages/Microsoft.TestPlatform.ObjectModel/18.12.0) | 18.12.0 | `MIT` |
| [Microsoft.TestPlatform.TestHost](https://www.nuget.org/packages/Microsoft.TestPlatform.TestHost/18.12.0) | 18.12.0 | `MIT` |
| [Microsoft.Win32.Registry.AccessControl](https://www.nuget.org/packages/Microsoft.Win32.Registry.AccessControl/11.0.0) | 11.0.0 | `MIT` |
| [Microsoft.Win32.Registry](https://www.nuget.org/packages/Microsoft.Win32.Registry/5.0.0) | 5.0.0 | `MIT` |
| [Microsoft.Win32.SystemEvents](https://www.nuget.org/packages/Microsoft.Win32.SystemEvents/11.0.0) | 11.0.0 | `MIT` |
| [Microsoft.Windows.Compatibility](https://www.nuget.org/packages/Microsoft.Windows.Compatibility/11.0.0) | 11.0.0 | `MIT` |
| [Microsoft.WSMan.Management](https://www.nuget.org/packages/Microsoft.WSMan.Management/7.7.0) | 7.7.0 | `MIT` |
| [Microsoft.WSMan.Runtime](https://www.nuget.org/packages/Microsoft.WSMan.Runtime/7.7.0) | 7.7.0 | `MIT` |
| [Newtonsoft.Json](https://www.nuget.org/packages/Newtonsoft.Json/13.0.4) | 13.0.4 | `MIT` |
| [runtime.android-arm.runtime.native.System.IO.Ports](https://www.nuget.org/packages/runtime.android-arm.runtime.native.System.IO.Ports/11.0.0) | 11.0.0 | `MIT` |
| [runtime.android-arm64.runtime.native.System.IO.Ports](https://www.nuget.org/packages/runtime.android-arm64.runtime.native.System.IO.Ports/11.0.0) | 11.0.0 | `MIT` |
| [runtime.android-x64.runtime.native.System.IO.Ports](https://www.nuget.org/packages/runtime.android-x64.runtime.native.System.IO.Ports/11.0.0) | 11.0.0 | `MIT` |
| [runtime.android-x86.runtime.native.System.IO.Ports](https://www.nuget.org/packages/runtime.android-x86.runtime.native.System.IO.Ports/11.0.0) | 11.0.0 | `MIT` |
| [runtime.linux-arm.runtime.native.System.IO.Ports](https://www.nuget.org/packages/runtime.linux-arm.runtime.native.System.IO.Ports/11.0.0) | 11.0.0 | `MIT` |
| [runtime.linux-arm64.runtime.native.System.IO.Ports](https://www.nuget.org/packages/runtime.linux-arm64.runtime.native.System.IO.Ports/11.0.0) | 11.0.0 | `MIT` |
| [runtime.linux-bionic-arm64.runtime.native.System.IO.Ports](https://www.nuget.org/packages/runtime.linux-bionic-arm64.runtime.native.System.IO.Ports/11.0.0) | 11.0.0 | `MIT` |
| [runtime.linux-bionic-x64.runtime.native.System.IO.Ports](https://www.nuget.org/packages/runtime.linux-bionic-x64.runtime.native.System.IO.Ports/11.0.0) | 11.0.0 | `MIT` |
| [runtime.linux-musl-arm.runtime.native.System.IO.Ports](https://www.nuget.org/packages/runtime.linux-musl-arm.runtime.native.System.IO.Ports/11.0.0) | 11.0.0 | `MIT` |
| [runtime.linux-musl-arm64.runtime.native.System.IO.Ports](https://www.nuget.org/packages/runtime.linux-musl-arm64.runtime.native.System.IO.Ports/11.0.0) | 11.0.0 | `MIT` |
| [runtime.linux-musl-x64.runtime.native.System.IO.Ports](https://www.nuget.org/packages/runtime.linux-musl-x64.runtime.native.System.IO.Ports/11.0.0) | 11.0.0 | `MIT` |
| [runtime.linux-x64.runtime.native.System.IO.Ports](https://www.nuget.org/packages/runtime.linux-x64.runtime.native.System.IO.Ports/11.0.0) | 11.0.0 | `MIT` |
| [runtime.maccatalyst-arm64.runtime.native.System.IO.Ports](https://www.nuget.org/packages/runtime.maccatalyst-arm64.runtime.native.System.IO.Ports/11.0.0) | 11.0.0 | `MIT` |
| [runtime.maccatalyst-x64.runtime.native.System.IO.Ports](https://www.nuget.org/packages/runtime.maccatalyst-x64.runtime.native.System.IO.Ports/11.0.0) | 11.0.0 | `MIT` |
| [runtime.native.System.Data.SqlClient.sni](https://www.nuget.org/packages/runtime.native.System.Data.SqlClient.sni/4.4.0) | 4.4.0 | [Legacy license link](https://github.com/dotnet/corefx/blob/master/LICENSE.TXT) |
| [runtime.native.System.IO.Ports](https://www.nuget.org/packages/runtime.native.System.IO.Ports/11.0.0) | 11.0.0 | `MIT` |
| [runtime.osx-arm64.runtime.native.System.IO.Ports](https://www.nuget.org/packages/runtime.osx-arm64.runtime.native.System.IO.Ports/11.0.0) | 11.0.0 | `MIT` |
| [runtime.osx-x64.runtime.native.System.IO.Ports](https://www.nuget.org/packages/runtime.osx-x64.runtime.native.System.IO.Ports/11.0.0) | 11.0.0 | `MIT` |
| [runtime.win-arm64.runtime.native.System.Data.SqlClient.sni](https://www.nuget.org/packages/runtime.win-arm64.runtime.native.System.Data.SqlClient.sni/4.4.0) | 4.4.0 | [Legacy license link](http://go.microsoft.com/fwlink/?LinkId=329770) |
| [runtime.win-x64.runtime.native.System.Data.SqlClient.sni](https://www.nuget.org/packages/runtime.win-x64.runtime.native.System.Data.SqlClient.sni/4.4.0) | 4.4.0 | [Legacy license link](http://go.microsoft.com/fwlink/?LinkId=329770) |
| [runtime.win-x86.runtime.native.System.Data.SqlClient.sni](https://www.nuget.org/packages/runtime.win-x86.runtime.native.System.Data.SqlClient.sni/4.4.0) | 4.4.0 | [Legacy license link](http://go.microsoft.com/fwlink/?LinkId=329770) |
| [SkiaSharp.HarfBuzz](https://www.nuget.org/packages/SkiaSharp.HarfBuzz/2.88.9) | 2.88.9 | `MIT` |
| [SkiaSharp.NativeAssets.Linux](https://www.nuget.org/packages/SkiaSharp.NativeAssets.Linux/3.119.4) | 3.119.4 | `MIT` |
| [SkiaSharp.NativeAssets.macOS](https://www.nuget.org/packages/SkiaSharp.NativeAssets.macOS/3.119.4) | 3.119.4 | `MIT` |
| [SkiaSharp.NativeAssets.WebAssembly](https://www.nuget.org/packages/SkiaSharp.NativeAssets.WebAssembly/3.119.4) | 3.119.4 | `MIT` |
| [SkiaSharp.NativeAssets.Win32](https://www.nuget.org/packages/SkiaSharp.NativeAssets.Win32/3.119.4) | 3.119.4 | `MIT` |
| [SkiaSharp](https://www.nuget.org/packages/SkiaSharp/3.119.4) | 3.119.4 | `MIT` |
| [System.CodeDom](https://www.nuget.org/packages/System.CodeDom/11.0.0) | 11.0.0 | `MIT` |
| [System.ComponentModel.Composition.Registration](https://www.nuget.org/packages/System.ComponentModel.Composition.Registration/11.0.0) | 11.0.0 | `MIT` |
| [System.ComponentModel.Composition](https://www.nuget.org/packages/System.ComponentModel.Composition/11.0.0) | 11.0.0 | `MIT` |
| [System.Configuration.ConfigurationManager](https://www.nuget.org/packages/System.Configuration.ConfigurationManager/11.0.0) | 11.0.0 | `MIT` |
| [System.Data.Odbc](https://www.nuget.org/packages/System.Data.Odbc/11.0.0) | 11.0.0 | `MIT` |
| [System.Data.OleDb](https://www.nuget.org/packages/System.Data.OleDb/11.0.0) | 11.0.0 | `MIT` |
| [System.Data.SqlClient](https://www.nuget.org/packages/System.Data.SqlClient/4.9.1) | 4.9.1 | `MIT` |
| [System.Diagnostics.EventLog](https://www.nuget.org/packages/System.Diagnostics.EventLog/11.0.0) | 11.0.0 | `MIT` |
| [System.Diagnostics.PerformanceCounter](https://www.nuget.org/packages/System.Diagnostics.PerformanceCounter/11.0.0) | 11.0.0 | `MIT` |
| [System.DirectoryServices.AccountManagement](https://www.nuget.org/packages/System.DirectoryServices.AccountManagement/11.0.0) | 11.0.0 | `MIT` |
| [System.DirectoryServices.Protocols](https://www.nuget.org/packages/System.DirectoryServices.Protocols/11.0.0) | 11.0.0 | `MIT` |
| [System.DirectoryServices](https://www.nuget.org/packages/System.DirectoryServices/11.0.0) | 11.0.0 | `MIT` |
| [System.Drawing.Common](https://www.nuget.org/packages/System.Drawing.Common/11.0.0) | 11.0.0 | `MIT` |
| [System.IO.Packaging](https://www.nuget.org/packages/System.IO.Packaging/11.0.0) | 11.0.0 | `MIT` |
| [System.IO.Ports](https://www.nuget.org/packages/System.IO.Ports/11.0.0) | 11.0.0 | `MIT` |
| [System.Management.Automation](https://www.nuget.org/packages/System.Management.Automation/7.7.0) | 7.7.0 | `MIT` |
| [System.Management](https://www.nuget.org/packages/System.Management/11.0.0) | 11.0.0 | `MIT` |
| [System.Net.Http.WinHttpHandler](https://www.nuget.org/packages/System.Net.Http.WinHttpHandler/11.0.0) | 11.0.0 | `MIT` |
| [System.Reactive](https://www.nuget.org/packages/System.Reactive/5.0.0) | 5.0.0 | `MIT` |
| [System.Reflection.Context](https://www.nuget.org/packages/System.Reflection.Context/11.0.0) | 11.0.0 | `MIT` |
| [System.Runtime.Caching](https://www.nuget.org/packages/System.Runtime.Caching/11.0.0) | 11.0.0 | `MIT` |
| [System.Security.Cryptography.Pkcs](https://www.nuget.org/packages/System.Security.Cryptography.Pkcs/11.0.0) | 11.0.0 | `MIT` |
| [System.Security.Cryptography.ProtectedData](https://www.nuget.org/packages/System.Security.Cryptography.ProtectedData/11.0.0) | 11.0.0 | `MIT` |
| [System.Security.Cryptography.Xml](https://www.nuget.org/packages/System.Security.Cryptography.Xml/11.0.0) | 11.0.0 | `MIT` |
| [System.Security.Permissions](https://www.nuget.org/packages/System.Security.Permissions/11.0.0) | 11.0.0 | `MIT` |
| [System.ServiceModel.Http](https://www.nuget.org/packages/System.ServiceModel.Http/10.0.652802) | 10.0.652802 | `MIT` |
| [System.ServiceModel.NetFramingBase](https://www.nuget.org/packages/System.ServiceModel.NetFramingBase/10.0.652802) | 10.0.652802 | `MIT` |
| [System.ServiceModel.NetTcp](https://www.nuget.org/packages/System.ServiceModel.NetTcp/10.0.652802) | 10.0.652802 | `MIT` |
| [System.ServiceModel.Primitives](https://www.nuget.org/packages/System.ServiceModel.Primitives/10.0.652802) | 10.0.652802 | `MIT` |
| [System.ServiceModel.Syndication](https://www.nuget.org/packages/System.ServiceModel.Syndication/11.0.0) | 11.0.0 | `MIT` |
| [System.ServiceProcess.ServiceController](https://www.nuget.org/packages/System.ServiceProcess.ServiceController/11.0.0) | 11.0.0 | `MIT` |
| [System.Speech](https://www.nuget.org/packages/System.Speech/11.0.0) | 11.0.0 | `MIT` |
| [System.Web.Services.Description](https://www.nuget.org/packages/System.Web.Services.Description/8.1.2) | 8.1.2 | `MIT` |
| [System.Windows.Extensions](https://www.nuget.org/packages/System.Windows.Extensions/11.0.0) | 11.0.0 | `MIT` |
| [Tmds.DBus.Protocol](https://www.nuget.org/packages/Tmds.DBus.Protocol/0.94.1) | 0.94.1 | `MIT` |
| [xunit.analyzers](https://www.nuget.org/packages/xunit.analyzers/1.27.0) | 1.27.0 | `Apache-2.0` |
| [xunit.runner.visualstudio](https://www.nuget.org/packages/xunit.runner.visualstudio/3.1.5) | 3.1.5 | `Apache-2.0` |
| [xunit.v3.assert](https://www.nuget.org/packages/xunit.v3.assert/3.2.2) | 3.2.2 | `Apache-2.0` |
| [xunit.v3.common](https://www.nuget.org/packages/xunit.v3.common/3.2.2) | 3.2.2 | `Apache-2.0` |
| [xunit.v3.core.mtp-v1](https://www.nuget.org/packages/xunit.v3.core.mtp-v1/3.2.2) | 3.2.2 | `Apache-2.0` |
| [xunit.v3.extensibility.core](https://www.nuget.org/packages/xunit.v3.extensibility.core/3.2.2) | 3.2.2 | `Apache-2.0` |
| [xunit.v3.mtp-v1](https://www.nuget.org/packages/xunit.v3.mtp-v1/3.2.2) | 3.2.2 | `Apache-2.0` |
| [xunit.v3.runner.common](https://www.nuget.org/packages/xunit.v3.runner.common/3.2.2) | 3.2.2 | `Apache-2.0` |
| [xunit.v3.runner.inproc.console](https://www.nuget.org/packages/xunit.v3.runner.inproc.console/3.2.2) | 3.2.2 | `Apache-2.0` |
| [xunit.v3](https://www.nuget.org/packages/xunit.v3/3.2.2) | 3.2.2 | `Apache-2.0` |

## Avalonia template notice

```text
MIT License

Copyright (c) 2023 .NET Foundation and Contributors All Rights Reserved

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```
