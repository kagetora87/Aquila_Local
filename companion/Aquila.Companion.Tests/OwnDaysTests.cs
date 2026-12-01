using AquilaLocal.Companion;
using AquilaLocal.Companion.Living;
using Xunit;

namespace Aquila.Companion.Tests;

public sealed class OwnDaysTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 15, 0, 0, TimeSpan.Zero);

    private static LifeBook BookWith(params Pursuit[] pursuits) => new() { Pursuits = pursuits.ToList() };

    private static OutingResult Result(string scene = "I spent the whole afternoon at the archive going through old letters, and the third box had exactly what I needed.",
        int progress = 2, string status = "going", string newInterest = "", string fading = "", Pursuit? next = null, params MetPerson[] people) =>
        new(scene, "I found the letters I needed.", progress, true, "elated", 7, "found it", people, "the city archive", "records office", newInterest, "it surprised me", fading, status, next, 0.4, "", "");

    [Fact]
    public void The_roll_spreads_over_every_outcome_and_low_energy_makes_it_harder()
    {
        Assert.Equal(Outcomes.Setback, Outcomes.Roll(0.05));
        Assert.Equal(Outcomes.Mixed, Outcomes.Roll(0.3));
        Assert.Equal(Outcomes.Fine, Outcomes.Roll(0.6));
        Assert.Equal(Outcomes.Good, Outcomes.Roll(0.85));
        Assert.Equal(Outcomes.Great, Outcomes.Roll(0.97));
        Assert.Equal(Outcomes.Setback, Outcomes.Roll(0.2, energy: 1));
        Assert.Equal(Outcomes.Mixed, Outcomes.Roll(0.2, energy: 5));
    }

    [Fact]
    public void Outings_are_spaced_out_capped_by_day_and_once_a_night()
    {
        Assert.True(OwnDays.Due(new List<Outing>(), Now, night: false));
        var recent = new List<Outing> { new() { At = Now.AddHours(-1) } };
        Assert.False(OwnDays.Due(recent, Now, night: false));
        var four = Enumerable.Range(0, 4).Select(i => new Outing { At = Now.AddHours(-3 - i * 3 + 0.1) }).Where(o => OwnDays.Day(o.At) == OwnDays.Day(Now)).ToList();
        if (four.Count == 4)
        {
            Assert.False(OwnDays.Due(four, Now, night: false));
        }
        var night = new List<Outing> { new() { At = Now.AddHours(-4), Night = true } };
        Assert.False(OwnDays.Due(night, Now, night: true));
        Assert.True(OwnDays.Due(night, Now.AddHours(11), night: true));
    }

    [Fact]
    public void A_plan_picks_a_pursuit_or_starts_a_new_one()
    {
        var research = new Pursuit { Id = "r1", Title = "Research the letters" };
        LifeBook book = BookWith(research);
        OutingPlan? plan = OwnDays.ParsePlan("{\"pursuit\":\"r1\",\"intent\":\"Go through the archive boxes\",\"place\":\"city archive\",\"with\":\"\",\"look_up\":\"\"}", book, Now);
        Assert.Equal("r1", plan!.PursuitId);
        Assert.Null(plan.NewPursuit);
        OutingPlan? fresh = OwnDays.ParsePlan("{\"pursuit\":\"new\",\"new_pursuit\":{\"title\":\"Learn to climb\",\"want\":\"I want to feel strong\",\"drive\":\"adventure\"},\"intent\":\"Try a beginner class\",\"place\":\"gym\"}", book, Now);
        Assert.Equal("Learn to climb", fresh!.NewPursuit!.Title);
        Assert.Equal("adventure", fresh.NewPursuit.Drive);
        Assert.Null(OwnDays.ParsePlan("not json", book, Now));
    }

    [Fact]
    public void Progress_stays_inside_what_the_roll_allows_and_finishing_is_a_change_with_undo()
    {
        var p = new Pursuit { Id = "r1", Title = "Research the letters", Progress = 8 };
        LifeBook book = BookWith(p);
        var plan = new OutingPlan("r1", null, "Go through the boxes", "archive", "", "");
        var setback = new Outing { Outcome = Outcomes.Setback };
        OwnDays.Apply(book, plan, Result(progress: 3), setback, Now, "Vicki");
        Assert.Equal(8, p.Progress);

        var great = new Outing { Outcome = Outcomes.Great };
        List<LifeChange> changes = OwnDays.Apply(book, plan, Result(progress: 3), great, Now, "Vicki");
        Assert.Equal(10, p.Progress);
        Assert.Equal(OwnDays.Done, p.Status);
        LifeChange done = Assert.Single(changes, c => c.Kind == LifeChanges.PursuitDone);
        Assert.Contains("Research the letters", great.Consequences.First());

        Assert.True(OwnDays.Undo(book, done.Id, out _));
        Assert.Equal(OwnDays.Active, p.Status);
        Assert.Equal(9, p.Progress);
        Assert.False(OwnDays.Undo(book, done.Id, out _));
    }

    [Fact]
    public void New_people_places_and_interests_are_remembered_and_feelings_move_slowly()
    {
        LifeBook book = BookWith(new Pursuit { Id = "r1", Title = "Research" });
        var plan = new OutingPlan("r1", null, "Archive", "archive", "", "");
        var o1 = new Outing { Outcome = Outcomes.Fine };
        List<LifeChange> first = OwnDays.Apply(book, plan, Result(newInterest: "bookbinding", people: new MetPerson("Ines", "the archivist", 1)), o1, Now, "Vicki");
        Assert.Contains(first, c => c.Kind == LifeChanges.NewPerson && c.Target == "Ines");
        Assert.Contains(first, c => c.Kind == LifeChanges.NewInterest && c.Target == "bookbinding");
        Assert.Equal("the city archive", Assert.Single(book.Places).Name);

        OwnDays.Apply(book, plan, Result(people: new MetPerson("Ines", "the archivist", 5)), new Outing { Outcome = Outcomes.Fine }, Now.AddHours(3), "Vicki");
        Assert.Equal(3, book.People.Single().Feeling);
        Assert.Equal(2, book.Places.Single().Visits);

        LifeChange interest = first.First(c => c.Kind == LifeChanges.NewInterest);
        Assert.True(OwnDays.Undo(book, interest.Id, out _));
        Assert.Empty(book.ActiveInterests);
    }

    [Fact]
    public void Too_many_pursuits_or_interests_set_the_stalest_aside()
    {
        LifeBook book = BookWith(
            new Pursuit { Id = "a", Title = "A", LastAt = Now.AddDays(-5) },
            new Pursuit { Id = "b", Title = "B", LastAt = Now.AddDays(-1) },
            new Pursuit { Id = "c", Title = "C", LastAt = Now.AddDays(-2) });
        var plan = new OutingPlan("", new Pursuit { Title = "D" }, "Start D", "", "", "");
        List<LifeChange> changes = OwnDays.Apply(book, plan, Result(), new Outing(), Now, "Kayla");
        Assert.Equal(OwnDays.SetAside, book.Find("a")!.Status);
        Assert.Equal(3, book.ActivePursuits.Count());
        Assert.Contains(changes, c => c.Kind == LifeChanges.NewPursuit);

        for (int i = 0; i < OwnDays.MaxInterests; i++)
        {
            book.Interests.Add(new Interest { Name = "i" + i, LastAt = Now.AddDays(-10 + i) });
        }
        var into = new List<LifeChange>();
        OwnDays.AddInterest(book, "astronomy", "", "a talk", Now, into, "Kayla");
        Assert.Equal(OwnDays.MaxInterests, book.ActiveInterests.Count());
        Assert.False(book.Interests.Single(i => i.Name == "i0").Active);
    }

    [Fact]
    public void The_result_parses_and_rejects_empty_scenes()
    {
        string json = "{\"scene\":\"" + new string('x', 60) + "\",\"summary\":\"I went.\",\"progress\":7,\"drive_met\":true,\"mood\":{\"word\":\"Proud\",\"strength\":8,\"why\":\"did it\"},\"people\":[{\"name\":\"Sam\",\"who\":\"neighbour\",\"feeling\":9}],\"place\":{\"name\":\"park\",\"what\":\"green\"},\"new_interest\":{\"name\":\"\",\"why\":\"\"},\"pursuit_status\":\"done\",\"urge\":2}";
        OutingResult? r = OwnDays.ParseResult(json, Now);
        Assert.Equal(3, r!.Progress);
        Assert.Equal("proud", r.MoodWord);
        Assert.Equal(5, r.People.Single().Feeling);
        Assert.Equal(1.0, r.Urge);
        Assert.Equal("done", r.PursuitStatus);
        Assert.Null(OwnDays.ParseResult("{\"scene\":\"short\"}", Now));
    }

    [Fact]
    public void Chat_line_calls_them_real_and_recall_says_she_did_it()
    {
        LifeBook book = BookWith(new Pursuit { Title = "Research", Progress = 4, LastAt = Now });
        var outing = new Outing { At = Now.AddHours(-2), Summary = "I found the letters.", Outcome = Outcomes.Good, Place = "archive" };
        string line = OwnDays.ChatLine(book, new List<Outing> { outing }, Now);
        Assert.Contains("really happened", line);
        Assert.Contains("I found the letters.", line);
        Assert.Contains("Research (4/10)", line);
        Assert.Equal("", OwnDays.ChatLine(new LifeBook(), new List<Outing>(), Now));

        var deed = new Exchange(1, InnerLife.ChatId, "t", Now, "", OwnDays.DeedMark + "I went to the archive.", false);
        Assert.True(InnerLife.IsDeed(deed));
        string block = ContextInjector.RecalledBlock(new List<Recalled> { new(deed, 0.9) }, Now);
        Assert.Contains("really happened in your own life", block);
        Assert.DoesNotContain(OwnDays.DeedMark, block);
    }

    [Fact]
    public void Prompts_name_no_fixed_activities()
    {
        string plan = OwnDays.PlanPrompt("Vicki", night: false, canLookUp: true);
        string live = OwnDays.LivePrompt("Vicki", night: false, Outcomes.Setback, surprise: true);
        foreach (string banned in new[] { "coffee", "café", "cafe", "barista", "gym" })
        {
            Assert.DoesNotContain(banned, plan, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(banned, live, StringComparison.OrdinalIgnoreCase);
        }
        Assert.Contains("goes badly", live);
    }

    [Fact]
    public void A_plan_or_pursuit_about_the_user_or_another_companion_is_caught()
    {
        string[] absent = { "Ru", "Tanya" };
        var plan = new OutingPlan("", null, "To find Ru and reconnect", "Ru's bedroom", "", "");
        Assert.Equal("Ru", OwnDays.PlanAimsAt(plan, null, absent));
        Assert.Equal("Tanya", OwnDays.PlanAimsAt(plan with { Intent = "Head over to Tanya's place", Place = "her flat" }, null, absent));
        var pursuit = new Pursuit { Title = "Physical reclamation", Want = "Feel the weight of Ru's body" };
        Assert.Equal("Ru", OwnDays.PlanAimsAt(plan with { Intent = "Go to the climbing gym", Place = "downtown" }, pursuit, absent));
        Assert.Null(OwnDays.PlanAimsAt(new OutingPlan("", null, "Walk the river trail and sketch the bridges", "Riverside park", "Jun", ""), null, absent));
        Assert.Null(OwnDays.AimsAt("A truly rustic cabin", absent));
        Assert.Equal("the user", OwnDays.AimsAt("Surprise the user at home", absent));
        Assert.Contains("never one whose aim is the user", OwnDays.PlanPrompt("Vicki", night: false, canLookUp: false));
    }

    [Fact]
    public void Everything_written_about_their_own_time_says_the_user_was_not_there()
    {
        Assert.Contains("wasn't there", OwnDays.PlanPrompt("Vicki", night: false, canLookUp: false));
        Assert.Contains("wasn't there", OwnDays.LivePrompt("Vicki", night: true, Outcomes.Setback, surprise: false));
        string work = Works.Prompt("Vicki", Outcomes.Setback);
        Assert.Contains("The user is not with you and wasn't there", work);
        Assert.DoesNotContain("{", work.Replace("{\"", "").Replace("{}", ""));
        Assert.Contains("isn't with you", Playground.Prompt("Vicki", "Ru", self: false));
        Assert.Contains("isn't with you", Playground.PicturePrompt("Vicki", "Ru", self: false));
    }

    [Fact]
    public void Old_projects_come_in_as_pursuits_once_and_the_store_round_trips()
    {
        string root = Path.Combine(Path.GetTempPath(), "owndays-" + Guid.NewGuid().ToString("N"));
        try
        {
            var book = new LifeBook();
            var project = new Project { Title = "Scarf", Why = "warm", Started = Now, Steps = { new ProjectStep(Now, "cast on") } };
            OwnDays.ImportProjects(book, new[] { project });
            OwnDays.ImportProjects(book, new[] { project });
            Assert.Single(book.Pursuits);
            var store = new LifeStore(root);
            store.Save("vicki", book);
            Assert.Equal("Scarf", store.Load("vicki").Pursuits.Single().Title);
            var o = new Outing { PersonaId = "vicki", At = Now, Summary = "knitted" };
            store.Append(o);
            o.Picture = "x.png";
            store.Replace(o);
            Assert.Equal("x.png", store.Recent("vicki", Now).Single().Picture);
            Assert.Single(store.Days("vicki"));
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
