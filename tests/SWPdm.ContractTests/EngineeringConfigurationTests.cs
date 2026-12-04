using SWPdm.Api.Configuration;
using Xunit;

public sealed class EngineeringConfigurationTests
{
    [Theory]
    [InlineData(true, 0, 0, true)]
    [InlineData(true, 0, 32, true)]
    [InlineData(false, 0, 0, false)]
    [InlineData(true, 1, 0, false)]
    [InlineData(true, 0, 2, false)]
    [InlineData(true, 0, 34, false)]
    [InlineData(true, 0, 1048576, false)]
    public void OpenOnlyAllowsNoWarningOrARequiredRebuild(bool opened, int errors, int warnings, bool expected)
        => Assert.Equal(expected, SolidWorksEngineeringValidator.CanRebuildAfterOpen(opened, errors, warnings));

    [Fact]
    public void AlreadyActiveDoesNotAttemptRedundantSwitch()
        => SolidWorksEngineeringValidator.RequireActiveConfiguration("Default", () => "Default",
            () => throw new InvalidOperationException("Must not switch the already active configuration."));

    [Fact]
    public void SuccessfulSwitchMustMatchRequestedName()
    {
        string current = "Other";
        SolidWorksEngineeringValidator.RequireActiveConfiguration("Default", () => current, () => { current = "Default"; return true; });
        Assert.Equal("Default", current);
    }

    [Fact]
    public void FailedSwitchIsRejected()
        => Assert.Throws<InvalidOperationException>(() => SolidWorksEngineeringValidator.RequireActiveConfiguration("Default", () => "Other", () => false));

    [Fact]
    public void TrueReturnWithWrongActiveNameIsRejected()
        => Assert.Throws<InvalidOperationException>(() => SolidWorksEngineeringValidator.RequireActiveConfiguration("Default", () => "Other", () => true));

    [Fact]
    public void MissingNameIsRejected()
        => Assert.Throws<InvalidOperationException>(() => SolidWorksEngineeringValidator.RequireActiveConfiguration("", () => "", () => true));
}
