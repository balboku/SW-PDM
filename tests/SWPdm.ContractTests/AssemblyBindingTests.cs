using SWPdm.Api.Services;
using SWPdm.Sample.Services;
using Xunit;

namespace SWPdm.ContractTests;

public sealed class AssemblyBindingTests
{
    private const string Name = "v5__A.sldprt";
    private static readonly string Local = Path.Combine("private", Name);
    private static readonly string External = Path.Combine("edited", Name);
    private static readonly WorkflowFile Part = new(1, 5, 2, null, "Part", Name, "", "", [], ["Default"], 0, 5, "");
    private static readonly CadReference Component = new(External, CadReferencePurpose.AssemblyComponent,
        false, false, "Main", "Default", "A-1");
    private static readonly CadReference Feature = new(Local, CadReferencePurpose.DesignDependency,
        ParentConfiguration: "Main", EvidenceSource: "Package:GetExternalFeatureReferences2");

    private static CadPackageInspection Reopened(string destination) =>
        new(SolidWorksDocumentKind.Assembly, ["Main"], [Component with { Path = Local }])
        { ReferenceAliases = new Dictionary<string, string> { [External] = destination } };

    [Fact]
    public void SharedPartKeepsAllOccurrencesAndOnlyLosesItsProvenFeatureAlias()
    {
        var second = Component with { OccurrenceName = "A-2", IsSuppressed = true };
        var result = WorkflowIngestService.CanonicalBindings(Reopened(Local),
            [(Feature, Part), (Component, Part), (second, Part)], "private");
        Assert.Equal(new[] { Component, second }, result.Select(x => x.Reference));
    }

    [Fact]
    public void MatchingFileNameAloneDoesNotProveAlias()
    {
        var result = WorkflowIngestService.CanonicalBindings(Reopened(Path.Combine("other", Name)),
            [(Component, Part), (Feature, Part)], "private");
        Assert.Equal(2, result.Count);
    }

    [Fact]
    public void DifferentConfigurationVersionOrIndependentEvidenceRemainsRequired()
    {
        var result = WorkflowIngestService.CanonicalBindings(Reopened(Local),
            [(Component, Part), (Feature with { ParentConfiguration = "Other" }, Part),
             (Feature with { ChildConfiguration = "Default" }, Part),
             (Feature with { EvidenceSource = "independent" }, Part),
             (Feature with { Path = Path.Combine("other", Name) }, Part),
             (Feature, Part with { VersionId = 9 })], "private");
        Assert.Equal(6, result.Count);
    }
}
