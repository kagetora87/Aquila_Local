using AquilaLocal.Companion;
using AquilaLocal.Companion.Pictures;
using Xunit;

namespace Aquila.Companion.Tests;

public sealed class PlaceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 21, 0, 0, TimeSpan.Zero);

    private static string NewFolder() => Path.Combine(Path.GetTempPath(), "aquila-places-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void A_wording_is_found_again_only_for_the_same_companion_ignoring_case_and_end_punctuation()
    {
        string folder = NewFolder();
        try
        {
            var book = new PlaceBook(folder);
            var p = new Place { Name = "Mae's apartment, bedroom", Scene = "a small bedroom", Made = Now };
            book.AddWording(p, "vicki", "Mae's apartment, bedroom", Now);
            Assert.Same(p, book.FindWording("vicki", "  mae's  APARTMENT, bedroom. "));
            Assert.Null(book.FindWording("kayla", "Mae's apartment, bedroom"));
            Assert.Null(book.FindWording("vicki", ""));
            // It's kept on disk.
            var again = new PlaceBook(folder);
            Assert.Equal("Mae's apartment, bedroom", again.FindWording("vicki", "mae's apartment, bedroom")!.Name);
            Assert.Equal("", again.PictureOf(again.All()[0]));
        }
        finally
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, true);
            }
        }
    }

    [Fact]
    public void Candidates_put_the_likely_same_place_first()
    {
        string folder = NewFolder();
        try
        {
            var book = new PlaceBook(folder);
            for (int i = 0; i < PlaceBook.MaxCandidates + 5; i++)
            {
                book.Put(new Place { Name = "Café number " + i, Made = Now });
            }
            book.Put(new Place { Name = "Kayla's bedroom", Whose = "Kayla", Made = Now });
            List<Place> c = book.Candidates("Kayla's bedroom, dim afternoon light");
            Assert.Equal(PlaceBook.MaxCandidates, c.Count);
            Assert.Equal("Kayla's bedroom", c[0].Name);
        }
        finally
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, true);
            }
        }
    }

    [Fact]
    public void Removing_a_place_deletes_its_picture()
    {
        string folder = NewFolder();
        try
        {
            var book = new PlaceBook(folder);
            var p = new Place { Name = "The park", Made = Now };
            book.Put(p);
            string pic = book.NewPicturePath(p);
            File.WriteAllText(pic, "x");
            book.SetPicture(p, pic, yours: false);
            Assert.Equal(pic, book.PictureOf(p));
            book.Remove(p.Id);
            Assert.False(File.Exists(pic));
            Assert.Empty(book.All());
        }
        finally
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, true);
            }
        }
    }

    [Fact]
    public void The_answer_matches_by_id_or_name_and_a_new_place_needs_a_scene()
    {
        var known = new List<Place> { new() { Id = "abc123", Name = "Kayla's bedroom" } };
        Assert.Equal("abc123", PlacePrompt.Parse("{\"match\": \"abc123\"}", known)!.MatchId);
        Assert.Equal("abc123", PlacePrompt.Parse("{\"match\": \"Kayla's bedroom\"}", known)!.MatchId);
        Assert.Null(PlacePrompt.Parse("{\"match\": \"\", \"name\": \"The red house, porch\"}", known));
        PlaceDecision d = PlacePrompt.Parse("{\"match\": \"nope\", \"name\": \"The red house, porch\", \"building\": \"the red house\", \"whose\": \"Mae\", \"scene\": \"a wooden porch\", \"home_of\": \"Mae\", \"home_now\": \"the red house\"}", known)!;
        Assert.Equal("", d.MatchId);
        Assert.Equal("a wooden porch", d.Scene);
        Assert.Equal("Mae", d.HomeOf);
        Assert.Equal("the red house", d.HomeNow);
    }

    [Fact]
    public void Prompts_never_put_people_in_the_picture_and_list_homes_and_known_places()
    {
        var place = new Place { Name = "Café", Scene = "a quiet café with plants" };
        string words = PlacePrompt.Picture(place, "anime illustration", false, false);
        Assert.Contains("deserted", words);
        // Picture models read "no people" as "people": the plain-English words never name a person at all.
        Assert.DoesNotContain("people", words);
        Assert.DoesNotContain("faces", words);
        string busy = PlacePrompt.Unpeopled("A busy café with exposed brick, a barista behind the counter, warm lamps; two women chatting by the window. Her red sofa in the corner.");
        Assert.Contains("quiet café with exposed brick", busy);
        Assert.Contains("warm lamps", busy);
        Assert.Contains("Her red sofa", busy);
        Assert.DoesNotContain("barista", busy);
        Assert.DoesNotContain("women", busy);
        Assert.Equal("an empty room", PlacePrompt.Unpeopled("a crowd of people"));
        Assert.Equal("a sunny loft with a big window", PlacePrompt.Unpeopled("a sunny loft with a big window with a man reading"));
        Assert.StartsWith("no humans", PlacePrompt.Picture(place, "", true, false));
        string user = PlacePrompt.User("my home, the living room", "Ru, Vicki", "Vicki: welcome in", "", new List<Place> { new() { Id = "x1", Name = "Vicki's home, kitchen", Whose = "Vicki", HomeWas = "a modern loft" } }, Now, new List<(string, string)> { ("Vicki", "a modern loft"), ("Tanya", "") });
        Assert.Contains("Vicki: a modern loft", user);
        Assert.Contains("Tanya: (not on record yet)", user);
        Assert.Contains("id x1: Vicki's home, kitchen (Vicki's)", user);
    }

    [Fact]
    public void Beds_stay_out_of_rooms_where_they_dont_belong_and_the_check_asks_for_a_redraw()
    {
        string scene = "A bright living room with a grey sofa, a rumpled bed in the corner, plants by the window";
        string living = PlacePrompt.Unbedded(scene, "Mae's apartment, living room");
        Assert.DoesNotContain("bed", living);
        Assert.Contains("grey sofa", living);
        Assert.Contains("rumpled bed", PlacePrompt.Unbedded(scene, "Mae's apartment, bedroom"));
        var kitchen = new Place { Name = "Kayla's kitchen", Whose = "Kayla", HomeWas = "a modern luxury apartment", Scene = "white counters, a bed with silk sheets, copper pans" };
        string words = PlacePrompt.Picture(kitchen, "anime illustration", false, false);
        Assert.DoesNotContain("bed", words);
        Assert.Contains("inside a modern luxury apartment", words);
        Assert.DoesNotContain("Kayla", words);
        Assert.True(PlacePrompt.NeedsRedraw("{\"people\": true, \"bed\": false}", "the park"));
        Assert.True(PlacePrompt.NeedsRedraw("{\"people\": false, \"bed\": true}", "Kayla's kitchen"));
        Assert.False(PlacePrompt.NeedsRedraw("{\"people\": false, \"bed\": true}", "the hotel room"));
        Assert.False(PlacePrompt.NeedsRedraw("not json", "the park"));
    }

    [Fact]
    public void Place_pictures_drop_adult_style_words_and_spot_pictures_drawn_from_references()
    {
        var place = new Place { Name = "Mae's apartment, balcony", Scene = "a high-rise balcony at night" };
        string words = PlacePrompt.Picture(place, "sexy hentai illustration, clean line art, soft cel shading.", false, false);
        Assert.DoesNotContain("sexy", words);
        Assert.DoesNotContain("hentai", words);
        Assert.StartsWith("illustration, clean line art, soft cel shading", words);
        string folder = NewFolder();
        Directory.CreateDirectory(folder);
        try
        {
            string old = Path.Combine(folder, "a.png");
            File.WriteAllText(Path.Combine(folder, "a.txt"), "prompt\n\nModel: Klein\nSeed: 1\nReferences: b.png, c.png");
            string fresh = Path.Combine(folder, "d.png");
            File.WriteAllText(Path.Combine(folder, "d.txt"), "prompt\n\nModel: Klein\nSeed: 1\nReferences: ");
            Assert.True(PlacePrompt.DrewFromReferences(old));
            Assert.False(PlacePrompt.DrewFromReferences(fresh));
            Assert.False(PlacePrompt.DrewFromReferences(Path.Combine(folder, "none.png")));
            Assert.False(PlacePrompt.DrewFromReferences(""));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void Home_is_checked_and_told_to_her()
    {
        var config = new PersonaConfig { Id = "vicki", Name = "Vicki", Home = new string('x', PersonaConfig.MaxHomeChars + 1) };
        Assert.Contains("home", Assert.Throws<PersonaConfigException>(() => config.ValidateShape()).Message);
    }
}
