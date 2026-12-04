using AquilaLocal.Companion;
using Xunit;

namespace Aquila.Companion.Tests;

public class ThinkingLeakTests
{
    [Theory]
    [InlineData("thought> She wants to know about dinner. I should answer warmly.\n\nHey you!")]
    [InlineData("<thought>planning</thought> Hi")]
    [InlineData("* *Step 1: figure out what he means.*\n* *Step 2: answer.*\nHey.")]
    [InlineData("Okay so he asked about the movie.\n\nDrafting final response:\n*smiles* I loved it.")]
    [InlineData("**Final response:** *grins* Sure thing.")]
    [InlineData("1. **Analyze the request:** he wants a story.\n2. **Draft:** Once upon a time")]
    public void Spots_planning(string reply) => Assert.True(ThinkingLeak.Looks(reply));

    [Theory]
    [InlineData("*smiles and steps closer* Hey, you. I missed you today.")]
    [InlineData("Step one: you sit down. Step two: I bring the tea. *laughs*")]
    [InlineData("I was drafting a letter to my sister earlier, actually.")]
    [InlineData("Here's my plan for tomorrow: coffee, then the market.")]
    [InlineData("")]
    public void Leaves_ordinary_replies(string reply) => Assert.False(ThinkingLeak.Looks(reply));
}
