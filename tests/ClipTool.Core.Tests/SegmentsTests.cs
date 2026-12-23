using ClipTool.Core;
using Xunit;

namespace ClipTool.Core.Tests;

public class SegmentsTests
{
    private static readonly EditRange[] NoRanges = Array.Empty<EditRange>();

    [Fact]
    public void OhneSchnitt_IstDerGanzeAusschnittEinStueck()
        => Assert.Equal(new[] { new Segment(2, 10) }, Segments.Build(2, 10, Array.Empty<double>(), NoRanges));

    [Fact]
    public void SchnitteUndBereiche_ErgebenDieGrenzen()
    {
        var segs = Segments.Build(0, 10, new[] { 7.0, 3.0 }, new[] { new EditRange(4, 5, 0.5) });
        Assert.Equal(new[] { new Segment(0, 3), new Segment(3, 4), new Segment(4, 5), new Segment(5, 7), new Segment(7, 10) }, segs);
    }

    [Fact]
    public void GrenzenAusserhalbVomAusschnitt_ZaehlenNicht()
        => Assert.Equal(new[] { new Segment(2, 4), new Segment(4, 8) },
            Segments.Build(2, 8, new[] { 1.0, 2.0, 4.0, 9.0 }, new[] { new EditRange(8, 12, 0) }));

    [Fact]
    public void FastGleicheGrenzen_GebenKeineWinzigenStuecke()
    {
        var segs = Segments.Build(0, 10, new[] { 5.0, 5.01, 9.99 }, NoRanges);
        Assert.Equal(2, segs.Count);
        Assert.Equal(5, segs[0].End);
        Assert.Equal(10, segs[^1].End);
    }

    [Fact]
    public void At_FindetDasStueck_AuchGanzAmEnde()
    {
        var segs = Segments.Build(0, 10, new[] { 5.0 }, NoRanges);
        Assert.Equal(new Segment(0, 5), Segments.At(segs, 4.9));
        Assert.Equal(new Segment(5, 10), Segments.At(segs, 5));
        Assert.Equal(new Segment(5, 10), Segments.At(segs, 10));
        Assert.Null(Segments.At(segs, 12));
    }

    [Theory]
    [InlineData(2.0, true)]
    [InlineData(0.05, false)]
    [InlineData(5.05, false)]
    [InlineData(4.95, false)]
    [InlineData(10.0, false)]
    public void CanSplit_NichtAmRandOderAufEinemSchnitt(double t, bool expected)
        => Assert.Equal(expected, Segments.CanSplit(Segments.Build(0, 10, new[] { 5.0 }, NoRanges), t));
}
