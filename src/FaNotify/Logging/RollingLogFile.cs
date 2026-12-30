using System.Text;

namespace FaNotify.Logging;

internal sealed class RollingLogFile : IDisposable
{
    private static readonly byte[] NewLine = Encoding.UTF8.GetBytes(Environment.NewLine);
    private readonly string path;
    private FileStream file;
    private int nextPartNumber = 2;
    private (string Path, byte[] Notice) nextPart;
    private IOException? rotationFailure;

    public RollingLogFile(string path)
    {
        this.path = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(this.path)!);
        nextPart = DescribePart(nextPartNumber);
        file = OpenFile(this.path);
    }

    public void Dispose() => file.Dispose();

    public void Write(string entry, long maxFileSizeBytes)
    {
        if (rotationFailure is not null)
        {
            throw new IOException("The log file writer cannot continue after a failed rotation.", rotationFailure);
        }

        if (maxFileSizeBytes <= 0)
        {
            throw new InvalidOperationException("The log file size limit must be positive.");
        }

        ReadOnlySpan<byte> bytes = Encoding.UTF8.GetBytes(entry);
        var available = AvailableBytes(maxFileSizeBytes);
        if (bytes.Length > available && file.Position > 0)
        {
            Rotate([], maxFileSizeBytes);
            available = AvailableBytes(maxFileSizeBytes);
        }

        while (bytes.Length > available)
        {
            var split = (int)Math.Max(0, available);
            // Back up to a UTF-8 character boundary before splitting an oversized entry.
            while (split > 0 && (bytes[split] & 0xC0) == 0x80)
            {
                split--;
            }

            if (split == 0)
            {
                throw new InvalidOperationException("The log file size limit cannot fit the next UTF-8 character and continuation line.");
            }

            Rotate(bytes[..split], maxFileSizeBytes);
            bytes = bytes[split..];
            available = AvailableBytes(maxFileSizeBytes);
        }

        file.Write(bytes);
        file.Write(NewLine);
        file.Flush();
    }

    private static FileStream OpenFile(string path) => new(path, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite);

    private (string Path, byte[] Notice) DescribePart(int number)
    {
        var extension = Path.GetExtension(path);
        var next = $"{path[..^extension.Length]}.part-{number:D4}{extension}";
        return (next, Encoding.UTF8.GetBytes($"Log continues in {Path.GetFileName(next)}.{Environment.NewLine}"));
    }

    private long AvailableBytes(long maxFileSizeBytes) =>
        Math.Max(0, maxFileSizeBytes - file.Position) - nextPart.Notice.Length - NewLine.Length;

    private void Rotate(ReadOnlySpan<byte> fragment, long maxFileSizeBytes)
    {
        if (maxFileSizeBytes - file.Position < nextPart.Notice.Length)
        {
            throw new InvalidOperationException("The log file size limit cannot fit a continuation line in the current part.");
        }

        var followingPart = DescribePart(nextPartNumber + 1);
        // If creation fails (for example, on a name collision), the current part is untouched.
        var nextFile = OpenFile(nextPart.Path);
        try
        {
            if (!fragment.IsEmpty)
            {
                file.Write(fragment);
                file.Write(NewLine);
            }

            file.Write(nextPart.Notice);
            file.Dispose();
        }
        catch (Exception exception)
        {
            // The marker may already be visible. Keep its target and stop rather than risk a second marker.
            List<Exception> failures = [exception];
            CloseAfterFailure(file, failures);
            CloseAfterFailure(nextFile, failures);
            rotationFailure = new IOException(
                $"Could not finish log file '{file.Name}' while rotating to '{nextPart.Path}'.",
                failures.Count == 1 ? exception : new AggregateException(failures));
            throw rotationFailure;
        }

        file = nextFile;
        nextPartNumber++;
        nextPart = followingPart;
    }

    private static void CloseAfterFailure(FileStream stream, List<Exception> failures)
    {
        try
        {
            stream.Dispose();
        }
        catch (Exception exception)
        {
            failures.Add(exception);
        }
    }
}
