# Contributing to WsjtxUtils.Compare

Search [open issues](https://github.com/KC3PIB/WsjtxUtils.Compare/issues) before reporting a bug or proposing a change. Include the Compare and WSJT-X versions, your operating system and CPU, and whether you were using the TUI, the command line, or a generated report. See the [security policy](SECURITY.md) to report a vulnerability privately.

## Build and test

Use a stable .NET 10 SDK. From the repository root, run:

```sh
dotnet build WsjtxUtils.Compare.sln -c Release -warnaserror
dotnet test WsjtxUtils.Compare.sln -c Release -warnaserror
```

For changes to the HTML report, also run the browser checks with Node.js 26:

```sh
cd tests/report
npm ci --ignore-scripts
npm run format
npx playwright install chromium
npm test
```

Use a deterministic fixture for analysis changes and loopback UDP for capture changes. If you tested with live WSJT-X clients, note the version, mode, and setup in the pull request. For TUI or report changes, include a screenshot with example data when it helps explain the change.

## Submit a pull request

Branch from `development` and target it with your pull request. Describe the change, link any related issue, and list what you verified. Keep feedback focused on the work and treat other contributors respectfully.

Before sharing logs, screenshots, journals, or reports, remove any IP addresses, local paths, callsigns, grids, or notes that you or other operators want to keep private. Use synthetic or redacted fixtures where possible.

By submitting a contribution, you agree that it is distributed under the project's [MIT license](LICENSE).
