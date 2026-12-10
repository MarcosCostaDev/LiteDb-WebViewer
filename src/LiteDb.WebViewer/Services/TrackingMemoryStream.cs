namespace LiteDb.WebViewer.Services;

/// <summary>
/// A <see cref="MemoryStream"/> that remembers whether anything was written to it.
/// Used as the LiteDB data/log stream so the studio knows when the database changed.
/// </summary>
public sealed class TrackingMemoryStream : MemoryStream
{
    private int _suspended;

    /// <summary>Initializes an empty stream.</summary>
    public TrackingMemoryStream()
    {
    }

    /// <summary>Initializes a stream with a copy of <paramref name="content"/>, positioned at 0.</summary>
    /// <param name="content">Initial bytes.</param>
    public TrackingMemoryStream(byte[] content)
        : base(content.Length)
    {
        base.Write(content, 0, content.Length);
        Position = 0;
    }

    /// <summary>Gets whether a write happened since the last <see cref="ResetChanged"/>.</summary>
    public bool Changed { get; private set; }

    /// <summary>Clears <see cref="Changed"/>.</summary>
    public void ResetChanged() => Changed = false;

    /// <summary>Stops tracking until the returned scope is disposed (for housekeeping writes such as checkpoints).</summary>
    /// <returns>A scope that resumes tracking.</returns>
    public IDisposable SuspendTracking()
    {
        _suspended++;
        return new Resume(this);
    }

    private void Mark()
    {
        if (_suspended == 0) Changed = true;
    }

    /// <inheritdoc />
    public override void Write(byte[] buffer, int offset, int count)
    {
        base.Write(buffer, offset, count);
        Mark();
    }

    /// <inheritdoc />
    public override void Write(ReadOnlySpan<byte> buffer)
    {
        base.Write(buffer);
        Mark();
    }

    /// <inheritdoc />
    public override void WriteByte(byte value)
    {
        base.WriteByte(value);
        Mark();
    }

    /// <inheritdoc />
    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        Mark();
        return base.WriteAsync(buffer, offset, count, cancellationToken);
    }

    /// <inheritdoc />
    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        Mark();
        return base.WriteAsync(buffer, cancellationToken);
    }

    /// <inheritdoc />
    public override void SetLength(long value)
    {
        if (value != Length) Mark();
        base.SetLength(value);
    }

    private sealed class Resume(TrackingMemoryStream owner) : IDisposable
    {
        private bool _done;

        public void Dispose()
        {
            if (_done) return;
            _done = true;
            owner._suspended--;
        }
    }
}
