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

    [Theory]
    [InlineData("valid", true)]
    [InlineData("wrongVersion", false)]
    [InlineData("differentOccurrence", false)]
    [InlineData("suppressed", false)]
    [InlineData("wrongPath", false)]
    [InlineData("wrongParent", false)]
    public void MovedComponentNeedsExactOccurrenceAndResolvedFeature(string scenario, bool valid)
    {
        var moved = Path.Combine("relocated", Name);
        var second = Component with { OccurrenceName = "A-2" };
        var actual = scenario switch {
            "differentOccurrence" => Component with { OccurrenceName = "A-3" },
            "suppressed" => Component with { IsSuppressed = true },
            _ => Component
        };
        var reopened = Reopened(Local) with {
            ReferenceAliases = new Dictionary<string, string> {
                [External] = External, [Local] = scenario == "wrongPath" ? Local : moved
            },
            References = [actual, second, Feature with { Path = moved,
                ParentConfiguration = scenario == "wrongParent" ? "Other" : "Main" }]
        };
        List<CadPackageService.Binding> bindings = [new(Component, 5), new(second, 5),
            new(Feature, scenario == "wrongVersion" ? 9 : 5)];
        var result = CadPackageService.ReconcileMovedComponents(bindings, reopened, _ => moved);
        Assert.Equal(valid ? moved : External, result.References[0].Path);
        if (valid) Assert.Equal(moved, result.References[1].Path);
        Assert.Equal(External, reopened.References[0].Path);
    }

    [Fact]
    public void RelocationKeepsOccurrencesAndIndependentEvidence()
    {
        var moved = Path.Combine("relocated", Name);
        var reopened = Reopened(moved) with {
            ReferenceAliases = new Dictionary<string, string> { [External] = moved, [Local] = moved },
            References = [Component with { Path = moved }]
        };
        var second = Component with { OccurrenceName = "A-2", IsSuppressed = true };
        List<CadPackageService.Binding> bindings = [
            new(Component, 5), new(second, 5), new(Feature with { ParentConfiguration = "Other" }, 5),
            new(Feature with { ChildConfiguration = "Default" }, 5), new(Feature with { IsSuppressed = true }, 5),
            new(Feature with { EvidenceSource = "independent" }, 5), new(Feature, 9)
        ];
        var expected = bindings.ToArray();
        bindings.Insert(0, new(Feature, 5));
        CadPackageService.CollapseRelocatedAliases(bindings, reopened, _ => moved);
        Assert.Equal(expected, bindings);
    }

    [Theory]
    [InlineData("component")]
    [InlineData("feature")]
    [InlineData("occurrence")]
    public void RelocationRequiresBothPathsAndAReopenedComponent(string missing)
    {
        var other = Path.Combine("other", Name);
        var reopened = Reopened(Local) with {
            ReferenceAliases = new Dictionary<string, string> {
                [External] = missing == "component" ? other : Local,
                [Local] = missing == "feature" ? other : Local
            },
            References = missing == "occurrence" ? [Feature] : [Component with { Path = Local }]
        };
        List<CadPackageService.Binding> bindings = [new(Component, 5), new(Feature, 5)];
        CadPackageService.CollapseRelocatedAliases(bindings, reopened, _ => Local);
        Assert.Equal(2, bindings.Count);
    }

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
