using System.Buffers.Binary;

namespace MatchingEngine.Simulation.Itch;

/// <summary>Parsed ITCH 5.0 Add Order message (types 'A' and 'F').</summary>
public record struct AddOrderMessage(
    long    Timestamp,
    long    OrderRef,
    bool    IsBuy,
    int     Shares,
    string  Stock,
    decimal Price);

/// <summary>Parsed ITCH 5.0 Order Executed message (types 'E' and 'C').</summary>
public record struct ExecuteMessage(
    long Timestamp,
    long OrderRef,
    int  ExecutedShares);

/// <summary>Parsed ITCH 5.0 Order Cancel message (type 'X') — partial share removal.</summary>
public record struct CancelMessage(
    long Timestamp,
    long OrderRef,
    int  CancelledShares);

/// <summary>Parsed ITCH 5.0 Order Delete message (type 'D') — full removal.</summary>
public record struct DeleteMessage(
    long Timestamp,
    long OrderRef);

/// <summary>Parsed ITCH 5.0 Order Replace message (type 'U').</summary>
public record struct ReplaceMessage(
    long    Timestamp,
    long    OriginalOrderRef,
    long    NewOrderRef,
    int     NewShares,
    decimal NewPrice);

/// <summary>
/// Discriminated union over the five message types the simulation cares about.
/// </summary>
public enum ItchMessageKind { Add, Execute, Cancel, Delete, Replace, Skip }

public struct ItchMessage
{
    public ItchMessageKind Kind;
    public AddOrderMessage Add;
    public ExecuteMessage  Execute;
    public CancelMessage   Cancel;
    public DeleteMessage   Delete;
    public ReplaceMessage  Replace;

    public ItchMessage(AddOrderMessage m)  { Kind = ItchMessageKind.Add;     Add     = m; }
    public ItchMessage(ExecuteMessage m)   { Kind = ItchMessageKind.Execute;  Execute = m; }
    public ItchMessage(CancelMessage m)    { Kind = ItchMessageKind.Cancel;   Cancel  = m; }
    public ItchMessage(DeleteMessage m)    { Kind = ItchMessageKind.Delete;   Delete  = m; }
    public ItchMessage(ReplaceMessage m)   { Kind = ItchMessageKind.Replace;  Replace = m; }
    public static ItchMessage Skip => new() { Kind = ItchMessageKind.Skip };
}

/// <summary>
/// Zero-allocation streaming parser for Nasdaq ITCH 5.0 binary data.
///
/// Wire framing: each message is prefixed with a 2-byte big-endian length field.
/// The length field counts only the message body (not itself).
///
/// All multi-byte integer fields are big-endian.
/// Prices use 4 implied decimal places (divide raw int by 10_000).
/// Timestamps are 6-byte (48-bit) big-endian nanoseconds since midnight.
/// </summary>
public sealed class ItchParser
{
    // Largest ITCH 5.0 message is 40 bytes (Add Order with MPID)
    private readonly byte[] _buf = new byte[64];

    /// <summary>
    /// Reads the next ITCH message from <paramref name="stream"/>.
    /// Returns false when the stream is exhausted.
    /// </summary>
    public bool TryReadNext(Stream stream, out ItchMessage message)
    {
        // Read 2-byte length prefix
        if (!ReadExact(stream, _buf, 0, 2))
        {
            message = ItchMessage.Skip;
            return false;
        }

        int length = BinaryPrimitives.ReadUInt16BigEndian(_buf.AsSpan(0, 2));

        if (length == 0 || length > _buf.Length)
        {
            // Skip unrecognised framing
            stream.Seek(length, SeekOrigin.Current);
            message = ItchMessage.Skip;
            return true;
        }

        if (!ReadExact(stream, _buf, 0, length))
        {
            message = ItchMessage.Skip;
            return false;
        }

        var body = _buf.AsSpan(0, length);
        message = body[0] switch
        {
            (byte)'A' => ParseAddOrder(body, withMpid: false),
            (byte)'F' => ParseAddOrder(body, withMpid: true),
            (byte)'E' => ParseExecute(body),
            (byte)'C' => ParseExecuteWithPrice(body),
            (byte)'X' => ParseCancel(body),
            (byte)'D' => ParseDelete(body),
            (byte)'U' => ParseReplace(body),
            _         => ItchMessage.Skip
        };

        return true;
    }

    // ── Message parsers ──────────────────────────────────────────────────────

