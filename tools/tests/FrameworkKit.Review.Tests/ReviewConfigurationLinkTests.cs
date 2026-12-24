using FrameworkKit.Review.Calibration;

namespace FrameworkKit.Review.Tests;

public class ReviewConfigurationLinkTests
{
    [Theory]
    [InlineData("calibration/cases/CODE-003/inputs/story.md")]
    [InlineData("prompts/extra.md")]
    public void A_link_in_a_reviewed_folder_is_refused(string relative)
    {
        using var kit = new KitCopy();
        var link = kit.PathOf(relative);
        File.Delete(link);
        File.CreateSymbolicLink(link, kit.PathOf("policy/review.yaml"));

        var e = Assert.Throws<InvalidDataException>(() => ReviewConfiguration.Load("candidate", kit.Root));

        Assert.Contains("symbolic links", e.Message);
    }
}
