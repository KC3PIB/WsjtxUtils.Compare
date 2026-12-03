using System.Text.Json;
using WsjtxUtils.Compare.Common;
using static WsjtxUtils.Compare.ConsoleApp.TerminalDashboard;

namespace WsjtxUtils.Compare.ConsoleApp;

internal sealed record SessionListItem(string Directory, string Title, DateTimeOffset? StartedAt, bool ReportReady,
    string? ReceiverA, string? ReceiverB)
{
    public string LocalStart => StartedAt is { } at ? at.ToLocalTime().ToString("yyyy-MM-dd HH:mm") : "Start unavailable";
    public string ReportState => ReportReady ? "Report ready" : "Journal only";
    public string RowText => $"{LocalStart}  ·  {ReportState}  ·  {DisplayText(Title)}";

    public static async Task<SessionListItem[]> ReadDirectoryAsync(string path, CancellationToken cancellationToken)
    {
        if (!System.IO.Directory.Exists(path))
            return [];

        List<SessionListItem> sessions = [];
        foreach (var directory in System.IO.Directory.EnumerateDirectories(path))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var journal = Path.Combine(directory, SessionJournal.FileName);
            if (!File.Exists(journal))
                continue;

            var title = Path.GetFileName(directory);
            DateTimeOffset? started = null;
            string? receiverA = null;
            string? receiverB = null;
            try
            {
                var stream = new FileStream(journal, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
                    4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
                using var reader = new StreamReader(stream);
                var header = await SessionJournal.ReadHeaderAsync(reader, cancellationToken).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(header.Settings.SessionLabel))
                    title = header.Settings.SessionLabel;
                started = header.StartedAt;
                receiverA = header.Settings.ReceiverA.DisplayName;
                receiverB = header.Settings.ReceiverB.DisplayName;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            {
                // Keep a recoverable or unreadable session visible under its directory name.
            }

            sessions.Add(new SessionListItem(directory, title, started, File.Exists(Path.Combine(directory, SessionReport.FileName)),
                receiverA, receiverB));
        }
        return sessions.OrderByDescending(item => item.StartedAt).ThenByDescending(item => item.Directory, StringComparer.Ordinal).ToArray();
    }
}
