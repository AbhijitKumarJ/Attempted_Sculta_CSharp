using System.IO;
using System.Text.Json;
using Sculta.Cli;
using Xunit;

namespace Sculta.Cli.Tests;

public sealed class CliM5DeltaTests
{
    [Fact]
    public void HelpSubcommand_PrintsUsageForKnownAndRejectsUnknown()
    {
        using var outOk = new StringWriter();
        using var errOk = new StringWriter();
        int rcOk = CliApplication.Run(["help", "inspect"], TextReader.Null, outOk, errOk);
        Assert.Equal(CliExitCode.Success, rcOk);
        Assert.Contains("sculta inspect", outOk.ToString());

        using var outBad = new StringWriter();
        using var errBad = new StringWriter();
        int rcBad = CliApplication.Run(["help", "bogus"], TextReader.Null, outBad, errBad);
        Assert.Equal(CliExitCode.UsageError, rcBad);
    }

    [Fact]
    public void InspectSubcommand_EmitsJsonAndSummaryText()
    {
        const string script = "p = box(4, 2, 0.4) | cut(cyl(0.5, 1.0, segs=24))";
        using var outJson = new StringWriter();
        using var errJson = new StringWriter();
        int rc = CliApplication.Run(["inspect", "--json", "-"], new StringReader(script), outJson, errJson);
        Assert.Equal(CliExitCode.Success, rc);
        using JsonDocument doc = JsonDocument.Parse(outJson.ToString());
        Assert.True(doc.RootElement.GetProperty("planes").GetArrayLength() >= 2);
        Assert.True(doc.RootElement.GetProperty("cylinders").GetArrayLength() >= 1);

        using var outText = new StringWriter();
        using var errText = new StringWriter();
        int rcText = CliApplication.Run(["inspect", "--part", "p", "--", "-"], new StringReader(script), outText, errText);
        Assert.Equal(CliExitCode.Success, rcText);
        Assert.Contains("features(p):", outText.ToString(), System.StringComparison.Ordinal);
    }
}
