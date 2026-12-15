using System.Runtime.InteropServices;

namespace CWCopilot.Radio.Icom.Civ;

public sealed class CivFrameStreamDecoder
{
    private const int MaximumFrameLength = 256;
    private readonly List<byte> _buffer = new(MaximumFrameLength);
    private bool _hasFirstPreamble;
    private bool _isCollecting;

    public IReadOnlyList<CivFrame> Push(ReadOnlySpan<byte> bytes)
    {
        List<CivFrame> frames = [];

        foreach (byte value in bytes)
        {
            if (!_isCollecting)
            {
                ProcessPreamble(value);
                continue;
            }

            if (_buffer.Count == 2 && value == CivFrameCodec.Preamble)
            {
                continue;
            }

            if (_buffer.Count >= MaximumFrameLength - 1)
            {
                Reset();
                ProcessPreamble(value);
                continue;
            }

            _buffer.Add(value);
            if (value != CivFrameCodec.Terminator)
            {
                continue;
            }

            if (CivFrameCodec.TryDecode(
                    CollectionsMarshal.AsSpan(_buffer),
                    out CivFrame? frame,
                    out _) &&
                frame is not null)
            {
                frames.Add(frame);
            }

            Reset();
        }

        return frames;
    }

    private void ProcessPreamble(byte value)
    {
        if (value != CivFrameCodec.Preamble)
        {
            _hasFirstPreamble = false;
            return;
        }

        if (!_hasFirstPreamble)
        {
            _hasFirstPreamble = true;
            return;
        }

        _buffer.Clear();
        _buffer.Add(CivFrameCodec.Preamble);
        _buffer.Add(CivFrameCodec.Preamble);
        _hasFirstPreamble = false;
        _isCollecting = true;
    }

    private void Reset()
    {
        _buffer.Clear();
        _hasFirstPreamble = false;
        _isCollecting = false;
    }
}
