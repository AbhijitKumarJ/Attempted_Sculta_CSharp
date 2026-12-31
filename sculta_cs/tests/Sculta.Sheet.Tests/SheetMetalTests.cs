using System;
using Sculta.Sheet;
using Xunit;

namespace Sculta.Sheet.Tests;

public sealed class SheetMetalTests
{
    [Fact]
    public void ComputeBend_Matches_DIN6935_Formulas()
    {
        BendCalc b = SheetMetalService.ComputeBend(thickness: 2.0, insideRadius: 2.0, angleDeg: 90.0, kFactor: 0.40);
        Assert.InRange(b.NeutralRadius, 2.799, 2.801);
        Assert.InRange(b.BendAllowance, 4.397, 4.399);
        Assert.InRange(b.OutsideSetback, 3.999, 4.001);
        Assert.InRange(b.BendDeduction, 3.600, 3.603);
    }

    [Fact]
    public void Unfold_And_R12_Dxf_Emit_All_Four_Standard_Layers()
    {
        var part = new SheetPart(
            Name: "bracket",
            Width: 100.0,
            Depth: 50.0,
            Thickness: 2.0,
            BendRadius: 2.0,
            Flanges:
            [
                new BendFlange(FlangeEdge.East, Length: 25.0, AngleDeg: 90.0),
                new BendFlange(FlangeEdge.West, Length: 20.0, AngleDeg: -90.0),
            ],
            Holes: [new SheetHole(0.0, 0.0, 6.0)],
            Material: "alu5052");

        FlatPattern flat = SheetMetalService.Unfold(part);
        Assert.Equal(2, flat.BendLines.Count);
        Assert.True(flat.FlatWidth > 100.0);
        Assert.InRange(flat.FlatDepth, 49.999, 50.001);

        string dxf = flat.ToR12Dxf();
        Assert.Contains("AC1009", dxf, StringComparison.Ordinal);
        Assert.Contains("CUT", dxf, StringComparison.Ordinal);
        Assert.Contains("HOLE", dxf, StringComparison.Ordinal);
        Assert.Contains("BEND_UP", dxf, StringComparison.Ordinal);
        Assert.Contains("BEND_DOWN", dxf, StringComparison.Ordinal);
        Assert.Contains("CIRCLE", dxf, StringComparison.Ordinal);
    }

    [Fact]
    public void Materials_Lookup_And_Validation()
    {
        Assert.Equal(6, SheetMetalService.Materials.Length);
        Assert.Equal("mild_steel", SheetMetalService.LookupMaterial("MILD_STEEL").Id);
        Assert.Throws<SheetException>(() => SheetMetalService.LookupMaterial("unobtainium"));
        Assert.Throws<SheetException>(() => SheetMetalService.ComputeBend(2.0, 2.0, 180.0, 0.4));
    }
}
