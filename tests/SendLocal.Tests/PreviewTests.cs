using System.Text.Json;
using SendLocal.Core;

namespace SendLocal.Tests;

public class PreviewTests
{
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1];

    [Fact]
    public void Only_a_few_small_jpegs_are_kept()
    {
        var huge = new byte[200_000];
        Jpeg.CopyTo(huge, 0);
        Assert.Equal([Jpeg], Previews.Sanitize([null, [], [0x89, 0x50, 0x4E, 0x47], huge, Jpeg]));
        Assert.Equal(Previews.MaxCount, Previews.Sanitize([.. Enumerable.Repeat(Jpeg, 50)]).Count);
        Assert.Empty(Previews.Sanitize(null));
    }

    [Fact]
    public void Offers_from_version_1_0_are_still_understood()
    {
        var offer = JsonSerializer.Deserialize<Offer>("""{"Version":1,"SenderName":"PC","Entries":[]}""");
        Assert.Null(offer!.Previews);
    }
}
