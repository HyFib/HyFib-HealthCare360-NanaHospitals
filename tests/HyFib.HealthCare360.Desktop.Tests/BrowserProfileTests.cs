using System.IO;
using HyFib.HealthCare360.Desktop.Services;

namespace HyFib.HealthCare360.Desktop.Tests;

/// <summary>One browser profile for each HC360 Desktop of a Windows account that runs at the same time.</summary>
public sealed class BrowserProfileTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "hc360-profiles-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void An_account_open_at_one_screen_keeps_the_profile_it_always_had()
    {
        using (var profile = BrowserProfile.Take(_root))
        {
            profile.Folder.ShouldBe(Path.Combine(_root, "WebView2"));
        }

        using var again = BrowserProfile.Take(_root);
        again.Folder.ShouldBe(Path.Combine(_root, "WebView2"), "closed, it is free for the next start");
    }

    [Fact]
    public void An_account_open_at_several_terminals_at_once_never_shares_a_profile()
    {
        var open = Enumerable.Range(0, 20).Select(_ => BrowserProfile.Take(_root)).ToList();
        try
        {
            open.Select(profile => profile.Folder).ShouldBeUnique();

            // The second terminal closes HC360 and the next person opens it there, while the others go on.
            var second = open[1].Folder;
            open[1].Dispose();
            open[1] = BrowserProfile.Take(_root);
            open[1].Folder.ShouldBe(second);
        }
        finally
        {
            open.ForEach(profile => profile.Dispose());
        }
    }

    [Fact]
    public async Task Terminals_that_open_at_the_same_moment_get_a_profile_each()
    {
        var open = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(() => BrowserProfile.Take(_root))));

        open.Select(profile => profile.Folder).ShouldBeUnique();

        foreach (var profile in open)
        {
            profile.Dispose();
        }
    }
}
