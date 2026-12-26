namespace TvShow.Sender;

public sealed record AccessUnit(byte[] Data, bool Keyframe);

/// <summary>
/// Splits FFmpeg's raw H.264/HEVC Annex-B output into access units using AUD
/// delimiters and prepends cached parameter sets to every random-access frame.
/// </summary>
public sealed class AccessUnitParser
{
    private readonly bool _hevc;
    private byte[] _buffer = new byte[1 << 20];
    private int _length;
    private int _currentBody = -1;
    private int _scanPos;
    private readonly List<byte[]> _current = new();
    private readonly Dictionary<int, byte[]> _params = new();
    private bool _hasAud;
    private bool _hasVcl;
    private bool _isKey;

    public AccessUnitParser(bool hevc)
    {
        _hevc = hevc;
    }

    public void Feed(ReadOnlySpan<byte> data, List<AccessUnit> output)
    {
        if (data.Length == 0) return;
        EnsureCapacity(_length + data.Length);
        data.CopyTo(_buffer.AsSpan(_length));
        _length += data.Length;

        int pos = _scanPos;
        while (true)
        {
            int sc = FindStartCode(_buffer, pos, _length, out int scLen);
            if (sc < 0)
            {
                _scanPos = Math.Max(0, _length - 3);
                break;
            }
            if (_currentBody >= 0 && sc > _currentBody)
                EmitNal(_buffer.AsSpan(_currentBody, sc - _currentBody), output);
            _currentBody = sc + scLen;
            pos = _currentBody;
            _scanPos = pos;
        }
        Compact();
    }

    public void Finish(List<AccessUnit> output)
    {
        if (_currentBody >= 0 && _length > _currentBody)
            EmitNal(_buffer.AsSpan(_currentBody, _length - _currentBody), output);
        _currentBody = -1;
        FinishCurrent(output);
        _length = 0;
        _scanPos = 0;
    }

    private void EnsureCapacity(int needed)
    {
        if (needed <= _buffer.Length) return;
        int size = _buffer.Length;
        while (size < needed) size *= 2;
        Array.Resize(ref _buffer, size);
    }

    private void Compact()
    {
        int drop;
        if (_currentBody >= 0)
            drop = _currentBody;
        else
            drop = Math.Max(0, _length - 3);
        if (drop <= 0) return;
        int remaining = _length - drop;
        if (remaining > 0) Buffer.BlockCopy(_buffer, drop, _buffer, 0, remaining);
        _length = remaining;
        _currentBody = _currentBody >= 0 ? 0 : -1;
        _scanPos = Math.Max(0, _scanPos - drop);
    }

    private static int FindStartCode(byte[] b, int start, int length, out int scLen)
    {
        for (int i = start; i + 2 < length; i++)
        {
            if (b[i] != 0 || b[i + 1] != 0) continue;
            if (b[i + 2] == 1)
            {
                scLen = 3;
                return i;
            }
            if (i + 3 < length && b[i + 2] == 0 && b[i + 3] == 1)
            {
                scLen = 4;
                return i;
            }
        }
        scLen = 0;
        return -1;
    }

    private bool IsParameterSet(int type) =>
        _hevc ? type is 32 or 33 or 34 : type is 7 or 8;

    private bool IsAud(int type) => _hevc ? type == 35 : type == 9;

    private bool IsKeyNal(int type) => _hevc ? type is >= 16 and <= 21 : type == 5;

    private void EmitNal(ReadOnlySpan<byte> nal, List<AccessUnit> output)
    {
        if (nal.Length == 0) return;
        int type = _hevc ? (nal[0] >> 1) & 0x3F : nal[0] & 0x1F;
        if (IsParameterSet(type))
        {
            _params[type] = WithStartCode(nal);
            return;
        }
        if (IsAud(type))
        {
            FinishCurrent(output);
            _current.Clear();
            _current.Add(WithStartCode(nal));
            _hasAud = true;
            _hasVcl = false;
            _isKey = false;
            return;
        }

        bool key = IsKeyNal(type);
        if (!_hasAud && !_hasVcl)
        {
            // No AUD before the first VCL NAL (or before a damaged boundary).
            _current.Clear();
            _hasAud = false;
            _isKey = false;
        }
        _current.Add(WithStartCode(nal));
        _hasVcl = true;
        _isKey |= key;
    }

    private void FinishCurrent(List<AccessUnit> output)
    {
        if (!_hasVcl || _current.Count == 0)
        {
            ResetCurrent();
            return;
        }

        using var ms = new MemoryStream(64 * 1024);
        int startIndex = 0;
        if (_hasAud)
        {
            ms.Write(_current[0]);
            startIndex = 1;
        }

        if (_isKey)
        {
            ReadOnlySpan<int> order = _hevc ? [32, 33, 34] : [7, 8];
            foreach (int type in order)
            {
                if (_params.TryGetValue(type, out var parameterSet))
                    ms.Write(parameterSet);
            }
        }

        for (int i = startIndex; i < _current.Count; i++)
            ms.Write(_current[i]);
        output.Add(new AccessUnit(ms.ToArray(), _isKey));
        ResetCurrent();
    }

    private void ResetCurrent()
    {
        _current.Clear();
        _hasAud = false;
        _hasVcl = false;
        _isKey = false;
    }

    private static byte[] WithStartCode(ReadOnlySpan<byte> nal)
    {
        var result = new byte[nal.Length + 4];
        result[3] = 1;
        nal.CopyTo(result.AsSpan(4));
        return result;
    }
}
