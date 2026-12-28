using Rcm.Core;
using Xunit;

public class DisplayChoicesTests
{
    private static Server Server(string id) => new() { Id = id, CustomerId = "c", Name = "NAME" + id, Address = "a.contoso.example" };

    [Fact]
    public void Each_server_can_have_its_own_size_and_one_choice_can_count_for_all()
    {
        var folder = Directory.CreateTempSubdirectory("rcm-display").FullName;
        try
        {
            var path = Path.Combine(folder, "display.json");
            var (hd, full) = (new ScreenSize(1280, 720), new ScreenSize(1920, 1080));
            var choices = new DisplayChoices(path);
            Assert.Null(choices.For(Server("1")));
            choices.ChooseForAll(full);
            choices.Choose(Server("1"), hd);
            choices.Choose(Server("2"), null);
            choices.SetHideList(true);
            choices = new DisplayChoices(path);
            Assert.Equal((hd, null, full, true), (choices.For(Server("1")), choices.For(Server("2")), choices.For(Server("3")), choices.HideList));
            Assert.DoesNotContain("NAME", File.ReadAllText(path));
            choices.ChooseForAll(null);
            Assert.Null(new DisplayChoices(path).For(Server("1")));
            foreach (var damaged in new[] { "damaged", "{}", "{\"All\":{\"Width\":0,\"Height\":5},\"Servers\":{}}" })
            {
                File.WriteAllText(path, damaged);
                Assert.Null(new DisplayChoices(path).For(Server("1")));
            }
        }
        finally { Directory.Delete(folder, true); }
    }

    [Theory]
    [InlineData(960, 1000, 960, 540)]
    [InlineData(3840, 1080, 1920, 1080)]
    [InlineData(0, 500, 0, 0)]
    public void A_fixed_size_keeps_its_shape(double width, double height, double expectedWidth, double expectedHeight) =>
        Assert.Equal((expectedWidth, expectedHeight), new ScreenSize(1920, 1080).Fit(width, height));
}
