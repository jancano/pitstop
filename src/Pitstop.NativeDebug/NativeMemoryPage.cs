using System.Collections.Immutable;
using System.Globalization;
using Pitstop.Dap;

namespace Pitstop.NativeDebug;

public sealed record NativeMemoryComparison(int Unchanged, int Changed, int NewlyReadable, int NewlyUnreadable);

public enum NativeMemoryChange { OutsideSnapshot, Unchanged, Changed, NewlyReadable, NewlyUnreadable, Unreadable }

public sealed record NativeMemoryPage(ulong Address, ImmutableArray<byte> Bytes, int Length)
{
    public const int Size = 256;
    public const long MaximumOffset = (1L << 53) - 1;

    public static NativeMemoryPage Decode(ReadMemoryResponse response, int count)
    {
        if (count is < 1 or > Size || !TryAddress(response.Address, out ulong address) ||
            (ulong)(count - 1) > ulong.MaxValue - address ||
            response.Data?.Length > (count + 2) / 3 * 4)
        {
            throw new FormatException("LLDB returned an invalid memory range.");
        }
        byte[] bytes = response.Data is { } data ? Convert.FromBase64String(data) : [];
        if (bytes.Length > count || response.UnreadableBytes < 0)
        {
            throw new FormatException("LLDB returned invalid memory data.");
        }
        return new NativeMemoryPage(address, ImmutableArray.CreateRange(bytes), count);
    }

    public static bool TryAddress(string? text, out ulong address)
    {
        bool hex = text?.StartsWith("0x", StringComparison.OrdinalIgnoreCase) == true;
        return ulong.TryParse(hex ? text.AsSpan(2) : text.AsSpan(),
            hex ? NumberStyles.AllowHexSpecifier : NumberStyles.None, CultureInfo.InvariantCulture, out address);
    }

    public NativeMemoryComparison Compare(NativeMemoryPage historical)
    {
        int unchanged = 0;
        int changed = 0;
        int newlyReadable = 0;
        int newlyUnreadable = 0;
        for (int index = 0; index < Length; index++)
        {
            switch (ChangeAt(index, historical))
            {
                case NativeMemoryChange.Unchanged: unchanged++; break;
                case NativeMemoryChange.Changed: changed++; break;
                case NativeMemoryChange.NewlyReadable: newlyReadable++; break;
                case NativeMemoryChange.NewlyUnreadable: newlyUnreadable++; break;
            }
        }
        return new NativeMemoryComparison(unchanged, changed, newlyReadable, newlyUnreadable);
    }

    public NativeMemoryChange ChangeAt(int index, NativeMemoryPage historical)
    {
        if ((uint)index >= (uint)Length)
        {
            return NativeMemoryChange.OutsideSnapshot;
        }
        ulong current = Address + (ulong)index;
        if (current < historical.Address || current - historical.Address >= (ulong)historical.Length)
        {
            return NativeMemoryChange.OutsideSnapshot;
        }
        int before = (int)(current - historical.Address);
        bool wasReadable = before < historical.Bytes.Length;
        if (index >= Bytes.Length)
        {
            return wasReadable ? NativeMemoryChange.NewlyUnreadable : NativeMemoryChange.Unreadable;
        }
        if (!wasReadable)
        {
            return NativeMemoryChange.NewlyReadable;
        }
        return Bytes[index] == historical.Bytes[before] ? NativeMemoryChange.Unchanged : NativeMemoryChange.Changed;
    }
}
