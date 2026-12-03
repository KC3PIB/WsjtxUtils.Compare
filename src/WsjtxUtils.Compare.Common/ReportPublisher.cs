namespace WsjtxUtils.Compare.Common;

internal static class ReportPublisher
{
    public static async Task PublishAsync(string directory, string[] names, Func<string, Task> writeFilesAsync,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var stagedPath = Path.Combine(directory, $".report-{Guid.NewGuid():N}");
        var backupPath = Path.Combine(stagedPath, "previous");
        Directory.CreateDirectory(backupPath);
        var preserveBackups = false;
        try
        {
            await writeFilesAsync(stagedPath).ConfigureAwait(false);
            foreach (var name in names)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var existing = Path.Combine(directory, name);
                if (File.Exists(existing))
                    await BackUpAsync(existing, Path.Combine(backupPath, name), cancellationToken).ConfigureAwait(false);
            }
            cancellationToken.ThrowIfCancellationRequested();

            // Finish or undo the short sequence of same-filesystem renames once it begins.
            var published = 0;
            try
            {
                for (; published < names.Length; published++)
                    File.Move(Path.Combine(stagedPath, names[published]), Path.Combine(directory, names[published]), overwrite: true);
            }
            catch (Exception publishError) when (publishError is IOException or UnauthorizedAccessException)
            {
                var rollbackErrors = new List<Exception>();
                for (var index = published - 1; index >= 0; index--)
                {
                    var destination = Path.Combine(directory, names[index]);
                    var backup = Path.Combine(backupPath, names[index]);
                    try
                    {
                        if (File.Exists(backup))
                            File.Move(backup, destination, overwrite: true);
                        else
                            File.Delete(destination);
                    }
                    catch (Exception rollbackError) when (rollbackError is IOException or UnauthorizedAccessException)
                    {
                        rollbackErrors.Add(rollbackError);
                    }
                }
                if (rollbackErrors.Count > 0)
                {
                    preserveBackups = true;
                    rollbackErrors.Insert(0, publishError);
                    throw new IOException($"Report rollback could not finish. Previous exports are available in {backupPath}.",
                        new AggregateException(rollbackErrors));
                }
                throw;
            }
        }
        finally
        {
            if (!preserveBackups)
                Directory.Delete(stagedPath, recursive: true);
        }
    }

    private static async Task BackUpAsync(string existing, string backup, CancellationToken cancellationToken)
    {
        const FileOptions options = FileOptions.Asynchronous | FileOptions.SequentialScan;
        var source = new FileStream(existing, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, options);
        await using (source.ConfigureAwait(false))
        {
            var destination = new FileStream(backup, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, options);
            await using (destination.ConfigureAwait(false))
                await source.CopyToAsync(destination, cancellationToken).ConfigureAwait(false);
        }
    }
}
