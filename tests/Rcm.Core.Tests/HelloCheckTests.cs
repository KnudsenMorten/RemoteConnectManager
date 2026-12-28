using Rcm.Core;
using Xunit;

public class HelloCheckTests
{
    private static Account Of(string customer, bool confirm = true) => new() { CustomerId = customer, Name = "a", UserName = "a", ConfirmEachUse = confirm };

    [Fact]
    public void Once_counts_for_one_customer_until_RCM_locks()
    {
        var check = new HelloCheck(null);
        Assert.True(check.IsNeeded(Of("contoso")));
        check.Confirmed("contoso");
        Assert.False(check.IsNeeded(Of("contoso")));
        Assert.True(check.IsNeeded(Of("fabrikam")));
        check.Forget();
        Assert.True(check.IsNeeded(Of("contoso")));
        Assert.False(check.IsNeeded(Of("contoso", false)));
    }

    [Fact]
    public void A_customer_can_differ_from_the_default()
    {
        var check = new HelloCheck(null);
        check.Choose("contoso", HelloMode.EachTime);
        check.Choose("fabrikam", HelloMode.Never);
        check.Confirmed("contoso");
        Assert.True(check.IsNeeded(Of("contoso")));
        Assert.False(check.IsNeeded(Of("fabrikam")));
        check.Choose(null, HelloMode.EachTime);
        Assert.False(check.IsNeeded(Of("fabrikam")));
        check.Choose("fabrikam", null);
        Assert.True(check.IsNeeded(Of("fabrikam")));
    }

    [Fact]
    public void Only_a_looser_choice_must_be_confirmed()
    {
        var check = new HelloCheck(null);
        Assert.True(check.IsLooser(null, HelloMode.Never));
        Assert.False(check.IsLooser(null, HelloMode.EachTime));
        Assert.True(check.IsLooser("contoso", HelloMode.Never));
        check.Choose("contoso", HelloMode.EachTime);
        Assert.True(check.IsLooser("contoso", null));      // the default is looser
        Assert.False(check.IsLooser("contoso", HelloMode.EachTime));
    }

    [Fact]
    public void Choices_are_remembered_and_a_damaged_file_is_strict()
    {
        var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName(), "hello.json");
        try
        {
            var check = new HelloCheck(path);
            check.Choose(null, HelloMode.Never);
            check.Choose("contoso", HelloMode.EachTime);
            var again = new HelloCheck(path);
            Assert.Equal((HelloMode.Never, HelloMode.EachTime, (HelloMode?)null), (again.Default, again.ModeOf("contoso"), again.ChoiceOf("fabrikam")));
            foreach (var damaged in new[] { "", "{}", "null", "{\"Default\":9,\"Customers\":{}}", "{\"Default\":2,\"Customers\":{\"contoso\":7}}" })
            {
                File.WriteAllText(path, damaged);
                Assert.Equal(HelloMode.EachTime, new HelloCheck(path).ModeOf("contoso"));
            }
        }
        finally { Directory.Delete(Path.GetDirectoryName(path)!, true); }
    }
}