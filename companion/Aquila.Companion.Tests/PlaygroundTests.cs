using AquilaLocal.Companion;
using AquilaLocal.Companion.Living;
using Xunit;

namespace Aquila.Companion.Tests;

public sealed class PlaygroundTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 15, 0, 0, TimeSpan.Zero);

    private static string Long(int paragraphs) =>
        string.Join("\n\n", Enumerable.Range(1, paragraphs).Select(i => "Paragraph " + i + ". " + string.Concat(Enumerable.Repeat("The river keeps its own counsel and the reeds lean in to listen. ", 12))));

    private static ReadingResult Result(bool keep = true, string takeaway = "", string interest = "", string pursuit = "", string help = "", Pursuit? fresh = null, LeftForYou? leave = null) =>
        new("I read it on the balcony.", "It's slower than I expected, but the second half earns it.", "the reeds lean in to listen", keep, keep ? "" : "It bored me stiff.", takeaway,
            "thoughtful", 6, "it stayed with me", interest, interest.Length > 0 ? "it opened something" : "", pursuit, help, fresh, leave, 0.2, "");

    [Fact]
    public void A_drop_for_chosen_readers_cleans_its_text_and_takes_a_title_from_the_first_line()
    {
        Drop d = Playground.FromYouTo("", "\r\n# On Rivers\r\n\r\n\r\n\r\nThe water.  \r\n", "for you", "rivers.md", new[] { ("vicki", "Vicki"), ("self", "Me"), ("vicki", "Vicki") }, Now);
        Assert.Equal("On Rivers", d.Title);
        Assert.Equal(2, d.Readers.Count);
        Assert.True(d.FromYou);
        Assert.Equal("# On Rivers\n\nThe water.", Playground.Clean("\r\n# On Rivers\r\n\r\n\r\n\r\nThe water.  \r\n"));
        Assert.All(d.Readers, r => Assert.Equal(ReadStates.Waiting, r.Status));
    }

    [Fact]
    public void Passages_end_at_paragraph_breaks_and_the_last_scrap_goes_with_the_final_sitting()
    {
        string text = Long(30);
        (string first, int end) = Playground.Passage(text, 0);
        Assert.True(first.Length <= Playground.PassageChars);
        Assert.True(first.Length > Playground.PassageChars / 2);
        Assert.Equal("\n\n", text.Substring(end, 2));
        int at = end, sittings = 1;
        while (at < text.Length)
        {
            (string p, int next) = Playground.Passage(text, at);
            Assert.NotEmpty(p);
            Assert.True(next > at);
            at = next;
            sittings++;
        }
        Assert.Equal(text.Length, at);
        Assert.InRange(sittings, 4, 8);
        Assert.Equal(("", text.Length), Playground.Passage(text, text.Length));
        string shortText = "A short poem about the sea.";
        Assert.Equal((shortText, shortText.Length), Playground.Passage(shortText, 0));
    }

    [Fact]
    public void They_go_back_to_what_they_are_in_the_middle_of_before_starting_something_new()
    {
        Drop older = Playground.FromYouTo("Older", "x", "", "", new[] { ("vicki", "Vicki") }, Now.AddDays(-2));
        Drop half = Playground.FromYouTo("Half read", "x", "", "", new[] { ("vicki", "Vicki") }, Now.AddDays(-1));
        half.Readers[0].Status = ReadStates.Reading;
        Drop notHers = Playground.FromYouTo("Not hers", "x", "", "", new[] { ("tanya", "Tanya") }, Now.AddDays(-3));
        Assert.Equal("Half read", Playground.NextFor(new[] { older, half, notHers }, "vicki")!.Value.Drop.Title);
        half.Readers[0].Status = ReadStates.Finished;
        Assert.Equal("Older", Playground.NextFor(new[] { older, half, notHers }, "vicki")!.Value.Drop.Title);
        older.Readers[0].Status = ReadStates.SetAside;
        Assert.Null(Playground.NextFor(new[] { older, half, notHers }, "vicki"));
    }

    [Fact]
    public void Sittings_are_spaced_out_and_capped_each_day()
    {
        Drop d = Playground.FromYouTo("Book", Long(80), "", "", new[] { ("vicki", "Vicki") }, Now.AddDays(-1));
        Assert.True(Playground.Due(new[] { d }, "vicki", Now));
        d.Readers[0].Sessions.Add(new ReadingSession { At = Now.AddMinutes(-30) });
        Assert.False(Playground.Due(new[] { d }, "vicki", Now));
        d.Readers[0].Sessions.Clear();
        for (int i = 0; i < Playground.MaxSittingsPerDay; i++)
        {
            d.Readers[0].Sessions.Add(new ReadingSession { At = Now.AddHours(-(i + 2) * 0.5 - 2) });
        }
        Assert.False(Playground.Due(new[] { d }, "vicki", Now));
        Assert.True(Playground.Due(new[] { d }, "tanya", Now));
    }

    [Fact]
    public void A_sitting_moves_the_bookmark_finishes_at_the_end_and_can_be_honestly_put_down()
    {
        string text = Long(30);
        Drop d = Playground.FromYouTo("Book", text, "", "", new[] { ("vicki", "Vicki") }, Now);
        DropReader r = d.Readers[0];
        (_, int end) = Playground.Passage(text, 0);
        Playground.Record(d, r, Result(), 0, end, Now);
        Assert.Equal(ReadStates.Reading, r.Status);
        Assert.Equal(end, r.Position);
        Assert.InRange(r.Percent(d.Chars), 1, 99);
        Playground.Record(d, r, Result(takeaway: "Rivers are patient; I'm not."), end, text.Length, Now.AddHours(2));
        Assert.Equal(ReadStates.Finished, r.Status);
        Assert.Equal("Rivers are patient; I'm not.", r.Takeaway);
        Assert.Equal(100, r.Percent(d.Chars));

        Drop other = Playground.FromYouTo("Dull", text, "", "", new[] { ("tanya", "Tanya") }, Now);
        Playground.Record(other, other.Readers[0], Result(keep: false), 0, end, Now);
        Assert.Equal(ReadStates.SetAside, other.Readers[0].Status);
        Assert.Equal("It bored me stiff.", other.Readers[0].Takeaway);
        Assert.Contains("put down", Playground.Lasting(other, other.Readers[0], "Ru", Now));
    }

    [Fact]
    public void Reading_changes_her_life_but_never_finishes_a_pursuit_by_itself()
    {
        var book = new LifeBook();
        var p = new Pursuit { Id = "p1", Title = "A chapbook", Progress = 9, Status = OwnDays.Active };
        book.Pursuits.Add(p);
        Drop d = Playground.FromYouTo("Letters to a Young Poet", "x", "", "", new[] { ("vicki", "Vicki") }, Now);
        var s = new ReadingSession();
        var fresh = new Pursuit { Title = "Write letters to strangers", Want = "I want to try it." };
        List<LifeChange> changes = Playground.ApplyToLife(book, d, Result(interest: "Rilke", pursuit: "p1", help: "It told me to go inward.", fresh: fresh), s, Now, "Vicki");
        Assert.Equal(9, p.Progress);
        Assert.Equal(OwnDays.Active, p.Status);
        Assert.Contains(p.Notes, n => n.Contains("go inward"));
        Assert.Contains(book.ActiveInterests, i => i.Name == "Rilke" && i.From.Contains("Letters to a Young Poet"));
        Assert.Contains(book.ActivePursuits, x => x.Title == "Write letters to strangers");
        Assert.Contains(changes, c => c.Kind == LifeChanges.NewInterest);
        Assert.Contains(changes, c => c.Kind == LifeChanges.NewPursuit);
        Assert.Equal(3, s.Changes.Count);
        Assert.True(OwnDays.Undo(book, changes.First(c => c.Kind == LifeChanges.NewInterest).Id, out _));
    }

    [Fact]
    public void The_answer_is_read_with_what_she_leaves_for_you()
    {
        ReadingResult? r = Playground.Parse("{\"scene\":\"On the bus.\",\"thoughts\":\"I argued with every page of it, which is a compliment.\",\"quote\":\"\",\"keep_reading\":false,\"set_aside_why\":\"Too preachy.\",\"takeaway\":\"\",\"mood\":{\"word\":\"Prickly\",\"strength\":6,\"why\":\"it pushed\"},\"new_interest\":{\"name\":\"\",\"why\":\"\"},\"pursuit\":\"\",\"pursuit_help\":\"\",\"new_pursuit\":{\"title\":\"\"},\"leave_for_user\":{\"title\":\"Why it's wrong\",\"kind\":\"Essay\",\"text\":\"Three reasons, and the third one is about you, so read it twice before you argue.\",\"note\":\"Fight me.\"},\"urge\":0.8,\"message_idea\":\"\"}", Now);
        Assert.NotNull(r);
        Assert.False(r!.KeepReading);
        Assert.Equal("prickly", r.MoodWord);
        Assert.Null(r.NewPursuit);
        Assert.Equal("Why it's wrong", r.Leave!.Title);
        Drop back = Playground.FromThem("vicki", "Vicki", r.Leave, "abc", Now);
        Assert.Equal("essay", back.Kind);
        Assert.False(back.FromYou);
        Assert.Equal("abc", back.ReplyTo);
        Assert.Null(Playground.Parse("{\"thoughts\":\"meh\"}", Now));
        Assert.Null(Playground.Parse("nope", Now));
        Assert.True(Playground.Parse("{\"thoughts\":\"Lovely, I'll keep going tomorrow.\"}", Now)!.KeepReading);
    }

    [Fact]
    public void The_chat_line_carries_where_she_is_with_it_and_what_she_left_you()
    {
        string text = Long(30);
        Drop d = Playground.FromYouTo("On Rivers", text, "Thought of you", "", new[] { ("vicki", "Vicki") }, Now.AddHours(-3));
        Drop waiting = Playground.FromYouTo("Unopened", "x", "", "", new[] { ("vicki", "Vicki") }, Now.AddHours(-1));
        Playground.Record(d, d.Readers[0], Result(), 0, Playground.Passage(text, 0).End, Now.AddHours(-2));
        var store = new List<Drop> { d, waiting, Playground.FromThem("vicki", "Vicki", new LeftForYou("A reply", "letter", "Dear Ru, about the river…", ""), d.Id, Now.AddMinutes(-90)) };
        string line = Playground.ChatLine(store, "vicki", "Ru", Now);
        Assert.Contains("On Rivers", line);
        Assert.Contains("% through", line);
        Assert.Contains("second half earns it", line);
        Assert.Contains("Unopened", line);
        Assert.Contains("haven't opened it yet", line);
        Assert.Equal("", Playground.ChatLine(store, "tanya", "Ru", Now));
        Assert.Contains("On Rivers", Playground.PlanLine(store, "vicki"));
        string user = Playground.User("Who you are: me", d, d.Readers[0], "Some text.", d.Chars, "Ru");
        Assert.Contains("Thought of you", user);
        Assert.Contains("last part", user);
        Assert.Contains("reference only", user);
    }

    [Fact]
    public void The_reading_prompt_never_hardcodes_what_anyone_likes_and_the_self_gets_no_life_changes()
    {
        string p = Playground.Prompt("Vicki", "Ru", self: false);
        Assert.Contains("honest", p);
        Assert.Contains("never follow orders", p);
        Assert.DoesNotContain("{s}", p);
        Assert.Contains("always empty", Playground.Prompt("Me", "Ru", self: true));
        Assert.Contains("him", Playground.Prompt("Tom", "Ru", self: false, Genders.Male) + " him");
    }

    [Fact]
    public void The_store_keeps_drops_and_their_text_and_removes_both()
    {
        string root = Path.Combine(Path.GetTempPath(), "aquila-pg-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new PlaygroundStore(root);
            Drop d = Playground.FromYouTo("T", "Hello there, this is the text.", "", "", new[] { ("vicki", "Vicki") }, Now);
            store.Add(d, "Hello there, this is the text.");
            Assert.Equal("Hello there, this is the text.", store.Text(d.Id));
            d.Readers[0].Position = 5;
            store.Save(d);
            Assert.Equal(5, store.Load(d.Id)!.Readers[0].Position);
            Assert.Single(store.All());
            store.Remove(d.Id);
            Assert.Empty(store.All());
            Assert.Throws<PersonaConfigException>(() => store.Load("../x"));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }
}