    // 'A' — 35 bytes body (type(1) + stock_locate(2) + tracking(2) + timestamp(6) + ref(8) + side(1) + shares(4) + stock(8) + price(4) - but offsets are 0-indexed from body[0] = type)
    // Offsets in body (body[0] = message type byte):
    //   [0]      message type
    //   [1-2]    stock locate
    //   [3-4]    tracking number
    //   [5-10]   timestamp (6 bytes)
    //   [11-18]  order ref (8 bytes)
    //   [19]     buy/sell indicator
    //   [20-23]  shares (4 bytes)
    //   [24-31]  stock (8 bytes, ASCII, space-padded)
    //   [32-35]  price (4 bytes)
    // Total body = 36 bytes for 'A', 40 bytes for 'F' (extra 4 bytes MPID)
    private static ItchMessage ParseAddOrder(ReadOnlySpan<byte> body, bool withMpid)
    {
        int minLen = withMpid ? 40 : 36;
        if (body.Length < minLen) return ItchMessage.Skip;

        long   ts     = ReadTimestamp(body, 5);
        long   oref   = BinaryPrimitives.ReadInt64BigEndian(body[11..]);
        bool   isBuy  = body[19] == (byte)'B';
        int    shares = BinaryPrimitives.ReadInt32BigEndian(body[20..]);
        string stock  = ParseStock(body[24..32]);
        int    rawPx  = BinaryPrimitives.ReadInt32BigEndian(body[32..]);

        return new ItchMessage(new AddOrderMessage
        {
            Timestamp = ts,
            OrderRef  = oref,
            IsBuy     = isBuy,
            Shares    = shares,
            Stock     = stock,
            Price     = rawPx / 10_000m
        });
    }

    // 'E' — 31 bytes body
    //   [5-10]   timestamp
    //   [11-18]  order ref
    //   [19-22]  executed shares
    //   [23-30]  match number (ignored)
    private static ItchMessage ParseExecute(ReadOnlySpan<byte> body)
    {
        if (body.Length < 31) return ItchMessage.Skip;
        return new ItchMessage(new ExecuteMessage
        {
            Timestamp      = ReadTimestamp(body, 5),
            OrderRef       = BinaryPrimitives.ReadInt64BigEndian(body[11..]),
            ExecutedShares = BinaryPrimitives.ReadInt32BigEndian(body[19..])
        });
    }

    // 'C' — 36 bytes body (execute with different price)
    //   same as 'E' plus extra price field — we reuse the same struct
    private static ItchMessage ParseExecuteWithPrice(ReadOnlySpan<byte> body)
    {
        if (body.Length < 36) return ItchMessage.Skip;
        return new ItchMessage(new ExecuteMessage
        {
            Timestamp      = ReadTimestamp(body, 5),
            OrderRef       = BinaryPrimitives.ReadInt64BigEndian(body[11..]),
            ExecutedShares = BinaryPrimitives.ReadInt32BigEndian(body[19..])
        });
    }

    // 'X' — 23 bytes body
    //   [5-10]   timestamp
    //   [11-18]  order ref
    //   [19-22]  cancelled shares
    private static ItchMessage ParseCancel(ReadOnlySpan<byte> body)
    {
        if (body.Length < 23) return ItchMessage.Skip;
        return new ItchMessage(new CancelMessage
        {
            Timestamp       = ReadTimestamp(body, 5),
            OrderRef        = BinaryPrimitives.ReadInt64BigEndian(body[11..]),
            CancelledShares = BinaryPrimitives.ReadInt32BigEndian(body[19..])
        });
    }

    // 'D' — 19 bytes body
    //   [5-10]   timestamp
    //   [11-18]  order ref
    private static ItchMessage ParseDelete(ReadOnlySpan<byte> body)
    {
        if (body.Length < 19) return ItchMessage.Skip;
        return new ItchMessage(new DeleteMessage
        {
            Timestamp = ReadTimestamp(body, 5),
            OrderRef  = BinaryPrimitives.ReadInt64BigEndian(body[11..])
        });
    }

    // 'U' — 35 bytes body
    //   [5-10]   timestamp
    //   [11-18]  original order ref
    //   [19-26]  new order ref
    //   [27-30]  new shares
    //   [31-34]  new price
    private static ItchMessage ParseReplace(ReadOnlySpan<byte> body)
    {
        if (body.Length < 35) return ItchMessage.Skip;
        int rawPx = BinaryPrimitives.ReadInt32BigEndian(body[31..]);
        return new ItchMessage(new ReplaceMessage
        {
            Timestamp        = ReadTimestamp(body, 5),
            OriginalOrderRef = BinaryPrimitives.ReadInt64BigEndian(body[11..]),
            NewOrderRef      = BinaryPrimitives.ReadInt64BigEndian(body[19..]),
            NewShares        = BinaryPrimitives.ReadInt32BigEndian(body[27..]),
            NewPrice         = rawPx / 10_000m
        });
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    /// <summary>
    /// Reads a 6-byte big-endian timestamp (nanoseconds since midnight) from <paramref name="offset"/>.
    /// </summary>
    private static long ReadTimestamp(ReadOnlySpan<byte> body, int offset)
    {
        long ts = 0;
        for (int i = 0; i < 6; i++)
            ts = (ts << 8) | body[offset + i];
        return ts;
    }

    private static string ParseStock(ReadOnlySpan<byte> raw)
        => System.Text.Encoding.ASCII.GetString(raw).TrimEnd(' ');

    private static bool ReadExact(Stream s, byte[] buf, int offset, int count)
    {
        int total = 0;
        while (total < count)
        {
            int n = s.Read(buf, offset + total, count - total);
            if (n == 0) return false;
            total += n;
        }
        return true;
    }
}
