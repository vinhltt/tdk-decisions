using System.Text;

namespace Tdkd.Broker.Terminal;

/// <summary>
/// Stands in for a secret on the screen, with one <c>*</c> for each character. It learns only how many characters there are,
/// so it cannot show one of them.
/// </summary>
/// <param name="prompt">What stands before the secret. It starts at the left edge and has only ASCII characters.</param>
/// <param name="columns">The width of the terminal, or zero when the terminal does not know it.</param>
/// <remarks>
/// The mask ends before the last column. A terminal cannot step back to the line above, so what went on to the next line could
/// not be erased again. A longer secret is still read as a whole; only its mask stops growing.
/// </remarks>
internal sealed class SecretMask(string prompt, int columns)
{
    private const int UsualColumns = 80;

    private readonly int _room = RoomAfter(prompt.Length, columns > 0 ? columns : UsualColumns);
    private int _shown;

    /// <summary>Returns what to write so that the screen stands for <paramref name="characters"/> characters.</summary>
    public byte[] ChangeTo(int characters)
    {
        var wanted = Math.Min(characters, _room);
        var change = wanted - _shown;
        _shown = wanted;
        return Encoding.ASCII.GetBytes(
            change >= 0 ? new string('*', change) : string.Concat(Enumerable.Repeat("\b \b", -change)));
    }

    /// <summary>A prompt that is wider than the terminal goes on in the next line, and the secret starts behind its end.</summary>
    private static int RoomAfter(int promptLength, int columns) => columns - 1 - (promptLength % columns);
}
