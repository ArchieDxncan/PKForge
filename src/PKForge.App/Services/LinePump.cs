using System.Threading.Channels;

namespace PKForge.App.Services;

/// <summary>
/// A program's output lines, taken off its pipe at once and handled on a worker of their own. pokeldn and ldnd write
/// many lines a second while a Switch is linked; handling each one on the pipe's reader (a log write, the screen)
/// let the pipe fill, and a program blocked on a full pipe stops answering the Switch. Lines are handled in order.
/// </summary>
internal sealed class LinePump
{
    private readonly Channel<string> _lines = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true });

    public LinePump(string area, Action<string> handle) =>
        Drained = Task.Run(async () =>
        {
            await foreach (var line in _lines.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                try { handle(line); }
                catch (Exception error)
                {
                    // One line that can't be shown never stops the rest.
                    AppLog.Error(area, "A line could not be handled", error);
                }
            }
        });

    /// <summary>Ends once every line added before <see cref="Complete"/> has been handled.</summary>
    public Task Drained { get; }

    public void Add(string? line)
    {
        if (line is not null) _lines.Writer.TryWrite(line);
    }

    public void Complete() => _lines.Writer.TryComplete();
}