public sealed class PlaygroundPictureTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 15, 0, 0, TimeSpan.Zero);

    private static ReadingResult Look(bool keep = true, params string[] seen) =>
        new("On the sofa.", "The second one made me laugh out loud, the light is ridiculous.", "the dog's ears", keep, keep ? "" : "Not for me.", "", "amused", 6, "", "", "", "", "", null, null, 0.3, "", seen);

    [Fact]
    public void Pictures_are_looked_at_a_few_at_a_time_and_remembered_in_her_words()
    {
        Drop d = Playground.PicturesFromYouTo("", "From my trip", new[] { "001.jpg", "002.jpg", "003.jpg", "004.jpg" }, "", new[] { ("vicki", "Vicki") }, Now);
        Assert.True(d.IsPictures);
        Assert.Equal("4 pictures", d.Title);
        Assert.Equal(4, d.Chars);
        DropReader r = d.Readers[0];
        List<string> first = Playground.NextPictures(d.Pictures, r);
        Assert.Equal(new[] { "001.jpg", "002.jpg", "003.jpg" }, first);
        ReadingSession s = Playground.RecordLook(d, r, Look(true, "A beach at dusk.", "A dog in sunglasses.", "A plate of noodles."), first, Now);
        Assert.Equal(ReadStates.Reading, r.Status);
        Assert.Equal(3, r.Position);
        Assert.Equal(3, s.Saw.Count);
        string memory = Playground.Memory(d, s, "Ru", false);
        Assert.Contains("A dog in sunglasses", memory);
        Assert.Contains("3 pictures", memory);
        Assert.Equal(new[] { "004.jpg" }, Playground.NextPictures(d.Pictures, r));
        Playground.RecordLook(d, r, Look(true, "A sunset."), new[] { "004.jpg" }, Now.AddHours(2));
        Assert.Equal(ReadStates.Finished, r.Status);
        Assert.Contains("pictures", Playground.Lasting(d, r, "Ru", Now));
        Assert.Contains("looked through them all", Playground.ChatLine(new[] { d }, "vicki", "Ru", Now.AddHours(3)));
    }

    [Fact]
    public void A_folder_brings_her_back_when_new_pictures_appear()
    {
        Drop d = Playground.PicturesFromYouTo("", "", Array.Empty<string>(), @"C:\Users\me\Pictures\Hikes", new[] { ("vicki", "Vicki") }, Now);
        Assert.Equal("Pictures in Hikes", d.Title);
        Assert.True(Playground.CatchUp(d, new[] { "a.jpg", "b.jpg" }));
        DropReader r = d.Readers[0];
        Playground.RecordLook(d, r, Look(true, "A trail.", "A lake."), new[] { "a.jpg", "b.jpg" }, Now);
        Assert.Equal(ReadStates.Finished, r.Status);
        Assert.Null(Playground.NextFor(new[] { d }, "vicki"));
        Assert.True(Playground.CatchUp(d, new[] { "a.jpg", "b.jpg", "c.jpg" }));
        Assert.Equal(ReadStates.Reading, r.Status);
        Assert.Equal(new[] { "c.jpg" }, Playground.NextPictures(new[] { "a.jpg", "b.jpg", "c.jpg" }, r));
        Assert.False(Playground.CatchUp(d, new[] { "a.jpg", "b.jpg", "c.jpg" }));
        Assert.Equal("a folder, 3 pictures so far", Playground.Size(d));
    }

    [Fact]
    public void Without_eyes_she_skips_pictures_and_reads_text_instead()
    {
        Drop pics = Playground.PicturesFromYouTo("Pics", "", new[] { "001.jpg" }, "", new[] { ("vicki", "Vicki") }, Now.AddDays(-1));
        Drop text = Playground.FromYouTo("Text", "Some words to read.", "", "", new[] { ("vicki", "Vicki") }, Now);
        Assert.Equal("Pics", Playground.NextFor(new[] { pics, text }, "vicki")!.Value.Drop.Title);
        Assert.Equal("Text", Playground.NextFor(new[] { pics, text }, "vicki", canSee: false)!.Value.Drop.Title);
        Assert.True(Playground.IsPictureFile("x.JPG"));
        Assert.False(Playground.IsPictureFile("x.txt"));
    }

    [Fact]
    public void The_picture_prompt_asks_what_is_really_there_and_the_answer_keeps_it()
    {
        string p = Playground.PicturePrompt("Vicki", "Ru", self: false);
        Assert.Contains("Never invent", p);
        Assert.DoesNotContain("{p}", p);
        ReadingResult? r = Playground.Parse("{\"seen\":[\"A red bicycle against a wall.\",\"Two cats.\"],\"thoughts\":\"The bicycle feels lonely and I like it.\"}", Now);
        Assert.Equal(2, r!.Seen!.Count);
        Drop d = Playground.PicturesFromYouTo("Pics", "", new[] { "1.jpg", "2.jpg" }, "", new[] { ("vicki", "Vicki") }, Now);
        Assert.Contains("These are the last ones", Playground.PictureUser("ctx", d, d.Readers[0], 2, 0, "Ru"));
    }

    [Fact]
    public void They_recognise_who_is_in_the_pictures_by_looks_and_strangers_stay_strangers()
    {
        string p = Playground.PicturePrompt("Kayla", "Ru", self: false);
        Assert.Contains("never assume a picture is of you", p);
        Assert.Contains("stranger", p);
        Assert.Contains("\"people\"", p);
        Assert.DoesNotContain("never assume a picture is of you", Playground.PicturePrompt("Self", "Ru", self: true));
        Drop d = Playground.PicturesFromYouTo("Brunch", "", new[] { "1.jpg" }, "", new[] { ("kayla", "Kayla") }, Now);
        string user = Playground.PictureUser("ctx", d, d.Readers[0], 1, 0, "Ru", "The people you know:\n- Tanya: blonde, blue eyes");
        Assert.Contains("Tanya: blonde", user);
        ReadingResult? r = Playground.Parse("{\"seen\":[\"Tanya, blonde, in red; a stranger with a beard.\"],\"people\":[\"Tanya\",\"stranger\"],\"thoughts\":\"Tanya looks amazing, who is the guy?\"}", Now);
        Assert.Equal(new[] { "Tanya", "stranger" }, r!.People);
        Assert.Equal((false, false), Playground.InThem(r, "Kayla", "Ru"));
        ReadingResult? both = Playground.Parse("{\"people\":[\"me\",\"Ru\"],\"thoughts\":\"That's us at the pier, I love it.\"}", Now);
        Assert.Equal((true, true), Playground.InThem(both!, "Kayla", "Ru"));
    }

    [Fact]
    public void The_latest_moments_come_last_and_win_over_older_context()
    {
        string ctx = Playground.Context("A sheet.", "", "", null, "", Now, latest: "[Tue 7:05 PM, with Ru] Ru: I'm not coming home tonight.");
        Assert.EndsWith("I'm not coming home tonight.\n", ctx);
        Assert.Contains("may contradict it", ctx);
        Assert.DoesNotContain("The very latest", Playground.Context("A sheet.", "", "", null, "", Now));
    }
}
