namespace WsjtxUtils.Compare.ConsoleApp;

internal static class ConsoleHelp
{
    public const string CommandLine = """
        WsjtxUtils.Compare compares two WSJT-X receive setups.

          WsjtxUtils.Compare.Console tui [--key=value ...]
          WsjtxUtils.Compare.Console [--key=value ...]
          WsjtxUtils.Compare.Console check [--key=value ...]
          WsjtxUtils.Compare.Console report <session-directory> [--key=value ...]
          WsjtxUtils.Compare.Console compare <output.html> <session-directory> <session-directory> [...]

        First capture
          Run tui, choose Detect, and assign a distinct WSJT-X client ID to A and B.
          Configure both WSJT-X instances to send UDP to the same listener IP and port.
          Keep Monitor on, Enable Tx off, and tune both instances alike.
          Use F4 for help in the TUI. Use Stop & report to finish.

        Unattended capture
          Set the client IDs in config.json or pass --ReceiverA:Id=... and --ReceiverB:Id=...
          check tests the UDP listener and output folder before collecting data.
          --CaptureDuration=02:00:00 stops after two hours and generates the HTML and CSV.
          Without a duration, Ctrl+C stops capture and writes the report.
          A second Ctrl+C cancels report generation. The journal can be replayed later.

        Saved sessions
          report rebuilds report.html and receptions-v1.csv from observations.jsonl.
          Overrides: --SignalFrequencyToleranceHz, --PairingWindowSeconds,
          --DecodeTimeToleranceSeconds, --IncludeLowConfidence, --StationGrid, --ComparisonNotes.
          compare builds a separate HTML report from two or more sessions.

        Guide: https://github.com/KC3PIB/WsjtxUtils.Compare#readme
        """;

    public const string Dashboard = """
        CONNECT TWO RECEIVERS

        In each WSJT-X instance, open Settings, then Reporting. Set the UDP server to the IP and port shown in Setup. On the same computer, use 127.0.0.1. On a LAN, use the capture computer's LAN address.

        Give the instances different UDP IDs. Choose Detect, select an ID, and choose Use for A or Use for B. For each receiver, enter a short label describing its setup. Keep Monitor on, Enable Tx off, and match the dial frequency and mode.

        CAPTURE

        Duration is optional. Enter 02:00:00 for two hours or leave it blank to stop manually. Save profile to keep these settings. Live shows whether both receivers are comparable, elapsed comparable time, gaps after reception first became comparable, and the last journal write. Live also shows received, accepted, rejected, and conflicting UDP packets. Fresh traffic with no recent decodes can be a quiet band. Stale traffic means packets have stopped arriving.

        Choose Stop & report. After a timed stop or a manual stop, Compare drains accepted packets and writes the HTML report and analysis CSV.

        REVIEW

        Open Sessions and select a capture. Open report shows the results. Rebuild recreates the report from its journal, including after an interrupted capture.

        For a baseline, feed both instances the same audio. In later runs, record what changed and consider swapping the items under test between receiver chains.

        F1 Setup · F2 Live · F3 Sessions · F4 Help · Esc Quit
        """;
}
