using AquilaLocal.Companion.Coding;
using Xunit;

namespace AquilaLocal.Companion.Tests;

public sealed class CodingToolsTests
{
    [Fact]
    public void Path_jail_blocks_traversal_git_internals_and_unsupported_extensions()
    {
        using var dir = new TempDir();
        Assert.Throws<UnauthorizedAccessException>(() => CodingToolsCore.ResolveEditablePath(dir.Path, "../outside.cs"));
        Assert.Throws<UnauthorizedAccessException>(() => CodingToolsCore.ResolveEditablePath(dir.Path, @"C:\Windows\win.ini"));
        Assert.Throws<UnauthorizedAccessException>(() => CodingToolsCore.ResolveEditablePath(dir.Path, ".git/config"));
        Assert.Throws<UnauthorizedAccessException>(() => CodingToolsCore.ResolveEditablePath(dir.Path, "bin/app.exe"));

        string ok = CodingToolsCore.ResolveEditablePath(dir.Path, "src/Hello.cs");
        Assert.EndsWith(Path.Combine("src", "Hello.cs"), ok);
    }

    [Fact]
    public void Edit_requires_unique_match_and_handles_crlf_normalization()
    {
        using var dir = new TempDir();
        string file = dir.File("Test.cs");
        File.WriteAllText(file, "line1\r\nfoo\r\nbar\r\nfoo\r\n");

        // Ambiguous match fails
        Assert.Throws<InvalidOperationException>(() => CodingToolsCore.PrepareEdit(dir.Path, "Test.cs", "foo", "baz"));
        // Missing match fails
        Assert.Throws<InvalidOperationException>(() => CodingToolsCore.PrepareEdit(dir.Path, "Test.cs", "missing", "baz"));

        // Unique match with LF target against CRLF file succeeds
        PreparedEdit edit = CodingToolsCore.PrepareEdit(dir.Path, "Test.cs", "line1\nfoo", "line1\nbaz");
        CodingToolsCore.Apply(edit);
        Assert.Equal("line1\r\nbaz\r\nbar\r\nfoo\r\n", File.ReadAllText(file));
    }

    [Fact]
    public void Write_protects_existing_files_unless_overwrite_is_true()
    {
        using var dir = new TempDir();
        PreparedEdit create = CodingToolsCore.PrepareWrite(dir.Path, "sub/New.cs", "class A {}", overwrite: false);
        CodingToolsCore.Apply(create);
        Assert.Equal("class A {}", File.ReadAllText(dir.File(Path.Combine("sub", "New.cs"))));

        Assert.Throws<InvalidOperationException>(() => CodingToolsCore.PrepareWrite(dir.Path, "sub/New.cs", "class B {}", overwrite: false));

        PreparedEdit over = CodingToolsCore.PrepareWrite(dir.Path, "sub/New.cs", "class B {}", overwrite: true);
        CodingToolsCore.Apply(over);
        Assert.Equal("class B {}", File.ReadAllText(dir.File(Path.Combine("sub", "New.cs"))));
    }

    [Fact]
    public void Branch_and_dotnet_target_validators_enforce_safety_rules()
    {
        using var dir = new TempDir();
        Assert.Equal("feat/my-branch", CodingToolsCore.ValidateBranchName("feat/my-branch"));
        Assert.Throws<ArgumentException>(() => CodingToolsCore.ValidateBranchName("main"));
        Assert.Throws<ArgumentException>(() => CodingToolsCore.ValidateBranchName("bad..branch"));
        Assert.Throws<ArgumentException>(() => CodingToolsCore.ValidateBranchName("bad branch"));

        Assert.Equal("", CodingToolsCore.ValidateDotnetTarget(dir.Path, ""));
        Assert.Equal(Path.Combine("src", "App.csproj"), CodingToolsCore.ValidateDotnetTarget(dir.Path, "src/App.csproj"));
        Assert.Throws<ArgumentException>(() => CodingToolsCore.ValidateDotnetTarget(dir.Path, "src/Program.cs"));
    }
}
