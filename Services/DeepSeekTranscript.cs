using System.Buffers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using AgentsWinBar.Helpers;
using AgentsWinBar.Models;
using AgentsWinBar.Services.Native.Cost;
using Microsoft.Win32.SafeHandles;

namespace AgentsWinBar.Services;

/// <summary>
/// The requests of one route in a Claude Code transcript. Transcripts grow at their end, so a read goes on where the last one stopped. A file
/// that shrank, was replaced or ends within a line is read from its start again.
/// </summary>
internal sealed class DeepSeekTranscript(DeepSeekRoute route)
{
    private const int BlockBytes = 64 * 1024, TailBytes = 256;
    private readonly byte[] _model = Encoding.UTF8.GetBytes(ModelOf(route));
    private long _length = -1;
    private DateTime _modified;
    // Where the next read goes on, and the bytes before it by which it knows the file again
    private long _offset;
    private CostKey _tail;

    internal static string ModelOf(DeepSeekRoute route) =>
        route == DeepSeekRoute.TokenHarbor ? "deepseek-v4.1-flash:free" : "deepseek/deepseek-v4.1-flash-1214";

    internal string Path { get; set; } = string.Empty;
    internal DeepSeekRoute Route => route;
    /// <summary>By a hash of the message's id.</summary>
    internal Dictionary<long, DeepSeekRequest> Rows { get; } = [];
    /// <summary>A line of the route could not be read.</summary>
    internal bool Partial { get; private set; }
    /// <summary>How much was read since <see cref="Write"/>.</summary>
    internal long Unsaved { get; private set; }

    /// <summary>What is known of a transcript, as <see cref="Read"/> takes it.</summary>
    internal void Write(BinaryWriter to)
    {
        to.Write((int)route);
        to.Write(_length);
        to.Write(_modified.Ticks);
        to.Write(_offset);
        to.Write(_tail.First);
        to.Write(_tail.Second);
        to.Write(Partial);
        to.Write(Rows.Count);
        to.Write(MemoryMarshal.AsBytes(Rows.ToArray().AsSpan()));
        Unsaved = 0;
    }

    internal static DeepSeekTranscript Read(BinaryReader from)
    {
        var file = new DeepSeekTranscript((DeepSeekRoute)from.ReadInt32())
        {
            _length = from.ReadInt64(),
            _modified = new(from.ReadInt64(), DateTimeKind.Utc),
            _offset = from.ReadInt64(),
            _tail = new(from.ReadInt64(), from.ReadInt64()),
            Partial = from.ReadBoolean()
        };
        var rows = new KeyValuePair<long, DeepSeekRequest>[from.ReadInt32()];
        from.BaseStream.ReadExactly(MemoryMarshal.AsBytes(rows.AsSpan()));
        file.Rows.EnsureCapacity(rows.Length);
        foreach (var row in rows) file.Rows.Add(row.Key, row.Value);
        return file;
    }

    /// <summary>False when nothing was written since the last read.</summary>
    internal bool Refresh(CancellationToken ct)
    {
        var info = new FileInfo(Path);
        if (_length == info.Length && _modified == info.LastWriteTimeUtc) return false;
        using var file = File.OpenHandle(Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var buffer = ArrayPool<byte>.Shared.Rent(BlockBytes);
        try
        {
            var fresh = info.Length <= _length || _offset == 0 || Tail(file, buffer) != _tail;
            if (fresh)
            {
                Rows.Clear();
                Partial = false;
                _offset = 0;
            }
            var kept = 0;
            int read;
            while ((read = RandomAccess.Read(file, buffer.AsSpan(kept), _offset + kept)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                var text = buffer.AsMemory(0, kept + read);
                var whole = text.Span.LastIndexOf((byte)'\n') + 1;
                AddLines(text[..whole]);
                text[whole..].CopyTo(buffer);
                kept = text.Length - whole;
                Unsaved += read;
                _offset += whole;
                if (kept < buffer.Length) continue;
                var larger = ArrayPool<byte>.Shared.Rent(buffer.Length * 2);
                buffer.CopyTo(larger, 0);
                ArrayPool<byte>.Shared.Return(buffer);
                buffer = larger;
            }
            AddLines(buffer.AsMemory(0, kept));
            if (fresh) Rows.TrimExcess();
            _tail = Tail(file, buffer);
            if (kept > 0) _offset = 0;
            (_length, _modified) = (info.Length, info.LastWriteTimeUtc);
            return true;
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    private CostKey Tail(SafeFileHandle file, byte[] buffer)
    {
        var start = Math.Max(0, _offset - TailBytes);
        return CostKey.Hash(buffer.AsSpan(0, RandomAccess.Read(file, buffer.AsSpan(0, (int)(_offset - start)), start)));
    }

    private void AddLines(ReadOnlyMemory<byte> text)
    {
        // Only a few lines are of the route: look for the model, then for the ends of its line
        for (int at; (at = text.Span.IndexOf(_model)) >= 0;)
        {
            var start = text.Span[..at].LastIndexOf((byte)'\n') + 1;
            var length = text.Span[at..].IndexOf((byte)'\n');
            var end = length < 0 ? text.Length : at + length;
            var line = text[start..end];
            text = text[Math.Min(end + 1, text.Length)..];
            if (line.Span.StartsWith("\uFEFF"u8)) line = line[3..];
            try { Add(line); }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException) { Partial = true; }
        }
    }

    private void Add(ReadOnlyMemory<byte> line)
    {
        using var doc = JsonDocument.Parse(line);
        var root = doc.RootElement;
        if (!root.TryGetProperty("type", out var type) || !type.ValueEquals("assistant") ||
            !root.TryGetProperty("message", out var msg) || !msg.TryGetProperty("model", out var model) ||
            !model.ValueEquals(_model) || !msg.TryGetProperty("usage", out var usage)) return;
        var at = root.GetProperty("timestamp").GetDateTimeOffset().ToUniversalTime();
        var id = msg.GetProperty("id").GetString();
        if (string.IsNullOrEmpty(id)) return;
        long Tokens(string name) => usage.TryGetProperty(name, out var n) ? n.GetInt64() : 0;
        // Claude emits multiple content blocks with the same message ID and cumulative usage.
        Rows[CostKey.Hash(Encoding.UTF8.GetBytes(id)).First] = new(at, Tokens("input_tokens"), Tokens("cache_read_input_tokens"),
            Tokens("cache_creation_input_tokens"), Tokens("output_tokens"));
    }
}
