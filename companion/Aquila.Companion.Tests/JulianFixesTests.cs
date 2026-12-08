using AquilaLocal.Companion;
using AquilaLocal.Companion.Group;
using AquilaLocal.Companion.Living;
using AquilaLocal.Companion.Pictures;
using Xunit;

namespace AquilaLocal.Companion.Tests;

public class JulianFixesTests
{
    [Fact]
    public void Anime_pictures_of_a_man_get_the_man_tags_and_avoid_girls()
    {
        (string p, string avoid) = AnimeSubject.Fit("Portrait of an adult man, upper body, grey t-shirt, jeans");
        Assert.StartsWith("1boy, male focus, solo, ", p);
        Assert.Contains("1girl", avoid);

        (p, avoid) = AnimeSubject.Fit("1boy, adult, solo, sitting, grey t-shirt");
        Assert.StartsWith("male focus, 1boy", p);
        Assert.Contains("female focus", avoid);
    }

    [Fact]
    public void Anime_pictures_with_a_woman_are_left_alone()
    {
        Assert.Equal(("1girl, solo, adult, red bikini", ""), AnimeSubject.Fit("1girl, solo, adult, red bikini"));
        Assert.Equal("", AnimeSubject.Fit("1boy, 1girl, couple, holding hands").Avoid);
        Assert.Equal("", AnimeSubject.Fit("A woman and her boyfriend at the beach").Avoid);
        Assert.Equal("", AnimeSubject.Fit("no humans, a quiet library").Avoid);
    }

    [Fact]
    public void No_woman_in_a_prompt_moves_to_the_avoid_list()
    {
        (string p, string avoid) = AnimeSubject.Fit("Portrait of an adult man, man, no woman, jeans");
        Assert.DoesNotContain("woman", p);
        Assert.StartsWith("1boy, male focus, solo", p);
        Assert.Contains("1girl", avoid);
        string[] args = PictureCommand.Arguments(new PictureModelFiles(PictureModels.Anime, "e", "m", "", "v", null), new PictureJob("a man in jeans", 832, 1216, System.Array.Empty<string>(), 3, "o.png")).ToArray();
        Assert.Contains("1boy, male focus", args[System.Array.IndexOf(args, "-p") + 1]);
        Assert.Contains("1girl", args[System.Array.IndexOf(args, "-n") + 1]);
    }

    [Fact]
    public void Creator_portrait_tags_lead_with_who_they_are()
    {
        var d = new CompanionDraft { Gender = Genders.Male, Name = "Sam", Age = 30, HairColour = "Blonde", EyeColour = "Green", Outfit = "grey t-shirt and jeans" };
        string tags = d.PortraitTags("no woman");
        Assert.StartsWith("1boy, male focus, solo, adult", tags);
        Assert.Contains("grey t-shirt and jeans", tags);
        Assert.DoesNotContain("Portrait of", tags);
    }

    [Fact]
    public void A_sheet_that_makes_them_under_18_is_caught()
    {
        Assert.NotNull(PersonaConfig.MinorAgeIn("You are Sam, a seventeen-year-old who..."));
        Assert.NotNull(PersonaConfig.MinorAgeIn("Sam is 16 years old."));
        Assert.NotNull(PersonaConfig.MinorAgeIn("She is a high school student."));
        Assert.Null(PersonaConfig.MinorAgeIn("You are Sam, an eighteen-year-old who..."));
        Assert.Null(PersonaConfig.MinorAgeIn("Sam is a 24-year-old nurse. When she was ten years old her family moved."));
        Assert.Null(PersonaConfig.MinorAgeIn("At age 7 he learned to swim."));
    }

    [Fact]
    public void Strangers_label_means_they_dont_know_you()
    {
        string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), System.Guid.NewGuid().ToString("N") + ".json");
        var book = new RelationshipBook(path);
        book.Set("sam", RelationshipBook.UserId, 0, "strangers", System.DateTimeOffset.Now);
        book.Set("ann", RelationshipBook.UserId, 7, "girlfriend", System.DateTimeOffset.Now);
        Assert.True(book.StrangerToUser("sam"));
        Assert.False(book.StrangerToUser("ann"));
        Assert.False(book.StrangerToUser("nobody"));
        Assert.True(RelationshipBook.IsStrangerLabel("He doesn't know me"));
        Assert.False(RelationshipBook.IsStrangerLabel("coworkers"));
    }

    [Fact]
    public void A_pair_in_each_others_story_or_never_talked_is_picked_more()
    {
        Assert.True(MeetupRules.InStory("Tanya", "Plan: Julian is coming over this afternoon", "Julian", ""));
        Assert.False(MeetupRules.InStory("Tanya", "Went to the market", "Julian", "Read a book"));
        Assert.False(MeetupRules.InStory("Ann", "Annabelle called", "Bo", ""));
        Assert.True(MeetupRules.PairWeight(1.5, true, true) > MeetupRules.PairWeight(5, false, false));
    }

    [Fact]
    public void New_interests_and_pursuits_are_told_to_stay_true_to_who_they_are()
    {
        Assert.Contains("grows out of who", OwnDays.PlanPrompt("Sam", night: false, canLookUp: false, Genders.Male));
        Assert.Contains("grows out of who", OwnDays.LivePrompt("Sam", night: false, Outcomes.Good, surprise: true, Genders.Male));
    }
}
