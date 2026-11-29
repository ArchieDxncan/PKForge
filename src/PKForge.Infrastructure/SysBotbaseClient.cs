using System.Buffers.Binary;
using System.Globalization;
using System.Net.Sockets;
using System.Text;

namespace PKForge.Infrastructure;

/// <summary>
/// Reads Pokémon HOME's boxes from a Switch running sys-botbase (Atmosphère, Wi-Fi, port 6000).
/// Read only: it sends nothing but sys-botbase's version, title, game-version, heap-base and
/// peek-absolute commands, never a write or an input. The protocol is plain text: a command
/// ends in "\r\n", every answer ends in "\n", and bytes come back as hex.
/// <para>
/// Where HOME keeps its boxes moves with each HOME update, so the box start is looked up per
/// HOME version (<see cref="HomeOffsets"/>); a version not in the table is refused with a plain
/// message instead of reading the wrong memory. Commands and offsets follow HOME-Live-Plugin
/// (GPL-3.0) and SysBot.NET's command set; the client itself is PKForge's own.
/// </para>
/// </summary>
public sealed class SysBotbaseClient : IAsyncDisposable
{
    public const int DefaultPort = 6000;

    /// <summary>The oldest sys-botbase HOME-Live-Plugin accepts.</summary>
    public const decimal MinimumBotbase = 2.4m;

    private readonly TcpClient _tcp = new() { NoDelay = true };
    private NetworkStream? _stream;
    private ulong _boxStart;

    public string HomeVersion { get; private set; } = "";

    /// <summary>Connects and checks the console: sys-botbase new enough, HOME running, a known HOME version.</summary>
    public async Task ConnectAsync(string host, int port = DefaultPort, CancellationToken cancellationToken = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            await _tcp.ConnectAsync(host, port, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is SocketException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new IOException($"No answer from {host}:{port}. Is the Switch on the same Wi-Fi, with sys-botbase running?", error);
        }
        _stream = _tcp.GetStream();

        var botbase = await CommandAsync("getVersion", cancellationToken).ConfigureAwait(false);
        if (!decimal.TryParse(botbase, NumberStyles.Number, CultureInfo.InvariantCulture, out var version) || version < MinimumBotbase)
            throw new InvalidOperationException($"sys-botbase {botbase} is too old: {MinimumBotbase} or newer is needed.");

        var title = await CommandAsync("getTitleID", cancellationToken).ConfigureAwait(false);
        if (!string.Equals(title, HomeOffsets.TitleId, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Pokémon HOME is not open on the Switch. Open it, tap the screen once, and try again.");

        HomeVersion = await CommandAsync("game version", cancellationToken).ConfigureAwait(false);
        if (HomeOffsets.BoxStartFor(HomeVersion) is not { } boxOffset)
            throw new NotSupportedException($"HOME {HomeVersion} is not supported yet (known: {string.Join(", ", HomeOffsets.Known)}).");

        var heap = await ReadHexAsync("getHeapBase", sizeof(ulong), cancellationToken).ConfigureAwait(false);
        _boxStart = BinaryPrimitives.ReadUInt64BigEndian(heap) + boxOffset;
    }

    /// <summary>One HOME box: 30 slots of <see cref="HomeOffsets.SlotSize"/> bytes, empty slots included.</summary>
    public Task<byte[]> ReadBoxAsync(int box, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(box);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(box, HomeOffsets.BoxCount);
        if (_boxStart == 0) throw new InvalidOperationException("Not connected.");
        var size = HomeOffsets.SlotSize * HomeOffsets.SlotsPerBox;
        var address = _boxStart + (ulong)(size * box);
        return ReadHexAsync($"peekAbsolute 0x{address:X16} {size}", size, cancellationToken);
    }

    private async Task<string> CommandAsync(string command, CancellationToken cancellationToken) =>
        Encoding.ASCII.GetString(await SendAsync(command, cancellationToken).ConfigureAwait(false)).Trim('\0', '\r', '\n', ' ');

    private async Task<byte[]> ReadHexAsync(string command, int length, CancellationToken cancellationToken)
    {
        var answer = await SendAsync(command, cancellationToken).ConfigureAwait(false);
        var hex = Encoding.ASCII.GetString(answer).Trim('\0', '\r', '\n', ' ');
        if (hex.Length != length * 2)
            throw new IOException($"The Switch answered {hex.Length / 2} bytes instead of {length}.");
        return Convert.FromHexString(hex);
    }

    /// <summary>Sends one command and reads its answer up to the "\n" that ends it.</summary>
    private async Task<byte[]> SendAsync(string command, CancellationToken cancellationToken)
    {
        var stream = _stream ?? throw new InvalidOperationException("Not connected.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        await stream.WriteAsync(Encoding.ASCII.GetBytes(command + "\r\n"), timeout.Token).ConfigureAwait(false);
        using var answer = new MemoryStream();
        var buffer = new byte[16384];
        while (true)
        {
            var read = await stream.ReadAsync(buffer, timeout.Token).ConfigureAwait(false);
            if (read == 0) throw new IOException("The Switch closed the connection.");
            var newline = Array.IndexOf(buffer, (byte)'\n', 0, read);
            answer.Write(buffer, 0, newline >= 0 ? newline : read);
            if (newline >= 0) return answer.ToArray();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_stream is not null) await _stream.DisposeAsync().ConfigureAwait(false);
        _tcp.Dispose();
    }
}

/// <summary>Where Pokémon HOME keeps its boxes, per HOME version (from HOME-Live-Plugin's research).</summary>
public static class HomeOffsets
{
    public const string TitleId = "010015F008C54000";
    public const int SlotSize = 0x330;
    public const int SlotsPerBox = 30;
    public const int BoxCount = 300;

    /// <summary>Box 1's offset from the heap base, by HOME version. A new HOME version needs its entry.</summary>
    private static readonly Dictionary<string, ulong> BoxStart = new(StringComparer.Ordinal)
    {
        ["4.1.0"] = 0x715FC0,
    };

    public static IEnumerable<string> Known => BoxStart.Keys;

    public static ulong? BoxStartFor(string homeVersion) => BoxStart.TryGetValue(homeVersion, out var offset) ? offset : null;
}
