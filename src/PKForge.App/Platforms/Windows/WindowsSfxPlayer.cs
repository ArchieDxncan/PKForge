using PKForge.App.Services;
using Windows.Media.Audio;
using Windows.Media.Render;
using Windows.Storage;

namespace PKForge.App.Platforms.Windows;

/// <summary>
/// Sound effects on Windows' AudioGraph at its lowest latency: each sound is a file node opened
/// once and kept, mixed into one output, so several play together and a repeat starts at once.
/// Everything runs one step at a time on a background queue; a failure turns the sounds off
/// quietly rather than disturb the screen.
/// </summary>
public sealed class WindowsSfxPlayer : ISfxPlayer
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, AudioFileInputNode> _nodes = new(StringComparer.OrdinalIgnoreCase);
    private AudioGraph? _graph;
    private AudioDeviceOutputNode? _output;
    private bool _failed;

    public void Preload(string path) => _ = RunAsync(() => NodeAsync(path));

    public void Play(string path, float volume) => _ = RunAsync(async () =>
    {
        if (await NodeAsync(path) is not { } node) return;
        node.OutgoingGain = volume;
        node.Reset();
        node.Start();
    });

    public void Unload() => _ = RunAsync(() =>
    {
        foreach (var node in _nodes.Values)
        {
            node.Stop();
            node.Dispose();
        }
        _nodes.Clear();
        return Task.CompletedTask;
    });

    private async Task RunAsync(Func<Task> step)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try { await step().ConfigureAwait(false); }
        catch (Exception error) { AppLog.Warn("sfx", $"Windows sound: {error.Message}"); }
        finally { _gate.Release(); }
    }

    private async Task<AudioFileInputNode?> NodeAsync(string path)
    {
        if (_nodes.TryGetValue(path, out var known)) return known;
        if (!await EnsureGraphAsync() || _graph is null || _output is null) return null;
        var file = await StorageFile.GetFileFromPathAsync(path);
        var created = await _graph.CreateFileInputNodeAsync(file);
        if (created.Status != AudioFileNodeCreationStatus.Success)
        {
            AppLog.Warn("sfx", $"{Path.GetFileName(path)} could not be opened ({created.Status}).");
            return null;
        }
        var node = created.FileInputNode;
        node.Stop();
        node.AddOutgoingConnection(_output);
        _nodes[path] = node;
        return node;
    }

    private async Task<bool> EnsureGraphAsync()
    {
        if (_graph is not null) return true;
        if (_failed) return false;
        var settings = new AudioGraphSettings(AudioRenderCategory.GameEffects)
        {
            QuantumSizeSelectionMode = QuantumSizeSelectionMode.LowestLatency,
        };
        var graph = await AudioGraph.CreateAsync(settings);
        if (graph.Status != AudioGraphCreationStatus.Success)
        {
            _failed = true;
            AppLog.Warn("sfx", $"No sound output ({graph.Status}).");
            return false;
        }
        var output = await graph.Graph.CreateDeviceOutputNodeAsync();
        if (output.Status != AudioDeviceNodeCreationStatus.Success)
        {
            _failed = true;
            graph.Graph.Dispose();
            AppLog.Warn("sfx", $"No sound device ({output.Status}).");
            return false;
        }
        _graph = graph.Graph;
        _output = output.DeviceOutputNode;
        _graph.Start();
        return true;
    }
}
