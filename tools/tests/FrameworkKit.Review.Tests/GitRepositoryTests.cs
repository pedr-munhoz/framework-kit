using FrameworkKit.Review.Git;

namespace FrameworkKit.Review.Tests;

public class GitRepositoryTests : IDisposable
{
    private readonly TempRepo _repo = new();

    public void Dispose() => _repo.Dispose();

    private string DiffOfHead(string head)
    {
        var git = new GitRepository(_repo.Root);
        return git.Diff(_repo.BaseSha, head, git.ChangedFiles(_repo.BaseSha, head).Select(f => f.Path));
    }

    [Fact]
    public void Diff_shows_text_whatever_the_attributes_say()
    {
        _repo.Write(".gitattributes", "src/** -diff\n");
        _repo.Write("src/Catalogue/Books/AddBook.cs", "namespace Catalogue.Books;\npublic sealed class AddBook { int Added; }\n");
        var head = _repo.Commit("chore: attributes", "dev");

        Assert.Contains("+public sealed class AddBook { int Added; }", DiffOfHead(head));
    }

    [Fact]
    public void Diff_treats_every_path_as_a_file_name()
    {
        _repo.Write(":(exclude)*", "x\n");
        _repo.Write("src/Catalogue/Books/AddBook.cs", "namespace Catalogue.Books;\npublic sealed class AddBook { int Added; }\n");
        var head = _repo.Commit("chore: odd name", "dev");

        Assert.Contains("+public sealed class AddBook { int Added; }", DiffOfHead(head));
    }
}
