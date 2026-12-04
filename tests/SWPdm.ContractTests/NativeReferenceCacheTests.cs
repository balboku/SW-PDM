using SWPdm.Sample.Services;
using Xunit;

public sealed class NativeReferenceCacheTests
{
    [Fact]
    public void DistinctReferenceChainIsPreserved()
    {
        var map = NativeReferenceCache.ValidateChanges(["A", "B"], ["B", "C"]);
        Assert.Equal("B", map["a"]); Assert.Equal("C", map["b"]);
    }

    [Fact]
    public void IdenticalDuplicateIsNotAConflict()
        => Assert.Single(NativeReferenceCache.ValidateChanges(["A", "a"], ["B", "b"]));

    [Theory]
    [InlineData("A", "B", "C")]
    [InlineData("A", "A", "B")]
    public void ConflictingDuplicateIncludingIdentityCannotUseLastWriteWins(string source, string first, string second)
        => Assert.Throws<NativeReferenceCacheConflictException>(() => NativeReferenceCache.ValidateChanges([source, source.ToLowerInvariant()], [first, second]));

    [Fact]
    public void ArrayLengthMismatchIsRejected()
        => Assert.Throws<InvalidOperationException>(() => NativeReferenceCache.ValidateChanges(["A"], []));

    [Theory]
    [InlineData("", "B")]
    [InlineData("A", " ")]
    public void EmptyReferenceIsRejected(string source, string destination)
        => Assert.Throws<InvalidOperationException>(() => NativeReferenceCache.ValidateChanges([source], [destination]));
}
