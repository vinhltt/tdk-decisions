using System.Text;
using Tdkd.Broker.Terminal;

namespace Tdkd.Broker.Tests.Terminal;

public class SecretMaskTests
{
    private const string Prompt = "Secret: ";

    [Fact]
    public void Only_the_difference_is_written()
    {
        var mask = new SecretMask(Prompt, 80);

        Assert.Equal("***", Change(mask, 3));
        Assert.Equal("*", Change(mask, 4));
        Assert.Equal("", Change(mask, 4));
        Assert.Equal("\b \b\b \b", Change(mask, 2));
        Assert.Equal("\b \b\b \b", Change(mask, 0));
        Assert.Equal("", Change(mask, 0));
    }

    [Theory]
    [InlineData(80, 71)]
    [InlineData(20, 11)]
    [InlineData(9, 0)]
    [InlineData(0, 71)] // unknown, so it counts as 80
    [InlineData(6, 3)] // the prompt itself takes one line and two columns
    [InlineData(1, 0)]
    public void The_mask_ends_before_the_last_column(int columns, int room)
    {
        var mask = new SecretMask(Prompt, columns);

        Assert.Equal(new string('*', room), Change(mask, room));
        Assert.Equal("", Change(mask, room + 1));
        Assert.Equal("", Change(mask, 4000));
    }

    [Fact]
    public void Characters_without_room_are_erased_unseen()
    {
        var mask = new SecretMask(Prompt, 20);
        Change(mask, 13);

        Assert.Equal("", Change(mask, 12));
        Assert.Equal("", Change(mask, 11));
        Assert.Equal("\b \b", Change(mask, 10));
    }

    private static string Change(SecretMask mask, int characters) => Encoding.ASCII.GetString(mask.ChangeTo(characters));
}
