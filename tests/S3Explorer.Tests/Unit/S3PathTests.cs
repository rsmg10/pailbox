using S3Explorer.Core.Browsing;
using Shouldly;

namespace S3Explorer.Tests.Unit;

public class S3PathTests
{
    [Theory]
    [InlineData("", "")]
    [InlineData("a/", "")]
    [InlineData("a/b/", "a/")]
    [InlineData("a/b/file.txt", "a/b/")]
    [InlineData("file.txt", "")]
    public void Parent_of_a_key_or_folder(string key, string parent) => S3Path.Parent(key).ShouldBe(parent);

    [Theory]
    [InlineData("a/b/file.txt", "file.txt")]
    [InlineData("a/b/", "b")]
    [InlineData("file.txt", "file.txt")]
    public void Name_is_the_last_segment(string key, string name) => S3Path.Name(key).ShouldBe(name);

    [Fact]
    public void Breadcrumbs_list_every_ancestor_folder() =>
        S3Path.Breadcrumbs("a/b/c/").ShouldBe([("a", "a/"), ("b", "a/b/"), ("c", "a/b/c/")]);

    [Theory]
    [InlineData("", "docs", "docs/")]
    [InlineData("a/", "docs", "a/docs/")]
    [InlineData("a", "docs", "a/docs/")]
    public void Folder_combines_with_a_trailing_slash(string parent, string name, string expected) =>
        S3Path.Folder(parent, name).ShouldBe(expected);

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("a/b")]
    [InlineData("..")]
    public void Invalid_names_are_rejected(string name) =>
        Should.Throw<ArgumentException>(() => S3Path.ValidateName(name));

    [Fact]
    public void Relative_key_under_a_prefix() => S3Path.Relative("a/b/", "a/b/c/d.txt").ShouldBe("c/d.txt");

    [Theory]
    [InlineData("report.pdf", new[] { "report.pdf" }, "report (1).pdf")]
    [InlineData("report.pdf", new[] { "report.pdf", "report (1).pdf" }, "report (2).pdf")]
    [InlineData("README", new[] { "README" }, "README (1)")]
    public void Unique_name_appends_a_counter(string name, string[] taken, string expected) =>
        S3Path.UniqueName(name, taken.Contains).ShouldBe(expected);
}
