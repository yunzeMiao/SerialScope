# Terminal dependencies

The build embeds the xterm scripts and styles and copies the three Windows x64 WebView2 libraries next to the executable. The end user also needs the WebView2 Runtime for interactive terminals.

| Package | Version | Files |
| --- | --- | --- |
| [Microsoft.Web.WebView2](https://www.nuget.org/packages/Microsoft.Web.WebView2/1.0.4402.50) | 1.0.4402.50 | Core and Wpf for .NET Framework, x64 WebView2Loader |
| [@xterm/xterm](https://www.npmjs.com/package/@xterm/xterm/v/6.0.0) | 6.0.0 | xterm.js and xterm.css |
| [@xterm/addon-fit](https://www.npmjs.com/package/@xterm/addon-fit/v/0.11.0) | 0.11.0 | addon-fit.js |
| [@xterm/addon-search](https://www.npmjs.com/package/@xterm/addon-search/v/0.16.0) | 0.16.0 | addon-search.js |

See [third-party notices](../THIRD-PARTY-NOTICES.txt) for license texts.
